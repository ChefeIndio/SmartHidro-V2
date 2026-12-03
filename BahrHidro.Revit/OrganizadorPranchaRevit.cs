using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Monta uma folha: escolhe o carimbo, mede as vistas e tabelas reais e posiciona tudo pelo <see cref="LayoutPrancha"/>
    /// (Core, testado). Não escreve nem move o selo do template (SMART FRAME / SMART STEEL FRAMING, HID-01 / "N2"): só reserva a faixa dele.
    /// </summary>
    internal static class OrganizadorPranchaRevit
    {
        private static double M(double ft) => UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Meters);
        private static double Ft(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);

        /// <summary>Carimbo preferindo A1, depois A0, depois o primeiro do projeto. Único ponto de escolha das duas rotinas de prancha.</summary>
        public static FamilySymbol? SelecionarCarimbo(Document doc)
        {
            var tbs = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType()
                .Cast<FamilySymbol>()
                .ToList();

            static bool Tem(FamilySymbol tb, string t) =>
                tb.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                (tb.FamilyName?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false);

            return tbs.FirstOrDefault(tb => Tem(tb, "A1")) ?? tbs.FirstOrDefault(tb => Tem(tb, "A0")) ?? tbs.FirstOrDefault();
        }

        /// <summary>Próximo número livre HID-NN (a partir de <paramref name="inicio"/>), olhando as folhas já existentes, inclusive as criadas na transação aberta.</summary>
        public static string ProximoNumeroFolha(Document doc, int inicio = 1)
        {
            var usados = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Select(s => s.SheetNumber).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int n = Math.Max(1, inicio);
            while (usados.Contains($"HID-{n:00}")) n++;
            return $"HID-{n:00}";
        }

        /// <summary>Largura/altura da folha em metros e o canto inferior esquerdo em pés. Sem contorno válido, assume A1 (0,841 x 0,594 m).</summary>
        private static (double w, double h, double minU, double minV) MedirFolha(ViewSheet sheet)
        {
            BoundingBoxUV? o = sheet.Outline;
            if (o != null && o.Max.U > o.Min.U && o.Max.V > o.Min.V)
                return (M(o.Max.U - o.Min.U), M(o.Max.V - o.Min.V), o.Min.U, o.Min.V);
            return (0.841, 0.594, 0.0, 0.0);
        }

        /// <summary>
        /// Coloca as vistas e tabelas na folha sem sobrepor e fora da faixa do selo. Deve rodar dentro de uma transação aberta.
        /// Devolve as tabelas que não couberam (já removidas desta folha) para o chamador abrir outra folha, e os alertas.
        /// </summary>
        public static (List<ViewSchedule> Excedentes, List<string> Alertas) Organizar(
            Document doc, ViewSheet sheet, IList<View> vistas, IList<ViewSchedule> tabelas, ReservaFolha? reserva = null)
        {
            var alertas = new List<string>();
            var (w, h, minU, minV) = MedirFolha(sheet);
            var centroFolha = new XYZ(minU + Ft(w / 2), minV + Ft(h / 2), 0);

            // 1) cria as viewports (posição provisória) para medir o tamanho real
            var vps = new List<(Viewport vp, View view)>();
            foreach (var v in vistas)
            {
                try
                {
                    if (!Viewport.CanAddViewToSheet(doc, sheet.Id, v.Id)) continue;
                    vps.Add((Viewport.Create(doc, sheet.Id, v.Id, centroFolha), v));
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }

            // 2) cria as tabelas, ajusta colunas e mede
            double larguraMaxTabelaM = Math.Min(0.30, w * 0.35);
            var tabs = new List<(ScheduleSheetInstance inst, ViewSchedule sched)>();
            foreach (var s in tabelas)
            {
                try
                {
                    FormatarColunas(s, larguraMaxTabelaM);
                    tabs.Add((ScheduleSheetInstance.Create(doc, sheet.Id, s.Id, centroFolha), s));
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }
            doc.Regenerate();

            var itensVista = new List<ItemVistaPrancha>();
            foreach (var (vp, view) in vps)
            {
                Outline o = vp.GetBoxOutline();
                int esc = Math.Max(1, view.Scale);
                itensVista.Add(new ItemVistaPrancha(vp.Id.ToString(), M(o.MaximumPoint.X - o.MinimumPoint.X) * esc, M(o.MaximumPoint.Y - o.MinimumPoint.Y) * esc, esc));
            }
            var itensTab = new List<ItemTabelaPrancha>();
            foreach (var (inst, sched) in tabs)
            {
                BoundingBoxXYZ? bb = inst.get_BoundingBox(sheet);
                itensTab.Add(bb == null
                    ? new ItemTabelaPrancha(inst.Id.ToString(), 0, 0)
                    : new ItemTabelaPrancha(inst.Id.ToString(), M(bb.Max.X - bb.Min.X), M(bb.Max.Y - bb.Min.Y)));
            }

            // 3) layout puro
            var r = LayoutPrancha.Calcular(w, h, itensVista, itensTab, reserva);
            alertas.AddRange(r.Alertas);
            foreach (var e in LayoutPrancha.Auditar(r)) alertas.Add(e);

            // 4) aplica: escala e centro de cada viewport
            foreach (var vpos in r.Vistas)
            {
                var par = vps.FirstOrDefault(p => p.vp.Id.ToString() == vpos.Id);
                if (par.vp == null) continue;
                try
                {
                    if (par.view.Scale != vpos.Escala) par.view.Scale = vpos.Escala;
                    doc.Regenerate();
                    Outline o = par.vp.GetBoxOutline();
                    double altura = M(o.MaximumPoint.Y - o.MinimumPoint.Y);
                    par.vp.SetBoxCenter(new XYZ(minU + Ft(vpos.Area.CentroX), minV + Ft(vpos.Area.Y1 - altura / 2), 0));
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); alertas.Add($"Vista '{par.view.Name}': não foi possível ajustar escala/posição."); }
            }

            // 5) aplica: tabelas (canto superior esquerdo da tabela vai ao canto da área calculada)
            var excedentes = new List<ViewSchedule>();
            foreach (var (inst, sched) in tabs)
            {
                string id = inst.Id.ToString();
                if (r.TabelasExcedentes != null && r.TabelasExcedentes.Contains(id))
                {
                    try { doc.Delete(inst.Id); excedentes.Add(sched); } catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
                    continue;
                }
                var pos = r.Tabelas.FirstOrDefault(t => t.Id == id);
                BoundingBoxXYZ? bb = inst.get_BoundingBox(sheet);
                if (pos == null || bb == null) continue;
                try
                {
                    var alvo = new XYZ(minU + Ft(pos.Area.X0), minV + Ft(pos.Area.Y1), 0);
                    ElementTransformUtils.MoveElement(doc, inst.Id, new XYZ(alvo.X - bb.Min.X, alvo.Y - bb.Max.Y, 0));
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }

            return (excedentes, alertas);
        }

        /// <summary>
        /// Define a largura de cada coluna pelo maior texto (cabeçalho ou dado), limitada à largura máxima da tabela na folha.
        /// Colunas padrão estreitas esmagavam textos como "Tubulação / Material".
        /// </summary>
        private static void FormatarColunas(ViewSchedule s, double larguraMaxM)
        {
            try
            {
                TableSectionData body = s.GetTableData().GetSectionData(SectionType.Body);
                int nCols = body.NumberOfColumns, nRows = body.NumberOfRows;
                if (nCols == 0) return;

                var cols = new List<ColunaTabela>();
                for (int c = 0; c < nCols; c++)
                {
                    int max = 0;
                    for (int rIdx = 0; rIdx < nRows; rIdx++)
                    {
                        string t = "";
                        try { t = s.GetCellText(SectionType.Body, rIdx, c) ?? ""; } catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Texto da célula não lido para dimensionar a coluna"); }
                        max = Math.Max(max, t.Length);
                    }
                    cols.Add(new ColunaTabela("", max, false));
                }

                var larguras = FormatoTabelaPrancha.LarguraColunas(cols, Math.Max(larguraMaxM, nCols * FormatoTabelaPrancha.LarguraMinimaColunaM));
                for (int c = 0; c < nCols; c++)
                    body.SetColumnWidth(c, Ft(larguras[c]));
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
        }
    }
}
