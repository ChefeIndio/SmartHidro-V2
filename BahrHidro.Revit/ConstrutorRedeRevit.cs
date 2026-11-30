using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Routing;

namespace BahrHidro.Revit
{
    internal sealed record ResultadoConstrucao(
        List<Pipe> Tubos,
        Dictionary<int, List<Pipe>> PorSegmento,
        int Tes,
        int Conexoes,
        double ComprimentoFeet);

    /// <summary>
    /// Camada 3 (Construtor fino): recebe o PlanoDeTracado calculado no Core e só cria tubos e conexões.
    /// Nenhuma decisão de geometria aqui. Deve ser chamado DENTRO de uma transação aberta pelo chamador.
    /// Tês: criados nos pontos que o Core marcou (três pontas coincidentes, duas delas colineares); joelhos, reduções e
    /// o restante, pelo PipeFittingAutoConnector.
    /// </summary>
    internal static class ConstrutorRedeRevit
    {
        private const double MinSegmentoFt = 0.065;   // ~2 cm
        private const double ToleranciaFt = 0.03;     // ~9 mm

        public static ResultadoConstrucao Construir(
            Document doc,
            PlanoDeTracado plano,
            ElementId systemTypeId,
            ElementId pipeTypeId,
            ElementId levelId,
            Func<SegmentoTracado, int, Pipe, string> identidade)
        {
            PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);

            var todos = new List<Pipe>();
            var porSegmento = new Dictionary<int, List<Pipe>>();
            double comprimento = 0;

            for (int s = 0; s < plano.Segmentos.Count; s++)
            {
                var seg = plano.Segmentos[s];
                double diametroFt = UnitUtils.ConvertToInternalUnits(seg.DiametroMm, UnitTypeId.Millimeters);
                var lista = new List<Pipe>();
                for (int i = 1; i < seg.Pontos.Count; i++)
                {
                    XYZ a = ParaXyz(seg.Pontos[i - 1]), b = ParaXyz(seg.Pontos[i]);
                    if (a.DistanceTo(b) < MinSegmentoFt) continue;

                    Pipe tubo = Pipe.Create(doc, systemTypeId, pipeTypeId, levelId, a, b);
                    Parameter? dia = tubo.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (dia != null && !dia.IsReadOnly && diametroFt > 0) dia.Set(diametroFt);
                    SmartHidroStorage.GravarIdentidade(tubo, identidade(seg, lista.Count, tubo));

                    Parameter? len = tubo.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                    if (len != null && len.HasValue) comprimento += len.AsDouble();
                    lista.Add(tubo);
                    todos.Add(tubo);
                }
                porSegmento[s] = lista;
            }

            doc.Regenerate();

            int tes = 0;
            foreach (var pontoTe in plano.PontosDeTe)
                if (CriarTe(doc, todos, ParaXyz(pontoTe))) tes++;

            int conexoes = todos.Count > 0 ? PipeFittingAutoConnector.ConnectPipesWithElbows(doc, todos) : 0;
            return new ResultadoConstrucao(todos, porSegmento, tes, conexoes + tes, comprimento);
        }

        private static XYZ ParaXyz(Ponto3 p) => new(
            UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters),
            UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters),
            UnitUtils.ConvertToInternalUnits(p.Z, UnitTypeId.Meters));

        private static bool CriarTe(Document doc, List<Pipe> tubos, XYZ ponto)
        {
            var pontas = new List<Connector>();
            foreach (var t in tubos)
            {
                if (!t.IsValidObject || t.ConnectorManager == null) continue;
                foreach (Connector c in t.ConnectorManager.Connectors)
                    if (!c.IsConnected && c.ConnectorType == ConnectorType.End && c.Origin.DistanceTo(ponto) <= ToleranciaFt)
                        pontas.Add(c);
            }

            if (pontas.Count != 3)
            {
                RelatorioOperacao.RegistrarAviso($"Tê previsto em ({ponto.X:F2}; {ponto.Y:F2}; {ponto.Z:F2}) pés: encontradas {pontas.Count} ponta(s) de tubo em vez de 3. O trecho foi ligado com joelhos/luvas.");
                return false;
            }

            // corrida = o par de pontas em sentidos opostos (colineares); a terceira é a derivação
            for (int i = 0; i < 3; i++)
                for (int j = i + 1; j < 3; j++)
                {
                    double produto = pontas[i].CoordinateSystem.BasisZ.DotProduct(pontas[j].CoordinateSystem.BasisZ);
                    if (produto > -0.98) continue;
                    var derivacao = pontas[3 - i - j];
                    try
                    {
                        doc.Create.NewTeeFitting(pontas[i], pontas[j], derivacao);
                        return true;
                    }
                    catch (System.Exception ex)
                    {
                        RelatorioOperacao.Registrar(ex, "Tê não criado: o trecho será ligado sem a peça", null);
                        return false;
                    }
                }

            RelatorioOperacao.RegistrarAviso($"Tê previsto em ({ponto.X:F2}; {ponto.Y:F2}) pés sem duas pontas colineares: ligação feita com joelhos.");
            return false;
        }
    }
}
