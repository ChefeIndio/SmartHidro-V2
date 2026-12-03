using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Routing;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Camada 1 (Extrator): lê o modelo e devolve DTOs puros de BahrHidro.Core.Routing. Não decide nada de traçado.
    /// Hoje reaproveita o contexto arquitetônico do RevitAutoRouter (paredes, vãos, perfis de aço, com vínculos);
    /// a unificação com o RevitSpatialCache fica para a etapa de faxina.
    /// </summary>
    internal static class ExtratorCenaRevit
    {
        private const double PesParaMetros = 0.3048;

        /// <summary>Paredes do contexto arquitetônico (pés) como DTOs do Core (metros). Ids "P0", "P1"… na ordem do contexto.</summary>
        internal static List<ParedeCena> ParedesDoContexto(RevitAutoRouter.RoutingSpatialContext contexto)
            => contexto.Walls.Select((w, i) => new ParedeCena(
                "P" + i.ToString(CultureInfo.InvariantCulture),
                w.X1 * PesParaMetros, w.Y1 * PesParaMetros, w.X2 * PesParaMetros, w.Y2 * PesParaMetros,
                w.Width * PesParaMetros, w.MinZ * PesParaMetros, w.MaxZ * PesParaMetros)).ToList();

        /// <param name="idParaPonto">saída: Id do aparelho na cena → ponto original (para ligar ao conector real).</param>
        public static CenaHidraulica Extrair(
            RevitAutoRouter.RoutingSpatialContext contexto,
            IReadOnlyList<DetectedRoutingPoint> pontos,
            double cotaPisoM,
            double diametroMm,
            (string Nome, double XFt, double YFt, double ZFt, double DirX, double DirY)? origem,
            bool incluirObstaculos,
            out Dictionary<string, DetectedRoutingPoint> idParaPonto,
            IReadOnlyList<SegmentoTracado>? redesExistentes = null)
        {
            idParaPonto = new Dictionary<string, DetectedRoutingPoint>();
            var aparelhos = new List<AparelhoCena>();
            for (int i = 0; i < pontos.Count; i++)
            {
                var p = pontos[i];
                string id = i.ToString(CultureInfo.InvariantCulture);
                idParaPonto[id] = p;
                aparelhos.Add(new AparelhoCena(id, p.Name, p.FixtureCategory, p.X, p.Y, p.BaseZ, p.PointHeightMeters,
                    p.OutwardDirX, p.OutwardDirY, p.Weight, diametroMm));
            }

            var paredes = ParedesDoContexto(contexto);

            // portas e janelas SEMPRE entram (nenhum tubo pode cortar um vão); perfis de steel frame só quando pedido
            var obstaculos = new List<ObstaculoCena>();
            obstaculos.AddRange(contexto.OpeningObstacles.Select(b => Caixa("Porta/Janela", b)));
            if (incluirObstaculos) obstaculos.AddRange(contexto.SteelObstacles.Select(b => Caixa("Steel Frame", b)));

            OrigemCena? o = origem is { } s
                ? new OrigemCena(s.Nome, s.XFt * PesParaMetros, s.YFt * PesParaMetros, s.ZFt * PesParaMetros, s.DirX, s.DirY)
                : null;

            return new CenaHidraulica(aparelhos, paredes, obstaculos, cotaPisoM, null, o, redesExistentes);
        }

        /// <summary>
        /// Ambientes (Rooms) do modelo e dos vínculos, em planta e em metros. Room sem área, sem contorno ou sem caixa envolvente é ignorado.
        /// Externo = nome com projeção/cobertura/externo/jardim/quintal (<see cref="GeometriaAmbiente.PalavrasExterno"/>).
        /// </summary>
        public static List<AmbienteCena> LerAmbientes(Document doc)
        {
            var r = new List<AmbienteCena>();
            void Ler(Document d, Transform tr)
            {
                var opcoes = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
                foreach (var room in new FilteredElementCollector(d).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Autodesk.Revit.DB.Architecture.Room>())
                {
                    try
                    {
                        if (room.Area <= 0) continue;
                        var bb = room.get_BoundingBox(null);
                        var lacos = room.GetBoundarySegments(opcoes);
                        if (bb == null || lacos == null || lacos.Count == 0) continue;
                        var contorno = new List<(double X, double Y)>();
                        foreach (var seg in lacos[0])   // 1º laço = contorno externo
                        {
                            var p = tr.OfPoint(seg.GetCurve().GetEndPoint(0));
                            contorno.Add((p.X * PesParaMetros, p.Y * PesParaMetros));
                        }
                        if (contorno.Count < 3) continue;
                        string nome = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? room.Name ?? "";
                        double z0 = tr.OfPoint(bb.Min).Z * PesParaMetros, z1 = tr.OfPoint(bb.Max).Z * PesParaMetros;
                        r.Add(new AmbienteCena(nome, contorno, GeometriaAmbiente.NomeIndicaExterno(nome), Math.Min(z0, z1), Math.Max(z0, z1)));
                    }
                    catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, "Ambiente não lido para o traçado"); }
                }
            }
            Ler(doc, Transform.Identity);
            foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                var ld = link.GetLinkDocument();
                if (ld != null) Ler(ld, link.GetTotalTransform());
            }
            return r;
        }

        /// <summary>
        /// Tubos retos de OUTROS sistemas já no modelo (em metros), entre as cotas dadas. O Core os usa para escalonar cotas e afastamentos
        /// (água quente × água fria × esgoto na mesma parede). Só leitura: não decide nada.
        /// </summary>
        public static List<SegmentoTracado> LerRedesExistentes(Document doc, ElementId sistemaAtualId, double zMinM, double zMaxM)
        {
            var r = new List<SegmentoTracado>();
            int n = 0;
            foreach (Pipe p in new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>())
            {
                var sid = p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() ?? ElementId.InvalidElementId;
                if (sid == sistemaAtualId) continue;
                if (p.Location is not LocationCurve lc || lc.Curve is not Line l) continue;
                var a = l.GetEndPoint(0); var b = l.GetEndPoint(1);
                double za = a.Z * PesParaMetros, zb = b.Z * PesParaMetros;
                if (Math.Max(za, zb) < zMinM || Math.Min(za, zb) > zMaxM) continue;
                double dnFt = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0;
                double dnMm = UnitUtils.ConvertFromInternalUnits(dnFt, UnitTypeId.Millimeters);
                if (dnMm <= 0) continue;
                string sistema = NomeDoSistema(doc.GetElement(sid) as PipingSystemType);
                r.Add(new SegmentoTracado($"{sistema} existente {++n}", sistema, dnMm, 0,
                    new[] { new Ponto3(a.X * PesParaMetros, a.Y * PesParaMetros, za), new Ponto3(b.X * PesParaMetros, b.Y * PesParaMetros, zb) }));
            }
            return r;
        }

        private static string NomeDoSistema(PipingSystemType? t) => t?.SystemClassification switch
        {
            MEPSystemClassification.DomesticColdWater => "Água Fria",
            MEPSystemClassification.DomesticHotWater => "Água Quente",
            MEPSystemClassification.Sanitary => "Esgoto Sanitário",
            MEPSystemClassification.Vent => "Ventilação",
            _ => t?.Name ?? "Outro"
        };

        private static ObstaculoCena Caixa(string categoria, RevitAutoRouter.WorldBox b) => new(categoria,
            b.MinX * PesParaMetros, b.MaxX * PesParaMetros, b.MinY * PesParaMetros, b.MaxY * PesParaMetros,
            b.MinZ * PesParaMetros, b.MaxZ * PesParaMetros);
    }
}
