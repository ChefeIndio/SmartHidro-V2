using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Camada Revit fina do isométrico executivo: extrai trechos/paredes (Extractor), delega a decisão ao Core
    /// (<see cref="IsometricCameraSelector"/>, <see cref="DetalhamentoFinoPlanner.ResolverColisoes(IList{TagBox2D}, IReadOnlyList{Segmento2D})"/>)
    /// e aplica o resultado na vista (Builder). Toda chamada acontece na thread principal do Revit.
    /// </summary>
    internal static class IsometricoExecutivoVisual
    {
        public const double FolgaMetros = 0.40;
        public const double FolgaPes = FolgaMetros / 0.3048;
        private const double PesParaMetros = 0.3048;

        private static readonly BuiltInCategory[] CategoriasContexto =
        {
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings,
            BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows,
            BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_Casework
        };

        private static readonly BuiltInCategory[] CategoriasRede =
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves
        };

        // ---------------------------------------------------------------- estilo da vista e cor da rede

        /// <summary>Estilo visual e nível de detalhe da vista conforme o perfil (padrão: sombreado com arestas, nível fino).</summary>
        public static void AplicarPerfil(View3D vista, PerfilVistaIsometrica? perfil = null)
        {
            perfil ??= PerfilVistaIsometrica.Padrao;
            try
            {
                vista.DetailLevel = perfil.Detalhe switch
                {
                    NivelDetalheVista.Grosso => ViewDetailLevel.Coarse,
                    NivelDetalheVista.Medio => ViewDetailLevel.Medium,
                    _ => ViewDetailLevel.Fine
                };
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            try
            {
                vista.DisplayStyle = perfil.Estilo switch
                {
                    EstiloVisualVista.Aramado => DisplayStyle.Wireframe,
                    EstiloVisualVista.LinhasOcultas => DisplayStyle.HLR,
                    EstiloVisualVista.Sombreado => DisplayStyle.Shading,
                    _ => DisplayStyle.ShadingWithEdges
                };
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
        }

        /// <summary>
        /// Sobreposição da rede na cor do sistema: linha na cor, espessura e superfície PREENCHIDA (padrão sólido, mesma cor), opaca,
        /// sem meio-tom. Só cor de linha deixava o tubo sem volume.
        /// </summary>
        public static OverrideGraphicSettings CriarOverrideRede(Document doc, SistemaCorABNT cor, PerfilVistaIsometrica? perfil = null)
        {
            perfil ??= PerfilVistaIsometrica.Padrao;
            var c = new Color(cor.R, cor.G, cor.B);
            var ogs = new OverrideGraphicSettings();
            ogs.SetProjectionLineColor(c);
            ogs.SetCutLineColor(c);
            ogs.SetProjectionLineWeight(cor.LineWeight);
            ogs.SetHalftone(false);
            ogs.SetSurfaceTransparency(0);
            if (perfil.PreencherRedeComCorSolida)
            {
                var solido = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                    .FirstOrDefault(fp => fp.GetFillPattern().IsSolidFill && fp.GetFillPattern().Target == FillPatternTarget.Drafting);
                if (solido != null)
                {
                    ogs.SetSurfaceForegroundPatternId(solido.Id);
                    ogs.SetSurfaceForegroundPatternColor(c);
                }
            }
            return ogs;
        }

        // ---------------------------------------------------------------- hierarquia gráfica

        /// <summary>Arquitetura e louças em meio-tom + 65% de transparência; tubos, conexões e registros opacos.</summary>
        public static int AplicarHierarquia(Document doc, View3D vista)
        {
            int aplicadas = 0;
            foreach (var bic in CategoriasContexto)
            {
                try
                {
                    var cat = Category.GetCategory(doc, bic);
                    if (cat == null || !vista.CanCategoryBeHidden(cat.Id)) continue;
                    vista.SetCategoryHidden(cat.Id, false);
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetHalftone(true);
                    ogs.SetSurfaceTransparency(PerfilVistaIsometrica.Padrao.TransparenciaContextoPercent);
                    vista.SetCategoryOverrides(cat.Id, ogs);
                    aplicadas++;
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }

            foreach (var bic in CategoriasRede)
            {
                try
                {
                    var cat = Category.GetCategory(doc, bic);
                    if (cat == null) continue;
                    vista.SetCategoryHidden(cat.Id, false);
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetHalftone(false);
                    ogs.SetSurfaceTransparency(0);
                    vista.SetCategoryOverrides(cat.Id, ogs);
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }
            return aplicadas;
        }

        /// <summary>Destaca (cor normativa própria) tubos/conexões da coluna exclusiva da válvula de descarga.</summary>
        public static int AplicarCorDescargaExclusiva(View3D vista, IEnumerable<Element> elementos)
        {
            var cor = DetalhamentoFinoPlanner.CorDescargaExclusiva;
            int n = 0;
            foreach (var el in elementos)
            {
                if (el.Category == null || !CategoriasRede.Any(b => el.Category.Id.Value == (long)b)) continue;
                if (!EhDescargaExclusiva(el)) continue;
                var ogs = CriarOverrideRede(vista.Document, cor);
                try { vista.SetElementOverrides(el.Id, ogs); n++; } catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }
            return n;
        }

        public static bool EhDescargaExclusiva(Element el)
        {
            string? coment = el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString();
            if (DetalhamentoFinoPlanner.EhDescargaExclusiva(coment)) return true;
            string? sist = el.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString();
            if (DetalhamentoFinoPlanner.EhDescargaExclusiva(sist)) return true;
            ElementId? tipoSist = el.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId();
            if (tipoSist != null && tipoSist != ElementId.InvalidElementId &&
                el.Document.GetElement(tipoSist) is Element t && DetalhamentoFinoPlanner.EhDescargaExclusiva(t.Name)) return true;
            return false;
        }

        /// <summary>Tubos, conexões, registros e aparelhos que tocam a caixa (usado pelos fluxos que delegam ao serviço unificado).</summary>
        public static List<Element> ElementosNaCaixa(Document doc, BoundingBoxXYZ caixa)
        {
            var filtro = new BoundingBoxIntersectsFilter(new Outline(caixa.Min, caixa.Max));
            var cats = new List<BuiltInCategory>(CategoriasRede.Take(3)) { BuiltInCategory.OST_PlumbingFixtures };
            return new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(cats))
                .WherePasses(filtro).WhereElementIsNotElementType().ToList();
        }

        // ---------------------------------------------------------------- câmera

        public static List<TrechoIso> ExtrairTrechos(Document doc, IEnumerable<Element> elementos)
        {
            var paredes = new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>()
                .Where(w => w.Location is LocationCurve)
                .Select(w => (Parede: w, Curva: ((LocationCurve)w.Location).Curve, Meia: Math.Max(w.Width, 0.1) / 2.0))
                .ToList();

            var lista = new List<TrechoIso>();
            foreach (var pipe in elementos.OfType<Pipe>())
            {
                if (pipe.Location is not LocationCurve lc || lc.Curve == null) continue;
                XYZ a = lc.Curve.GetEndPoint(0), b = lc.Curve.GetEndPoint(1);
                XYZ mid = (a + b) * 0.5;
                double? nx = null, ny = null;
                double melhor = double.MaxValue;
                foreach (var (parede, curva, meia) in paredes)
                {
                    XYZ planoMid = new XYZ(mid.X, mid.Y, curva.GetEndPoint(0).Z);
                    var proj = curva.Project(planoMid);
                    if (proj == null) continue;
                    double d = proj.Distance;
                    double limite = meia + 0.5; // meia espessura + raio + folga de fixação (pés)
                    if (d > limite || d >= melhor) continue;
                    XYZ v = new XYZ(mid.X - proj.XYZPoint.X, mid.Y - proj.XYZPoint.Y, 0);
                    XYZ o = parede.Orientation;
                    double sinal = (o.X * v.X + o.Y * v.Y) >= 0 ? 1.0 : -1.0;
                    var ori = new XYZ(o.X * sinal, o.Y * sinal, 0);
                    double l = Math.Sqrt(ori.X * ori.X + ori.Y * ori.Y);
                    if (l < 1e-9) continue;
                    melhor = d; nx = ori.X / l; ny = ori.Y / l;
                }

                string sist = pipe.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() ?? string.Empty;
                double dn = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() * PesParaMetros * 1000.0 ?? 0;
                lista.Add(new TrechoIso(pipe.Id.Value,
                    new Vetor3(a.X * PesParaMetros, a.Y * PesParaMetros, a.Z * PesParaMetros),
                    new Vetor3(b.X * PesParaMetros, b.Y * PesParaMetros, b.Z * PesParaMetros),
                    sist, dn, nx, ny));
            }
            return lista;
        }

        // ---------------------------------------------------------------- etiquetas + cotas

        public sealed record ResultadoAnotacoes(int Tags, int Cotas, int FalhasTag, int FalhasCota, string UltimaFalha, string NotaFluxo);

        private sealed class Alvo
        {
            public Element El = null!;
            public XYZ Ponto = XYZ.Zero;
            public int Prioridade;
        }

        public static ResultadoAnotacoes Anotar(Document doc, View3D vista, IList<Element> alvos, bool podeEtiquetar, int maxTags = 60, int maxCotas = 24)
        {
            int tags = 0, cotas = 0, fTag = 0, fCota = 0;
            string ultima = string.Empty;
            string nota = MontarNotaFluxo(alvos);

            ViewOrientation3D ori = vista.GetOrientation();
            XYZ dir = ori.ForwardDirection.CrossProduct(ori.UpDirection).Normalize();
            XYZ cima = ori.UpDirection.Normalize();
            double U(XYZ p) => p.X * dir.X + p.Y * dir.Y + p.Z * dir.Z;
            double V(XYZ p) => p.X * cima.X + p.Y * cima.Y + p.Z * cima.Z;

            // segmentos dos tubos projetados na tela (para a etiqueta não ficar em cima de tubo)
            var segmentos = new List<Segmento2D>();
            foreach (var p in alvos.OfType<Pipe>())
                if (p.Location is LocationCurve lc && lc.Curve != null)
                {
                    XYZ a = lc.Curve.GetEndPoint(0), b = lc.Curve.GetEndPoint(1);
                    segmentos.Add(new Segmento2D(U(a), V(a), U(b), V(b)));
                }

            if (podeEtiquetar)
            {
                var jaEtiquetados = new HashSet<long>(
                    new FilteredElementCollector(doc, vista.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
                        .SelectMany(t => t.GetTaggedLocalElementIds()).Select(id => id.Value));

                var candidatos = ColetarAlvosDeTag(alvos).Where(a => !jaEtiquetados.Contains(a.El.Id.Value))
                    .OrderBy(a => a.Prioridade).Take(maxTags).ToList();

                const double larg = 0.95, alt = 0.26, recuo = 0.45; // pés (tag ~2,5 mm × escala 25)
                var caixas = new List<TagBox2D>();
                foreach (var c in candidatos)
                {
                    double u0 = U(c.Ponto) + recuo, v0 = V(c.Ponto) + recuo;
                    caixas.Add(new TagBox2D
                    {
                        ElementIdValue = c.El.Id.Value,
                        MinX = u0, MaxX = u0 + larg, MinY = v0, MaxY = v0 + alt
                    });
                }
                DetalhamentoFinoPlanner.ResolverColisoes(caixas, segmentos);

                for (int i = 0; i < candidatos.Count; i++)
                {
                    var c = candidatos[i]; var cx = caixas[i];
                    try
                    {
                        var refer = new Reference(c.El);
                        var tag = IndependentTag.Create(doc, vista.Id, refer, true, TagMode.TM_ADDBY_CATEGORY,
                            TagOrientation.Horizontal, c.Ponto);
                        if (tag == null) continue;
                        // cabeça = âncora deslocada no plano da tela pelo resultado do resolvedor 2D
                        double du = (cx.MinX + cx.MaxX) / 2 - U(c.Ponto) + cx.OffsetX;
                        double dv = (cx.MinY + cx.MaxY) / 2 - V(c.Ponto) + cx.OffsetY;
                        XYZ cabeca = c.Ponto + dir.Multiply(du) + cima.Multiply(dv);
                        tag.TagHeadPosition = cabeca;
                        try
                        {
                            tag.HasLeader = true;
                            tag.LeaderEndCondition = LeaderEndCondition.Free;
                            tag.SetLeaderEnd(refer, c.Ponto);
                            // cotovelo limpo: horizontal na tela, na altura da cabeça
                            tag.SetLeaderElbow(refer, c.Ponto + dir.Multiply(du * 0.5) + cima.Multiply(dv));
                        }
                        catch (Exception exLider) { RelatorioOperacao.Registrar(exLider); }
                        tags++;
                    }
                    catch (Exception ex) { fTag++; ultima = ex.Message; }
                }
            }

            foreach (var c in ColetarPontosDeConsumo(alvos).Take(maxCotas))
            {
                try
                {
                    var rf = ReferenciaParaCota(doc, vista, c.El, out XYZ origem);
                    if (rf == null) { fCota++; continue; }
                    XYZ bend = origem + dir.Multiply(0.5) + cima.Multiply(0.5);
                    XYZ fim = origem + dir.Multiply(0.9) + cima.Multiply(0.5);
                    var spot = doc.Create.NewSpotElevation(vista, rf, origem, bend, fim, origem, true);
                    if (spot != null) cotas++; else fCota++;
                }
                catch (Exception ex) { fCota++; ultima = ex.Message; }
            }

            if (!string.IsNullOrEmpty(nota))
            {
                try
                {
                    var p = vista.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);
                    if (p != null && !p.IsReadOnly) p.Set(nota);
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
            }
            return new ResultadoAnotacoes(tags, cotas, fTag, fCota, ultima, nota);
        }

        private static IEnumerable<Alvo> ColetarAlvosDeTag(IList<Element> alvos)
        {
            foreach (var el in alvos)
            {
                long cat = el.Category?.Id.Value ?? 0;
                if (el is Pipe p && p.Location is LocationCurve lc && lc.Curve != null)
                {
                    if (lc.Curve.Length < 0.65) continue;
                    // diâmetro/inclinação: tubos maiores e horizontais (esgoto) primeiro
                    bool descarga = EhDescargaExclusiva(el);
                    yield return new Alvo { El = el, Ponto = lc.Curve.Evaluate(0.5, true), Prioridade = descarga ? 0 : 3 };
                }
                else if (cat == (long)BuiltInCategory.OST_PipeAccessory && el.Location is LocationPoint lpa)
                    yield return new Alvo { El = el, Ponto = lpa.Point, Prioridade = 1 };
                else if (cat == (long)BuiltInCategory.OST_PipeFitting && el.Location is LocationPoint lpf)
                    yield return new Alvo { El = el, Ponto = lpf.Point, Prioridade = 2 };
                else if (cat == (long)BuiltInCategory.OST_PlumbingFixtures && el.Location is LocationPoint lpx)
                    yield return new Alvo { El = el, Ponto = lpx.Point, Prioridade = 4 };
            }
        }

        private static IEnumerable<Alvo> ColetarPontosDeConsumo(IList<Element> alvos)
        {
            foreach (var el in alvos)
            {
                long cat = el.Category?.Id.Value ?? 0;
                if ((cat == (long)BuiltInCategory.OST_PlumbingFixtures || cat == (long)BuiltInCategory.OST_PipeAccessory)
                    && el.Location is LocationPoint lp)
                    yield return new Alvo { El = el, Ponto = lp.Point, Prioridade = cat == (long)BuiltInCategory.OST_PlumbingFixtures ? 0 : 1 };
            }
        }

        private static Reference? ReferenciaParaCota(Document doc, View3D vista, Element el, out XYZ origem)
        {
            origem = XYZ.Zero;
            XYZ origemLocal = XYZ.Zero;
            var opts = new Options { ComputeReferences = true, View = vista, IncludeNonVisibleObjects = false };
            GeometryElement? geo = el.get_Geometry(opts);
            if (geo == null) return null;
            Reference? melhorRef = null;
            double melhorZ = double.MinValue;

            void Visitar(GeometryElement g)
            {
                foreach (GeometryObject go in g)
                {
                    if (go is Solid s && s.Faces.Size > 0)
                    {
                        foreach (Face f in s.Faces)
                        {
                            if (f is not PlanarFace pf || f.Reference == null) continue;
                            if (Math.Abs(pf.FaceNormal.Z) < 0.9) continue; // face horizontal
                            XYZ o = pf.Origin;
                            if (pf.FaceNormal.Z > 0 && o.Z > melhorZ)
                            {
                                melhorZ = o.Z; melhorRef = f.Reference; origemLocal = o;
                            }
                        }
                    }
                    else if (go is GeometryInstance gi)
                    {
                        try { Visitar(gi.GetInstanceGeometry()); } catch (Exception ex) { RelatorioOperacao.Registrar(ex); }
                    }
                }
            }
            Visitar(geo);
            origem = origemLocal;
            return melhorRef;
        }

        /// <summary>Texto de origem/destino do fluxo (vai para o campo "Descrição" da vista, visível na prancha).</summary>
        public static string MontarNotaFluxo(IEnumerable<Element> alvos)
        {
            bool agua = false, esgoto = false;
            foreach (var p in alvos.OfType<Pipe>())
            {
                string nome = p.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() ?? string.Empty;
                var d = BahrHidro.Core.Classification.SistemaHidraulicoClassifier.ClassificarPorNome(nome);
                if (d == BahrHidro.Core.Classification.DisciplinaHidraulica.Esgoto) esgoto = true;
                else if (d == BahrHidro.Core.Classification.DisciplinaHidraulica.AguaFria ||
                         d == BahrHidro.Core.Classification.DisciplinaHidraulica.AguaQuente || EhDescargaExclusiva(p)) agua = true;
            }
            var partes = new List<string>();
            if (agua) partes.Add("Vem da Prumada / Barrilete");
            if (esgoto) partes.Add("Vai para TQ");
            return string.Join(" | ", partes);
        }
    }
}
