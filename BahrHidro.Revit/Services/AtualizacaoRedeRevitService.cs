using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Hydraulic.Network;

namespace BahrHidro.Revit.Services
{
    public sealed record ResultadoAtualizacaoRede(
        int TubosAtualizados, int MarcasGravadas, int PecasRemovidas, int NosReconstruidos, int NosComFalha,
        int TagsNovas, IReadOnlyList<string> Avisos)
    {
        public string Resumo =>
            $"{TubosAtualizados} tubo(s) com novo diâmetro, {MarcasGravadas} marca(s) 'Tubo NN' gravada(s), " +
            $"{PecasRemovidas} peça(s) antiga(s) removida(s) e {NosReconstruidos} nó(s) reconstruído(s)" +
            (NosComFalha > 0 ? $" ({NosComFalha} nó(s) ficaram ligados direto, sem peça — veja o relatório)" : "") +
            (TagsNovas > 0 ? $"; {TagsNovas} tag(s) nova(s) nas vistas isométricas." : ".");
    }

    /// <summary>
    /// Aplicação atômica do dimensionamento (uma única Transaction), em 4 etapas:
    ///  1) mapeia a topologia (nós = peças entre tubos) e remove as peças dos nós em que algum diâmetro muda;
    ///  2) aplica diâmetros e marcas "Tubo NN" em todos os tubos de uma vez e regenera;
    ///  3) recria joelhos, tês e reduções com o PipeFittingAutoConnector;
    ///  4) atualiza as tags das vistas isométricas já criadas.
    /// Trocar o diâmetro com a peça ainda ligada força o Revit a redimensionar a família (Amanco) e gera
    /// "Line is too short" / "Can't create surface of revolution"; por isso as peças saem antes e voltam depois.
    /// </summary>
    internal static class AtualizacaoRedeRevitService
    {
        private const double ToleranciaFt = 0.05;
        private const double MudancaMinimaFt = 0.0001;

        private sealed class No
        {
            public XYZ Ponto = XYZ.Zero;
            public readonly HashSet<long> TubosIds = new();
        }

        /// <summary>
        /// Aplica o dimensionamento; se o Revit reverter tudo por causa de alguns tubos (ex.: "Line is too short": com a bitola nova
        /// as peças não cabem no tubo curto), tenta de novo mantendo a bitola atual SÓ nesses tubos (até 3 vezes). Antes um único tubo
        /// curto — às vezes de um traçado antigo — desfazia o dimensionamento da rede inteira.
        /// </summary>
        public static ResultadoAtualizacaoRede Aplicar(
            Document doc,
            RevitNetworkExtractionResult extracao,
            NetworkCalculationResult calculo)
        {
            var preservar = new HashSet<long>();
            for (int tentativa = 0; ; tentativa++)
            {
                ColetorDeFalhasSmartHidro.IdsDoUltimoErro.Clear();
                try
                {
                    var r = AplicarUmaVez(doc, extracao, calculo, preservar);
                    if (preservar.Count > 0)
                    {
                        RelatorioOperacao.RecuperadoPorNovaTentativa();
                        var avisos = r.Avisos.ToList();
                        avisos.Add($"{preservar.Count} tubo(s) mantiveram a bitola anterior porque com a nova as peças não cabiam (trecho curto): ids {string.Join(", ", preservar)}. Alongue esses trechos ou ajuste à mão.");
                        foreach (var id in preservar) RelatorioOperacao.RegistrarAviso("Bitola mantida: com a nova as conexões não cabem neste tubo (trecho curto).", new ElementId(id));
                        return r with { Avisos = avisos };
                    }
                    return r;
                }
                catch (OperacaoRevertidaException) when (tentativa < 3 && ColetorDeFalhasSmartHidro.IdsDoUltimoErro.Count > 0)
                {
                    int antes = preservar.Count;
                    foreach (var id in ColetorDeFalhasSmartHidro.IdsDoUltimoErro) preservar.Add(id);
                    if (preservar.Count == antes) throw;
                }
            }
        }

        private static ResultadoAtualizacaoRede AplicarUmaVez(
            Document doc,
            RevitNetworkExtractionResult extracao,
            NetworkCalculationResult calculo,
            HashSet<long> preservar)
        {
            ArgumentNullException.ThrowIfNull(doc);
            ArgumentNullException.ThrowIfNull(extracao);
            ArgumentNullException.ThrowIfNull(calculo);

            var avisos = new List<string>();
            int atualizados = 0, marcas = 0, removidas = 0, reconstruidos = 0, falhas = 0, tagsNovas = 0;

            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Aplicar Dimensionamento (rede inteira)");
            tx.Start();
            try
            {
                // ---- alvo: tubo → novo diâmetro (pés), já ajustado ao tamanho que a família do tipo de tubo realmente oferece
                var alvo = new Dictionary<long, double>();
                var tubos = new Dictionary<long, Pipe>();
                foreach (var seg in calculo.Segments)
                {
                    if (seg.SelectedDiameterMm <= 0) continue;
                    if (!extracao.PipesBySegmentId.TryGetValue(seg.SegmentId, out var lista)) continue;
                    foreach (var tubo in lista)
                    {
                        if (!tubo.IsValidObject || preservar.Contains(tubo.Id.Value)) continue;
                        tubos[tubo.Id.Value] = tubo;
                        alvo[tubo.Id.Value] = ResolverDiametroNominalFt(tubo, seg.SelectedDiameterMm);
                    }
                }

                var mudam = alvo.Where(kv => Math.Abs((tubos[kv.Key].get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0) - kv.Value) > MudancaMinimaFt)
                                .Select(kv => kv.Key).ToHashSet();

                // ---- Etapa 1: topologia dos nós onde houve mudança + remoção das peças antigas
                var nos = MapearTopologia(doc, tubos, mudam, avisos, out var pecasParaRemover);
                foreach (var id in pecasParaRemover)
                {
                    try { doc.Delete(id); removidas++; }
                    catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Peça antiga não removida", id); }
                }
                if (removidas > 0) doc.Regenerate();

                // ---- Etapa 2: diâmetros + marcas em todos os tubos de uma vez
                foreach (var (id, diam) in alvo)
                {
                    var tubo = tubos[id];
                    if (!tubo.IsValidObject || !mudam.Contains(id)) continue;
                    var p = tubo.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (p == null || p.IsReadOnly) continue;
                    try { p.Set(diam); atualizados++; }
                    catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Diâmetro não aplicado", tubo.Id); avisos.Add($"Tubo {NomeDe(extracao, id)}: diâmetro não aplicado ({ex.Message})."); }
                }
                marcas = NomeacaoTubosRevit.GravarNomes(doc, extracao.NomesPorTubo);
                doc.Regenerate();

                // ---- Etapa 3: reconstrução dos nós
                foreach (var no in nos)
                {
                    using var sub = new SubTransaction(doc);
                    sub.Start();
                    try
                    {
                        bool ok = ReconstruirNo(doc, no);
                        if (ok) { sub.Commit(); reconstruidos++; }
                        else
                        {
                            // Nó não refeito: desfaz o que a tentativa mexeu (pontas esticadas) em vez de gravar um nó pela metade.
                            if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
                            falhas++;
                        }
                    }
                    catch (Exception ex)
                    {
                        try { sub.RollBack(); } catch (Exception exRb) { RelatorioOperacao.Registrar(exRb); }
                        RelatorioOperacao.Registrar(ex, $"Nó em ({no.Ponto.X:F2}; {no.Ponto.Y:F2}; {no.Ponto.Z:F2}) pés não reconstruído");
                        falhas++;
                    }
                }
                doc.Regenerate();

                // ---- Etapa 4: tags e anotações das vistas isométricas já criadas
                tagsNovas = AtualizarTagsDasVistas(doc, avisos);

                tx.ConfirmarOuFalhar();
            }
            catch
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                throw;
            }

            foreach (var a in avisos) RelatorioOperacao.RegistrarAviso(a);
            return new ResultadoAtualizacaoRede(atualizados, marcas, removidas, reconstruidos, falhas, tagsNovas, avisos);
        }

        // ------------------------------------------------------------------ etapa 1

        private static List<No> MapearTopologia(
            Document doc, Dictionary<long, Pipe> tubos, HashSet<long> mudam, List<string> avisos, out List<ElementId> remover)
        {
            remover = new List<ElementId>();
            var nos = new List<No>();
            var vistas = new HashSet<long>();

            foreach (var id in mudam)
            {
                var tubo = tubos[id];
                if (tubo.ConnectorManager == null) continue;
                foreach (Connector c in tubo.ConnectorManager.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End) continue;
                    foreach (Connector outro in c.AllRefs)
                    {
                        if (outro.Owner is not FamilyInstance peca) continue;
                        if (peca.Category?.Id.Value != (long)BuiltInCategory.OST_PipeFitting) continue;
                        if (!vistas.Add(peca.Id.Value)) continue;

                        // só reconstrói peças ligadas EXCLUSIVAMENTE a tubos (joelho, tê, redução, luva)
                        var donos = new List<Pipe>();
                        bool soTubos = true;
                        var cm = peca.MEPModel?.ConnectorManager;
                        if (cm == null) continue;
                        foreach (Connector cp in cm.Connectors)
                            foreach (Connector viz in cp.AllRefs)
                            {
                                if (viz.Owner.Id == peca.Id) continue;
                                if (viz.Owner is Pipe pv) { if (!donos.Any(d => d.Id == pv.Id)) donos.Add(pv); }
                                else soTubos = false;
                            }
                        if (!soTubos || donos.Count < 2)
                        {
                            avisos.Add($"Peça {peca.Id.Value} ({peca.Symbol?.FamilyName}) liga outro tipo de elemento; foi mantida e o diâmetro dos tubos vizinhos pode precisar de ajuste manual.");
                            continue;
                        }

                        XYZ ponto = (peca.Location as LocationPoint)?.Point ?? cm.Connectors.Cast<Connector>().First().Origin;
                        var no = new No { Ponto = ponto };
                        foreach (var d in donos) no.TubosIds.Add(d.Id.Value);
                        nos.Add(no);
                        remover.Add(peca.Id);
                    }
                }
            }
            return nos;
        }

        // ------------------------------------------------------------------ etapa 3

        private static bool ReconstruirNo(Document doc, No no)
        {
            var tubos = no.TubosIds
                .Select(i => doc.GetElement(new ElementId(i)) as Pipe)
                .Where(p => p != null && p.IsValidObject).Cast<Pipe>().ToList();
            if (tubos.Count < 2) return false;

            // leva a ponta aberta de cada tubo até o ponto do nó (a peça removida deixava uma folga)
            foreach (var t in tubos) EstenderPontaAte(t, no.Ponto);
            doc.Regenerate();

            int abertas = tubos.Sum(t => AbertasPerto(t, no.Ponto).Count);
            if (abertas >= 3)
                return ConstrutorRedeRevit.CriarTe(doc, tubos, no.Ponto);

            int n = PipeFittingAutoConnector.ConnectPipesWithElbows(doc, tubos);
            return n > 0 || tubos.All(t => AbertasPerto(t, no.Ponto).Count == 0);
        }

        private static List<Connector> AbertasPerto(Pipe tubo, XYZ ponto)
        {
            var r = new List<Connector>();
            if (tubo.ConnectorManager == null) return r;
            foreach (Connector c in tubo.ConnectorManager.Connectors)
                if (!c.IsConnected && c.ConnectorType == ConnectorType.End && c.Origin.DistanceTo(ponto) <= ToleranciaFt * 2) r.Add(c);
            return r;
        }

        private static void EstenderPontaAte(Pipe tubo, XYZ ponto)
        {
            if (tubo.Location is not LocationCurve lc || lc.Curve is not Line linha) return;
            XYZ p0 = linha.GetEndPoint(0), p1 = linha.GetEndPoint(1);
            var proj = linha.Project(ponto);
            if (proj == null) return;
            // só se o eixo do tubo passa pelo nó (peça removida de um nó reto/em esquina)
            XYZ sobreEixo = p0 + (p1 - p0).Normalize().Multiply((ponto - p0).DotProduct((p1 - p0).Normalize()));
            if (sobreEixo.DistanceTo(ponto) > ToleranciaFt) return;

            double d0 = p0.DistanceTo(ponto), d1 = p1.DistanceTo(ponto);
            bool mexeFim = d1 <= d0;
            Connector? ponta = AbertasMaisPerto(tubo, mexeFim ? p1 : p0);
            if (ponta == null || ponta.IsConnected) return; // ponta já ligada a outra peça: não mexe
            XYZ novoA = mexeFim ? p0 : ponto;
            XYZ novoB = mexeFim ? ponto : p1;
            if (novoA.DistanceTo(novoB) < 0.01) return;
            try { lc.Curve = Line.CreateBound(novoA, novoB); }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Ponta do tubo não estendida até o nó", tubo.Id); }
        }

        private static Connector? AbertasMaisPerto(Pipe tubo, XYZ ponto)
        {
            Connector? melhor = null; double dm = double.MaxValue;
            if (tubo.ConnectorManager == null) return null;
            foreach (Connector c in tubo.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End) continue;
                double d = c.Origin.DistanceTo(ponto);
                if (d < dm) { dm = d; melhor = c; }
            }
            return melhor;
        }

        // ------------------------------------------------------------------ diâmetro nominal da família

        /// <summary>
        /// O dimensionamento trabalha com diâmetro interno; a família (Amanco etc.) só aceita os tamanhos da sua tabela. Escolhe o
        /// tamanho mais próximo (interno ou nominal) — diâmetro fora da tabela é o que quebra a geometria das peças.
        /// </summary>
        internal static double ResolverDiametroNominalFt(Pipe tubo, double diametroMm)
        {
            double alvoFt = UnitUtils.ConvertToInternalUnits(diametroMm, UnitTypeId.Millimeters);
            try
            {
                var segmento = tubo.PipeSegment;
                if (segmento == null) return alvoFt;
                MEPSize? melhor = null; double melhorDist = double.MaxValue;
                foreach (MEPSize s in segmento.GetSizes())
                {
                    if (!s.UsedInSizeLists) continue;
                    double dist = Math.Min(Math.Abs(s.InnerDiameter - alvoFt), Math.Abs(s.NominalDiameter - alvoFt));
                    if (dist < melhorDist) { melhorDist = dist; melhor = s; }
                }
                // só adota o tamanho da tabela se ele for realmente próximo (≤ 4 mm); senão mantém o pedido
                if (melhor != null && melhorDist <= UnitUtils.ConvertToInternalUnits(4.0, UnitTypeId.Millimeters))
                    return melhor.NominalDiameter;
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Tabela de tamanhos do tipo de tubo não lida", tubo.Id); }
            return alvoFt;
        }

        // ------------------------------------------------------------------ etapa 4

        private static int AtualizarTagsDasVistas(Document doc, List<string> avisos)
        {
            int novas = 0;
            bool temFamiliaTag = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_PipeTags).Any();
            if (!temFamiliaTag) return 0;

            foreach (var vista in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>())
            {
                if (vista.IsTemplate || !vista.IsLocked || !vista.IsSectionBoxActive) continue;
                if (!vista.Name.Contains("Isométrico", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var elementos = IsometricoExecutivoVisual.ElementosNaCaixa(doc, vista.GetSectionBox());
                    var r = IsometricoExecutivoVisual.Anotar(doc, vista, elementos, podeEtiquetar: true, maxCotas: 0);
                    novas += r.Tags;
                }
                catch (Exception ex)
                {
                    RelatorioOperacao.Registrar(ex, $"Tags da vista '{vista.Name}' não atualizadas");
                    avisos.Add($"Vista '{vista.Name}': tags não atualizadas ({ex.Message}).");
                }
            }
            return novas;
        }

        private static string NomeDe(RevitNetworkExtractionResult e, long id) => e.NomesPorTubo.TryGetValue(id, out var n) ? n : id.ToString();
    }
}
