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
        private const double PernaMinimaDePontaFt = 0.164;   // ~5 cm
        private const double ToleranciaFt = 0.03;     // ~9 mm

        public static ResultadoConstrucao Construir(
            Document doc,
            PlanoDeTracado plano,
            ElementId systemTypeId,
            ElementId pipeTypeId,
            ElementId levelId,
            Func<SegmentoTracado, int, Pipe, string> identidade,
            Func<double, ElementId>? nivelPorCotaFt = null,
            Func<SegmentoTracado, ElementId?>? sistemaDoSegmento = null)
        {
            PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);

            // Pipe.Create liga exatamente os dois pontos dados: erro de 2–3 mm numa perna "reta" gera tubo torto. Normaliza antes.
            var norm = OrtogonalizadorPlano.Normalizar(plano);
            plano = norm.Plano;
            if (norm.PontosAjustados > 0)
                RelatorioOperacao.RegistrarAviso($"[Ortogonalidade] {norm.PontosAjustados} coordenada(s) alinhada(s) aos eixos (diferenças de até 5 mm).");
            foreach (var t in norm.Tortas.Where(t => t.Tipo != TipoPernaTorta.Degenerada).Take(10))
                RelatorioOperacao.RegistrarAviso($"[Ortogonalidade] '{t.Rotulo}' perna {t.Indice + 1}: {t.Tipo} (dx={t.DxM:F3}; dy={t.DyM:F3}; dz={t.DzM:F3} m). O tubo sairá inclinado.");

            var todos = new List<Pipe>();
            var porSegmento = new Dictionary<int, List<Pipe>>();
            double comprimento = 0;

            for (int s = 0; s < plano.Segmentos.Count; s++)
            {
                var seg = plano.Segmentos[s];
                double diametroFt = UnitUtils.ConvertToInternalUnits(seg.DiametroMm, UnitTypeId.Millimeters);
                var lista = new List<Pipe>();
                // O Core já entrega pernas ≥ 0,15 m entre conexões (invariante do traçado). Aqui NADA é deslocado: mover pontos de um trecho
                // desconectaria os tês e as caixas dos trechos vizinhos. Só se valida e se informa.
                var pontos = seg.Pontos;
                int curtas = ComprimentoMinimoTrecho.ViolacoesComPontaDeAparelho(pontos, seg.AparelhoId != null).Count;
                if (curtas > 0)
                    RelatorioOperacao.RegistrarAviso($"[Comprimento] '{seg.Rotulo}': {curtas} perna(s) < 0,15 m ficaram abaixo do mínimo no traçado (espaço insuficiente); o Revit pode recusar peças maiores nesses pontos.");
                for (int i = 1; i < pontos.Count; i++)
                {
                    XYZ a = ParaXyz(pontos[i - 1]), b = ParaXyz(pontos[i]);
                    double pernaFt = a.DistanceTo(b);
                    if (pernaFt < MinSegmentoFt) continue;
                    // perna de ponta (junto ao aparelho ou ao fim do ramal) menor que 5 cm: um tubo desse tamanho não comporta joelho.
                    // A ponta fica a poucos cm do conector (a ligação ao aparelho aceita até 5 cm) e o fato vai para o relatório.
                    if (pernaFt < PernaMinimaDePontaFt && (i == 1 || i == pontos.Count - 1) && pontos.Count > 2)
                    {
                        RelatorioOperacao.RegistrarAviso($"'{seg.Rotulo}': perna de ponta de {UnitUtils.ConvertFromInternalUnits(pernaFt, UnitTypeId.Centimeters):F1} cm não foi criada (menor que 5 cm); confira a ligação do ponto.");
                        continue;
                    }

                    // multi-pavimento: cada tubo nasce no nível da sua cota mais baixa (reaproveita Floor3DAndRiserContinuityService)
                    ElementId nivelTubo = nivelPorCotaFt != null ? nivelPorCotaFt(Math.Min(a.Z, b.Z)) : levelId;
                    ElementId sistemaTubo = sistemaDoSegmento?.Invoke(seg) ?? systemTypeId;
                    Pipe tubo = Pipe.Create(doc, sistemaTubo, pipeTypeId, nivelTubo, a, b);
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

            NomeacaoTubosRevit.AtribuirSequencialAosNovos(doc, todos);

            int tes = 0;
            foreach (var pontoTe in BahrHidro.Core.Routing.AuditorPlanoTracado.TesComTresPontas(plano))
                if (CriarTe(doc, todos, ParaXyz(pontoTe))) tes++;

            int conexoes = todos.Count > 0 ? PipeFittingAutoConnector.ConnectPipesWithElbows(doc, todos) : 0;
            return new ResultadoConstrucao(todos, porSegmento, tes, conexoes + tes, comprimento);
        }

        /// <summary>Tenta o tê numa subtransação; se falhar, nada muda (os tubos ficam como estavam).</summary>
        internal static bool TentarTe(Document doc, Connector run1, Connector run2, Connector derivacao, bool igualarDiametros)
        {
            var sub = new SubTransaction(doc);
            sub.Start();
            try
            {
                if (igualarDiametros)
                {
                    var tubos = new[] { run1.Owner, run2.Owner, derivacao.Owner }.OfType<Pipe>().ToList();
                    double maior = tubos.Max(t => t.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0);
                    if (maior <= 0) { sub.RollBack(); return false; }
                    foreach (var t in tubos)
                    {
                        var dp = t.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                        if (dp != null && !dp.IsReadOnly && Math.Abs(dp.AsDouble() - maior) > 1e-6) dp.Set(maior);
                    }
                    doc.Regenerate();
                }
                doc.Create.NewTeeFitting(run1, run2, derivacao);
                sub.Commit();
                return true;
            }
            catch (System.Exception ex)
            {
                if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
                if (igualarDiametros) RelatorioOperacao.Registrar(ex, "Tê não criado (tentativa com diâmetros iguais desfeita)", null);
                return false;
            }
        }

        private static XYZ ParaXyz(Ponto3 p) => new(
            UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters),
            UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters),
            UnitUtils.ConvertToInternalUnits(p.Z, UnitTypeId.Meters));

        internal static bool CriarTe(Document doc, List<Pipe> tubos, XYZ ponto)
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
                    if (TentarTe(doc, pontas[i], pontas[j], derivacao, igualarDiametros: false)) return true;
                    // catálogos comerciais raramente têm tê de redução nas Preferências de Roteamento: o tê sai no maior diâmetro
                    // e a redução fica para o dimensionamento (que troca a bitola com a peça certa)
                    if (TentarTe(doc, pontas[i], pontas[j], derivacao, igualarDiametros: true))
                    {
                        RelatorioOperacao.RegistrarAviso($"Tê em ({ponto.X:F2}; {ponto.Y:F2}; {ponto.Z:F2}) pés criado com os três tubos no maior diâmetro (sem tê de redução no tipo de tubo). O dimensionamento ajusta as bitolas.");
                        return true;
                    }
                    RelatorioOperacao.RegistrarAviso($"Tê não criado em ({ponto.X:F2}; {ponto.Y:F2}; {ponto.Z:F2}) pés: verifique se o tipo de tubo tem tê nas Preferências de Roteamento para esse diâmetro.");
                    return false;
                }

            RelatorioOperacao.RegistrarAviso($"Tê previsto em ({ponto.X:F2}; {ponto.Y:F2}) pés sem duas pontas colineares: ligação feita com joelhos.");
            return false;
        }
    }
}
