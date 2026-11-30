using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Network
{
    public sealed record DimensionamentoGlobalResultado(
        ProjetoRedeResultado Projeto,
        IReadOnlyDictionary<Guid, double> DiametrosFinaisMm,
        IReadOnlyCollection<Guid> TrechosManuais);

    /// <summary>
    /// Ponto único de entrada do dimensionamento: processa a árvore inteira de uma vez (vazões de jusante para montante,
    /// velocidade máxima e pressão mínima em todos os pontos críticos) e aceita diâmetros editados à mão por trecho,
    /// que são preservados e propagados no recálculo de toda a rede. Não existe cálculo trecho a trecho isolado.
    /// </summary>
    public static class DimensionamentoGlobal
    {
        public static DimensionamentoGlobalResultado Executar(
            HydraulicNetwork rede,
            IReadOnlyList<PipeDiameterOption> catalogoDoMaterial,
            IReadOnlyDictionary<Guid, double>? diametrosManuaisMm = null,
            CriteriosRedeAgua? criterios = null,
            double viscosidadeCinematicaM2s = 0.000001004)
        {
            ArgumentNullException.ThrowIfNull(rede);
            var manuais = new HashSet<Guid>(rede.Segments.Where(s => s.InternalDiameterMm.HasValue).Select(s => s.Id));

            var trabalho = rede;
            if (diametrosManuaisMm is { Count: > 0 })
            {
                trabalho = new HydraulicNetwork(rede.Name);
                foreach (var n in rede.Nodes) trabalho.AddNode(n);
                foreach (var s in rede.Segments)
                {
                    bool sobrescreve = diametrosManuaisMm.TryGetValue(s.Id, out double d) && d > 0;
                    if (sobrescreve) manuais.Add(s.Id);
                    trabalho.AddSegment(sobrescreve ? new HydraulicPipeSegment
                    {
                        Id = s.Id, Name = s.Name, StartNodeId = s.StartNodeId, EndNodeId = s.EndNodeId, LengthMeters = s.LengthMeters,
                        InternalDiameterMm = d, AbsoluteRoughnessMm = s.AbsoluteRoughnessMm,
                        TotalLossCoefficientK = s.TotalLossCoefficientK, FlowLitersPerSecond = s.FlowLitersPerSecond
                    } : s);
                }
            }

            var projeto = HydraulicNetworkDesigner.Dimensionar(trabalho, catalogoDoMaterial, criterios, viscosidadeCinematicaM2s);
            var finais = projeto.Calculo.Segments.ToDictionary(s => s.SegmentId, s => s.SelectedDiameterMm);
            return new DimensionamentoGlobalResultado(projeto, finais, manuais);
        }

        /// <summary>Soma dos pesos relativos (NBR 5626) de todos os pontos de consumo a jusante de cada trecho.</summary>
        public static IReadOnlyDictionary<Guid, double> PesosAcumulados(HydraulicNetwork rede)
        {
            ArgumentNullException.ThrowIfNull(rede);
            var saindo = rede.Segments.GroupBy(s => s.StartNodeId).ToDictionary(g => g.Key, g => g.ToList());
            var peso = rede.Nodes.ToDictionary(n => n.Id, n => n.Type == HydraulicNodeType.ConsumptionPoint ? n.RelativeWeight : 0.0);
            var resultado = new Dictionary<Guid, double>();

            double Visitar(Guid noId, HashSet<Guid> caminho)
            {
                double soma = peso.TryGetValue(noId, out var p) ? p : 0.0;
                if (!saindo.TryGetValue(noId, out var filhos) || !caminho.Add(noId)) return soma;
                foreach (var s in filhos)
                {
                    double w = Visitar(s.EndNodeId, caminho);
                    resultado[s.Id] = w;
                    soma += w;
                }
                caminho.Remove(noId);
                return soma;
            }

            foreach (var origem in rede.Nodes.Where(n => n.Type == HydraulicNodeType.Reservoir))
                Visitar(origem.Id, new HashSet<Guid>());
            foreach (var s in rede.Segments)
                if (!resultado.ContainsKey(s.Id)) resultado[s.Id] = Visitar(s.EndNodeId, new HashSet<Guid>());
            return resultado;
        }
    }
}
