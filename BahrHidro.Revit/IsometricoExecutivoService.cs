using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Revit
{
    public sealed class IsometricoAmbienteExternalEventHandler : IExternalEventHandler
    {
        public void Execute(UIApplication uiApp)
        {
            // Auditoria C13: escopo de relatório — falhas registradas aparecem na mensagem final.
            using var relatorioOperacao = RelatorioOperacao.Iniciar(GetName());
            try
            {
                string resumo = IsometricoExecutivoService.GerarIsometricosPorAmbiente(uiApp);
                RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Isométricos 3D por Ambiente", resumo);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Aviso", $"Não foi possível gerar os isométricos por ambiente:\n{ex.Message}");
            }
        }

        public string GetName() => "SmartHidro.IsometricosPorAmbiente";
    }

    public static class IsometricoExecutivoService
    {
        private static IsometricoAmbienteExternalEventHandler? _handler;
        private static ExternalEvent? _externalEvent;

        private sealed class AmbienteDetectado
        {
            public string Nome { get; set; } = string.Empty;
            public string Nivel { get; set; } = string.Empty;
            public Func<XYZ, bool> ContemPonto { get; set; } = _ => false;
            public BoundingBoxXYZ? Bounds { get; set; }
            public List<Element> Elementos { get; } = new();
        }

        public static void Inicializar(UIControlledApplication application)
        {
            _handler = new IsometricoAmbienteExternalEventHandler();
            _externalEvent = ExternalEvent.Create(_handler);
            IsometricoAmbientePlanner.GerarIsometricosPorAmbienteCallback = SolicitarGeracaoPorAmbiente;
        }

        public static string SolicitarGeracaoPorAmbiente()
        {
            if (_handler == null || _externalEvent == null)
            {
                _handler = new IsometricoAmbienteExternalEventHandler();
                _externalEvent = ExternalEvent.Create(_handler);
            }

            var req = _externalEvent.Raise();
            return req == ExternalEventRequest.Accepted
                ? "Gerando vistas isométricas 3D separadas por ambiente no Revit 2026..."
                : $"Solicitação enviada ao Revit (Status: {req}). Clique na janela do Revit para processar.";
        }

        public static string GerarIsometricosPorAmbiente(UIApplication uiApp)
        {
            UIDocument? uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null)
                return "Nenhum projeto aberto no Revit.";

            Document doc = uidoc.Document;

            var viewFamilyType3D = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);

            if (viewFamilyType3D == null)
                return "Nenhum tipo de Vista 3D encontrado no template atual.";

            // 1. Coletar todos os aparelhos sanitários e tubulações do modelo
            var fixtures = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                .WhereElementIsNotElementType()
                .ToElements();

            var pipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .Cast<Pipe>()
                .Cast<Element>()
                .ToList();

            var fittings = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e =>
                    e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeFitting ||
                    e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeAccessory)
                .ToList();

            if (fixtures.Count == 0 && pipes.Count == 0)
                return "Nenhum aparelho sanitário ou tubulação encontrado no modelo.";

            // 2. Mapear ambientes (Rooms no hospedeiro, Rooms em vínculos RVT e Spaces MEP)
            var ambientes = ColetarAmbientesDisponiveis(doc);

            // 3. Associar cada aparelho sanitário ao seu ambiente
            var semAmbiente = new List<Element>();
            foreach (var fix in fixtures)
            {
                var pontosTeste = ObterPontosTesteElemento(fix);
                var amb = ambientes.FirstOrDefault(a => pontosTeste.Any(pt => a.ContemPonto(pt)));
                if (amb != null)
                    amb.Elementos.Add(fix);
                else
                    semAmbiente.Add(fix);
            }

            // 4. Associar tubulações e conexões aos ambientes onde estão inseridos
            foreach (var el in pipes.Concat(fittings))
            {
                var pontosTeste = ObterPontosTesteElemento(el);
                var amb = ambientes.FirstOrDefault(a => pontosTeste.Any(pt => a.ContemPonto(pt)));
                if (amb != null)
                {
                    amb.Elementos.Add(el);
                }
                else
                {
                    // Se o tubo estiver logo acima/abaixo ou na parede de um ambiente com aparelhos, associa por proximidade 3D
                    XYZ? centro = pontosTeste.FirstOrDefault();
                    if (centro != null)
                    {
                        var ambProximo = ambientes
                            .Where(a => a.Elementos.Count > 0 && a.Bounds != null)
                            .FirstOrDefault(a => PontoPertoDaCaixa(centro, a.Bounds!, margemXY: 2.5, margemZ: 2.5));
                        if (ambProximo != null)
                            ambProximo.Elementos.Add(el);
                    }
                }
            }

            // Filtrar apenas ambientes que realmente possuem instalações hidráulicas
            var setoresValidos = ambientes
                .Where(a => a.Elementos.Count > 0)
                .ToList();

            // 5. Fallback espacial: se não houver Rooms/Spaces no modelo, agrupa aparelhos e tubos por proximidade (banheiro/cozinha)
            if (setoresValidos.Count == 0)
            {
                setoresValidos = AgruparPorProximidadeEspacial(doc, fixtures, pipes, fittings);
            }

            if (setoresValidos.Count == 0)
                return "Não foi possível isolar setores molhados com tubulações no modelo.";

            View3D? primeiraVistaCriada = null;
            var nomesGerados = new List<string>();
            int vistasReaproveitadas = 0, vistasNovas = 0, vistasRemovidas = 0, vistasPreservadasEmPrancha = 0;
            int vistasSemTravar = 0, totalTags = 0;
            const int LimiteVistas = 15;
            int setoresIgnorados = Math.Max(0, setoresValidos.Count - LimiteVistas);

            using (var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Gerar Isométricos 3D por Ambiente"))
            {
                tx.Start();

                // -------------------------------------------------------------------------------
                // Auditoria C7: antes, TODAS as vistas "Smart Hidro - Isométrico..." eram apagadas a
                // cada execução — inclusive as já colocadas em pranchas, que perdiam viewports e
                // anotações manuais. Agora a vista de mesmo nome é REAPROVEITADA (section box,
                // câmera e cores atualizadas) e as obsoletas só são removidas se não estiverem em
                // nenhuma prancha.
                // -------------------------------------------------------------------------------
                const string PrefixoVista = "Smart Hidro - Isométrico";
                var vistasExistentes = new FilteredElementCollector(doc)
                    .OfClass(typeof(View3D))
                    .Cast<View3D>()
                    .Where(v => !v.IsTemplate && v.Name.StartsWith(PrefixoVista, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var vistasEmPrancha = new HashSet<long>(
                    new FilteredElementCollector(doc)
                        .OfClass(typeof(Viewport))
                        .Cast<Viewport>()
                        .Select(vp => vp.ViewId.Value));

                var nomesEmUso = new HashSet<string>(
                    new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .Select(v => v.Name),
                    StringComparer.OrdinalIgnoreCase);

                var vistasUsadasNestaExecucao = new HashSet<long>();

                int idx = 1;
                foreach (var setor in setoresValidos.Take(LimiteVistas))
                {
                    string rotuloBase = SanitizarNomeVista(
                        string.IsNullOrWhiteSpace(setor.Nivel)
                            ? setor.Nome
                            : $"{setor.Nome} ({setor.Nivel})");

                    string nomeVista = $"{PrefixoVista} 3D - {rotuloBase}";

                    View3D? v3d = null;
                    if (vistasExistentes.TryGetValue(nomeVista, out var existente) && !vistasUsadasNestaExecucao.Contains(existente.Id.Value))
                    {
                        v3d = existente;
                        vistasReaproveitadas++;
                    }
                    else
                    {
                        // Nome ocupado por outra vista (não reaproveitável): usa sufixo numérico
                        if (nomesEmUso.Contains(nomeVista))
                        {
                            nomeVista = $"{PrefixoVista} 3D - {idx:00} - {rotuloBase}";
                            if (vistasExistentes.TryGetValue(nomeVista, out var existenteNumerada) && !vistasUsadasNestaExecucao.Contains(existenteNumerada.Id.Value))
                            {
                                v3d = existenteNumerada;
                                vistasReaproveitadas++;
                            }
                        }

                        if (v3d == null)
                        {
                            v3d = View3D.CreateIsometric(doc, viewFamilyType3D.Id);
                            v3d.Name = nomeVista;
                            nomesEmUso.Add(nomeVista);
                            vistasNovas++;
                        }
                    }

                    vistasUsadasNestaExecucao.Add(v3d.Id.Value);
                    var refino = RefinarVistaIsometricaDetalhado(doc, v3d, setor.Elementos);
                    totalTags += refino.TagsInseridas;
                    if (!refino.Travada) vistasSemTravar++;

                    primeiraVistaCriada ??= v3d;
                    string statusTrava = !refino.Travada
                        ? $"NÃO travada: {refino.Aviso}"
                        : string.IsNullOrEmpty(refino.Aviso) ? $"{refino.TagsInseridas} tag(s)" : $"{refino.TagsInseridas} tag(s) — {refino.Aviso}";
                    nomesGerados.Add($"• {v3d.Name} ({setor.Elementos.Count} elementos | {statusTrava})");
                    idx++;
                }

                // Remove apenas vistas obsoletas do plugin que não estejam em prancha nem ativas
                var obsoletas = vistasExistentes.Values
                    .Where(v => !vistasUsadasNestaExecucao.Contains(v.Id.Value))
                    .ToList();
                var remover = new List<ElementId>();
                foreach (var v in obsoletas)
                {
                    if (vistasEmPrancha.Contains(v.Id.Value)) { vistasPreservadasEmPrancha++; continue; }
                    if (doc.ActiveView != null && v.Id == doc.ActiveView.Id) continue;
                    remover.Add(v.Id);
                }
                if (remover.Count > 0)
                {
                    doc.Delete(remover);
                    vistasRemovidas = remover.Count;
                }

                tx.ConfirmarOuFalhar();
            }

            // Abre automaticamente o primeiro isométrico gerado para visualização imediata
            if (primeiraVistaCriada != null)
            {
                try { uidoc.ActiveView = primeiraVistaCriada; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            var resumo = new System.Text.StringBuilder();
            resumo.AppendLine($"Isométricos 3D por ambiente: {nomesGerados.Count} vista(s) — {vistasNovas} nova(s), {vistasReaproveitadas} atualizada(s), {totalTags} tag(s) inserida(s).");
            resumo.AppendLine();
            resumo.AppendLine(string.Join("\n", nomesGerados));
            if (vistasRemovidas > 0)
                resumo.AppendLine($"\n{vistasRemovidas} vista(s) obsoleta(s) do Smart Hidro removida(s) (não estavam em pranchas).");
            if (vistasPreservadasEmPrancha > 0)
                resumo.AppendLine($"{vistasPreservadasEmPrancha} vista(s) obsoleta(s) PRESERVADA(S) por estarem em pranchas — revise e remova manualmente se desejar.");
            if (setoresIgnorados > 0)
                resumo.AppendLine($"\n⚠ {setoresIgnorados} ambiente(s) além do limite de {LimiteVistas} vistas NÃO foram gerados.");
            if (vistasSemTravar > 0)
                resumo.AppendLine($"\n⚠ {vistasSemTravar} vista(s) não puderam ser travadas; nelas o Revit não permite tags 3D.");
            return resumo.ToString().TrimEnd();
        }

        private static List<AmbienteDetectado> ColetarAmbientesDisponiveis(Document doc)
        {
            var lista = new List<AmbienteDetectado>();

            // A) Rooms no modelo hospedeiro
            var hostRooms = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<Room>()
                .Where(r => r.Area > 0)
                .ToList();

            foreach (var r in hostRooms)
            {
                string nome = r.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? r.Name ?? "Ambiente";
                string num = r.Number ?? "";
                string rotulo = string.IsNullOrWhiteSpace(num) ? nome : $"{nome} {num}".Trim();
                string nivel = r.Level?.Name ?? "";
                BoundingBoxXYZ? bb = r.get_BoundingBox(null);

                lista.Add(new AmbienteDetectado
                {
                    Nome = rotulo,
                    Nivel = nivel,
                    Bounds = bb,
                    ContemPonto = pt =>
                    {
                        try { return r.IsPointInRoom(pt); }
                        catch { return false; }
                    }
                });
            }

            // B) Spaces MEP no modelo hospedeiro
            var spaces = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_MEPSpaces)
                .WhereElementIsNotElementType()
                .Cast<Space>()
                .Where(s => s.Area > 0)
                .ToList();

            foreach (var sp in spaces)
            {
                // Auditoria E9: Space no mesmo lugar de um Room gerava um segundo isométrico do mesmo ambiente.
                XYZ? pontoSpace = (sp.Location as LocationPoint)?.Point;
                if (pontoSpace != null && hostRooms.Any(r => { try { return r.IsPointInRoom(pontoSpace); } catch (System.Exception) { return false; } }))
                    continue;

                string nome = sp.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? sp.Name ?? "Espaço";
                string num = sp.Number ?? "";
                string rotulo = string.IsNullOrWhiteSpace(num) ? nome : $"{nome} {num}".Trim();
                string nivel = sp.Level?.Name ?? "";
                BoundingBoxXYZ? bb = sp.get_BoundingBox(null);

                lista.Add(new AmbienteDetectado
                {
                    Nome = rotulo,
                    Nivel = nivel,
                    Bounds = bb,
                    ContemPonto = pt =>
                    {
                        try { return sp.IsPointInSpace(pt); }
                        catch { return false; }
                    }
                });
            }

            // C) Rooms dentro de modelos arquitetônicos vinculados (RevitLinkInstance)
            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;

                Transform totalTf = link.GetTotalTransform();
                Transform invTf = totalTf.Inverse;

                var linkRooms = new FilteredElementCollector(linkDoc)
                    .OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType()
                    .Cast<Room>()
                    .Where(r => r.Area > 0)
                    .ToList();

                foreach (var lr in linkRooms)
                {
                    string nome = lr.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? lr.Name ?? "Ambiente";
                    string num = lr.Number ?? "";
                    string rotulo = string.IsNullOrWhiteSpace(num) ? nome : $"{nome} {num}".Trim();
                    string nivel = lr.Level?.Name ?? "";
                    BoundingBoxXYZ? bbLocal = lr.get_BoundingBox(null);
                    BoundingBoxXYZ? bbGlobal = bbLocal == null ? null : new BoundingBoxXYZ
                    {
                        // Auditoria E9: com vínculo rotacionado, transformar só Min/Max inverte ou encolhe a caixa.
                        Min = CaixaTransformada(bbLocal, totalTf).Min,
                        Max = CaixaTransformada(bbLocal, totalTf).Max
                    };

                    lista.Add(new AmbienteDetectado
                    {
                        Nome = rotulo,
                        Nivel = nivel,
                        Bounds = bbGlobal,
                        ContemPonto = pt =>
                        {
                            try
                            {
                                XYZ ptLocal = invTf.OfPoint(pt);
                                return lr.IsPointInRoom(ptLocal);
                            }
                            catch { return false; }
                        }
                    });
                }
            }

            return lista;
        }

        private static List<AmbienteDetectado> AgruparPorProximidadeEspacial(
            Document doc,
            IList<Element> fixtures,
            IList<Element> pipes,
            IList<Element> fittings)
        {
            var grupos = new List<AmbienteDetectado>();
            var bases = fixtures.Count > 0 ? fixtures : pipes;
            var usados = new HashSet<long>();

            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            int seq = 1;
            foreach (var item in bases)
            {
                if (usados.Contains(item.Id.Value)) continue;
                XYZ? p0 = ObterPontosTesteElemento(item).FirstOrDefault();
                if (p0 == null) continue;

                string nivelNome = levels
                    .OrderBy(l => Math.Abs(l.Elevation - p0.Z))
                    .FirstOrDefault()?.Name ?? "";

                var grupo = new AmbienteDetectado
                {
                    Nome = $"Setor Molhado {seq:00}",
                    Nivel = nivelNome
                };

                // Agrupa elementos dentro de um raio de 3,3 m (11 pés) em XY e mesmo pavimento (Z <= 10 pés)
                foreach (var cand in bases)
                {
                    if (usados.Contains(cand.Id.Value)) continue;
                    XYZ? pc = ObterPontosTesteElemento(cand).FirstOrDefault();
                    if (pc == null) continue;

                    double dxy = Math.Sqrt(Math.Pow(pc.X - p0.X, 2) + Math.Pow(pc.Y - p0.Y, 2));
                    double dz = Math.Abs(pc.Z - p0.Z);
                    if (dxy <= 11.0 && dz <= 10.0)
                    {
                        grupo.Elementos.Add(cand);
                        usados.Add(cand.Id.Value);
                    }
                }

                BoundingBoxXYZ? bbGrupo = CalcularCaixaSetor(grupo.Elementos, margemPes: 2.5);
                if (bbGrupo != null)
                {
                    foreach (var extra in pipes.Concat(fittings))
                    {
                        if (grupo.Elementos.Any(e => e.Id == extra.Id)) continue;
                        XYZ? pe = ObterPontosTesteElemento(extra).FirstOrDefault();
                        if (pe != null && PontoPertoDaCaixa(pe, bbGrupo, margemXY: 1.5, margemZ: 1.5))
                            grupo.Elementos.Add(extra);
                    }
                }

                grupos.Add(grupo);
                seq++;
            }

            return grupos;
        }

        private static List<XYZ> ObterPontosTesteElemento(Element el)
        {
            var pts = new List<XYZ>();
            if (el.Location is LocationPoint lp)
            {
                pts.Add(lp.Point);
                pts.Add(lp.Point + new XYZ(0, 0, 1.5)); // eleva 45 cm acima do piso
                if (el is FamilyInstance fi)
                {
                    // Testa também 45 cm à frente e atrás da face da parede para aparelhos de parede
                    pts.Add(lp.Point + fi.FacingOrientation.Multiply(1.5) + new XYZ(0, 0, 1.5));
                    pts.Add(lp.Point - fi.FacingOrientation.Multiply(1.5) + new XYZ(0, 0, 1.5));
                }
            }
            else if (el.Location is LocationCurve lc)
            {
                pts.Add(lc.Curve.Evaluate(0.5, true));
                pts.Add(lc.Curve.GetEndPoint(0));
                pts.Add(lc.Curve.GetEndPoint(1));
            }
            return pts;
        }

        private static (XYZ Min, XYZ Max) CaixaTransformada(BoundingBoxXYZ bb, Transform tf)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (double x in new[] { bb.Min.X, bb.Max.X })
                foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
                    foreach (double z in new[] { bb.Min.Z, bb.Max.Z })
                    {
                        XYZ p = tf.OfPoint(new XYZ(x, y, z));
                        minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
                        maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
                    }
            return (new XYZ(minX, minY, minZ), new XYZ(maxX, maxY, maxZ));
        }

        private static bool PontoPertoDaCaixa(XYZ pt, BoundingBoxXYZ bb, double margemXY, double margemZ)
        {
            return pt.X >= bb.Min.X - margemXY && pt.X <= bb.Max.X + margemXY &&
                   pt.Y >= bb.Min.Y - margemXY && pt.Y <= bb.Max.Y + margemXY &&
                   pt.Z >= bb.Min.Z - margemZ && pt.Z <= bb.Max.Z + margemZ;
        }

        private static string SanitizarNomeVista(string raw)
        {
            string limpo = Regex.Replace(raw, @"[\\:\{\}\[\]\|;<>\?`~]", "-");
            limpo = Regex.Replace(limpo, @"\s+", " ").Trim();
            return limpo.Length > 45 ? limpo[..45].Trim() : limpo;
        }

        public sealed record RefinoIsometricoResultado(bool Travada, int TagsInseridas, string Aviso, int CotasInseridas = 0, string Quadrante = "");

        public static string RefinarVistaIsometrica(Document doc, View3D view3d, IList<Element>? elementosSetor = null)
        {
            var r = RefinarVistaIsometricaDetalhado(doc, view3d, elementosSetor);
            return r.Travada
                ? $"Vista '{view3d?.Name}' otimizada com {r.TagsInseridas} tags 3D."
                : $"Vista '{view3d?.Name}' configurada, mas não travada ({r.Aviso}); tags 3D não inseridas.";
        }

        public static RefinoIsometricoResultado RefinarVistaIsometricaDetalhado(Document doc, View3D view3d, IList<Element>? elementosSetor = null)
        {
            if (view3d == null || view3d.IsTemplate)
                return new RefinoIsometricoResultado(false, 0, "vista 3D inválida ou template");

            string aviso = string.Empty;

            var alvos = (elementosSetor != null && elementosSetor.Count > 0)
                ? elementosSetor.ToList()
                : new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType()
                    .Where(e =>
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeCurves ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeFitting ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeAccessory ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures)
                    .ToList();

            BoundingBoxXYZ? sectorBox = CalcularCaixaSetor(alvos, margemPes: IsometricoExecutivoVisual.FolgaPes);

            try { view3d.Discipline = ViewDiscipline.Plumbing; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            try { view3d.DetailLevel = ViewDetailLevel.Fine; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            try { view3d.DisplayStyle = DisplayStyle.HLR; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            try { view3d.Scale = 25; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

            if (sectorBox != null)
            {
                try
                {
                    view3d.IsSectionBoxActive = true;
                    view3d.SetSectionBox(sectorBox);
                    view3d.CropBoxActive = false;
                    view3d.CropBoxVisible = false;
                }
                catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            // Mantém vínculos arquitetônicos visíveis em meio-tom (via Discipline = Plumbing) para dar contexto às paredes do banheiro
            var categoriasOcultar = new[]
            {
                BuiltInCategory.OST_Grids,
                BuiltInCategory.OST_Levels,
                BuiltInCategory.OST_VolumeOfInterest,
                BuiltInCategory.OST_Mass,
                BuiltInCategory.OST_Topography,
                BuiltInCategory.OST_Site,
                BuiltInCategory.OST_Rooms,
                BuiltInCategory.OST_MEPSpaces,
                BuiltInCategory.OST_Cameras,
                BuiltInCategory.OST_SectionBox
            };

            foreach (var bic in categoriasOcultar)
            {
                try
                {
                    var cat = Category.GetCategory(doc, bic);
                    if (cat != null && view3d.CanCategoryBeHidden(cat.Id))
                        view3d.SetCategoryHidden(cat.Id, true);
                }
                catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            // Auditoria E9: cores por FILTRO de tipo de sistema (atualiza sozinho para tubos novos e não incha o
            // modelo). A sobreposição elemento a elemento fica só para o que o filtro não cobre (ex.: aparelhos).
            var cobertosPorFiltro = AplicarFiltrosDeSistema(doc, view3d, alvos);
            foreach (var el in alvos.Where(e => !cobertosPorFiltro.Contains(e.Id)))
            {
                // Auditoria C8: cor pela classificação MEP (antes "Domestic Cold Water" saía marrom, como esgoto).
                var cor = DetalhamentoFinoPlanner.ObterCorSistemaABNT(RevitSystemResolver.Resolver(el));
                var ogs = new OverrideGraphicSettings();
                var c = new Color(cor.R, cor.G, cor.B);
                ogs.SetProjectionLineColor(c);
                ogs.SetCutLineColor(c);
                ogs.SetProjectionLineWeight(cor.LineWeight);
                try { view3d.SetElementOverrides(el.Id, ogs); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            // Hierarquia executiva: arquitetura/louças em meio-tom + 65% de transparência, rede opaca; coluna exclusiva de VD em cor própria.
            try
            {
                IsometricoExecutivoVisual.AplicarHierarquia(doc, view3d);
                IsometricoExecutivoVisual.AplicarCorDescargaExclusiva(view3d, alvos);
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

            string quadrante = string.Empty;

            // ---------------------------------------------------------------------------------
            // Auditoria C7: os vetores anteriores (forward = (-1, 1, -0,85), up = (-1, 1, 1,35))
            // formavam 74,7° entre si. ViewOrientation3D exige vetores perpendiculares e lançava
            // ArgumentsInconsistentException, engolida por catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); } — a vista nunca era travada e
            // nenhuma tag 3D era inserida. A câmera agora vem de IsometricCameraMath (testada).
            // ---------------------------------------------------------------------------------
            if (sectorBox != null)
            {
                try
                {
                    if (view3d.IsLocked) view3d.Unlock(); // vista reaproveitada: destrava para reorientar

                    XYZ center = (sectorBox.Min + sectorBox.Max) * 0.5;
                    // Câmera anti-obstrução: 4 quadrantes avaliados contra as normais das paredes hospedeiras (Core, testado).
                    var trechosIso = IsometricoExecutivoVisual.ExtrairTrechos(doc, alvos);
                    Vetor3 f, u;
                    if (trechosIso.Count > 0)
                    {
                        var escolha = IsometricCameraSelector.Escolher(trechosIso);
                        f = escolha.Forward; u = escolha.Up; quadrante = escolha.Quadrante.ToString();
                    }
                    else
                    {
                        (f, u) = IsometricCameraMath.Calcular(IsometricCameraMath.ForwardPadrao);
                        quadrante = "SE";
                    }
                    XYZ forward = new XYZ(f.X, f.Y, f.Z);
                    XYZ up = new XYZ(u.X, u.Y, u.Z);
                    double diag = (sectorBox.Max - sectorBox.Min).GetLength();
                    XYZ eye = center - forward.Multiply(Math.Max(22.0, diag * 1.5));

                    view3d.SetOrientation(new ViewOrientation3D(eye, up, forward));

                    if (view3d.CanSaveOrientation())
                        view3d.SaveOrientationAndLock();
                    else
                        aviso = "o Revit não permite salvar a orientação desta vista";
                }
                catch (Exception ex)
                {
                    aviso = $"falha ao orientar/travar a câmera: {ex.Message}";
                }
            }
            else
            {
                aviso = "nenhum elemento com geometria para definir a caixa de corte";
            }

            doc.Regenerate();

            int tagsInseridas = 0, cotasInseridas = 0;
            if (view3d.IsLocked)
            {
                bool temEtiquetaDeTubo = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_PipeTags)
                    .Any();
                try
                {
                    var anot = IsometricoExecutivoVisual.Anotar(doc, view3d, alvos, temEtiquetaDeTubo);
                    tagsInseridas = anot.Tags;
                    cotasInseridas = anot.Cotas;
                    var avisos = new List<string>();
                    if (!temEtiquetaDeTubo) avisos.Add("nenhuma família de Etiqueta de Tubo carregada no projeto — carregue uma para gerar tags 3D");
                    if (anot.FalhasTag > 0) avisos.Add($"{anot.FalhasTag} tag(s) não inserida(s): {anot.UltimaFalha}");
                    if (anot.FalhasCota > 0) avisos.Add($"{anot.FalhasCota} cota(s) de elevação não inserida(s) (sem referência de geometria)");
                    if (avisos.Count > 0) aviso = string.Join("; ", avisos);
                }
                catch (Exception ex)
                {
                    aviso = $"falha nas anotações: {ex.Message}";
                }
            }

            return new RefinoIsometricoResultado(view3d.IsLocked, tagsInseridas, aviso, cotasInseridas, quadrante);
        }

        private static readonly BuiltInCategory[] CategoriasFiltroSistema =
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves
        };

        /// <summary>
        /// Cria/reaproveita um filtro de vista por Tipo de Sistema de Tubulação presente no setor e aplica a
        /// cor ABNT correspondente. Retorna os elementos cobertos pelos filtros.
        /// </summary>
        private static HashSet<ElementId> AplicarFiltrosDeSistema(Document doc, View3D vista, IEnumerable<Element> elementos)
        {
            var cobertos = new HashSet<ElementId>();
            var categorias = CategoriasFiltroSistema.Select(c => new ElementId(c)).ToList();
            var paramSistema = new ElementId(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);

            var porSistema = elementos
                .Where(e => e.Category != null && CategoriasFiltroSistema.Any(c => e.Category.Id.Value == (long)c))
                .Select(e => (Elemento: e, Sistema: e.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId()))
                .Where(x => x.Sistema != null && x.Sistema != ElementId.InvalidElementId)
                .GroupBy(x => x.Sistema!.Value);

            var filtrosExistentes = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement))
                .Cast<ParameterFilterElement>().ToDictionary(f => f.Name, f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var grupo in porSistema)
            {
                if (doc.GetElement(new ElementId(grupo.Key)) is not PipingSystemType tipoSistema) continue;
                string nomeFiltro = SanitizarNomeVista($"Smart Hidro - Sistema {tipoSistema.Name}");
                try
                {
                    if (!filtrosExistentes.TryGetValue(nomeFiltro, out var filtro))
                    {
                        var regra = ParameterFilterRuleFactory.CreateEqualsRule(paramSistema, tipoSistema.Id);
                        filtro = ParameterFilterElement.Create(doc, nomeFiltro, categorias, new ElementParameterFilter(regra));
                        filtrosExistentes[nomeFiltro] = filtro;
                    }
                    if (!vista.GetFilters().Contains(filtro.Id)) vista.AddFilter(filtro.Id);

                    var disciplina = RevitSystemResolver.DeClassificacao(tipoSistema.SystemClassification);
                    if (disciplina == BahrHidro.Core.Classification.DisciplinaHidraulica.Indefinida)
                        disciplina = BahrHidro.Core.Classification.SistemaHidraulicoClassifier.ClassificarPorNome(tipoSistema.Name);
                    var cor = DetalhamentoFinoPlanner.ObterCorSistemaABNT(disciplina);
                    var ogs = new OverrideGraphicSettings();
                    var c = new Color(cor.R, cor.G, cor.B);
                    ogs.SetProjectionLineColor(c);
                    ogs.SetCutLineColor(c);
                    ogs.SetProjectionLineWeight(cor.LineWeight);
                    vista.SetFilterOverrides(filtro.Id, ogs);

                    foreach (var x in grupo) cobertos.Add(x.Elemento.Id);
                }
                catch (System.Exception ex)
                {
                    RelatorioOperacao.Registrar(ex, $"Filtro de vista do sistema '{tipoSistema.Name}' (usada cor por elemento)");
                }
            }
            return cobertos;
        }

        private static BoundingBoxXYZ? CalcularCaixaSetor(IList<Element> elementos, double margemPes)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            bool achou = false;

            foreach (var el in elementos)
            {
                BoundingBoxXYZ? bb = el.get_BoundingBox(null);
                if (bb == null) continue;

                minX = Math.Min(minX, bb.Min.X);
                minY = Math.Min(minY, bb.Min.Y);
                minZ = Math.Min(minZ, bb.Min.Z);
                maxX = Math.Max(maxX, bb.Max.X);
                maxY = Math.Max(maxY, bb.Max.Y);
                maxZ = Math.Max(maxZ, bb.Max.Z);
                achou = true;
            }

            if (!achou) return null;

            return new BoundingBoxXYZ
            {
                Min = new XYZ(minX - margemPes, minY - margemPes, minZ - margemPes),
                Max = new XYZ(maxX + margemPes, maxY + margemPes, maxZ + margemPes)
            };
        }
    }
}
