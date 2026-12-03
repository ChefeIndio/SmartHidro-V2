using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Network
{
    public sealed record PumpSizingResult(
        bool RequiresPump,
        double RequiredAmtMca,
        double TotalFlowLitersPerSecond,
        double EstimatedPowerCv,
        string CriticalNodeName,
        double CriticalNodeCurrentPressure
    );

    public static class PumpCalculator
    {
        public static PumpSizingResult Calculate(
            NetworkCalculationResult networkResult, 
            double requiredMinimumPressureMca = 1.0, 
            double pumpEfficiency = 0.60, // 60% de rendimento padrão
            IReadOnlyDictionary<Guid, double>? minimoPorNo = null) // mínimo por ponto (ex.: válvula de descarga); omitido = requiredMinimumPressureMca
        {
            if (networkResult == null || !networkResult.Nodes.Any())
                throw new ArgumentNullException(nameof(networkResult));

            // M4: só pontos de consumo contam. Nó de junção não tem aparelho e não exige 1 mca (antes entrava e podia virar "crítico").
            var consumptionNodes = networkResult.Nodes.Where(n => n.NodeType == HydraulicNodeType.ConsumptionPoint).ToList();
            
            if (!consumptionNodes.Any())
                return new PumpSizingResult(false, 0, 0, 0, "Nenhum", 0);

            // Encontra o nó na pior situação (menor pressão disponível)
            // M4: o nó crítico é o de maior déficit em relação ao seu próprio mínimo, não o de menor pressão absoluta.
            double MinimoDe(NodeCalculationResult n) => minimoPorNo != null && minimoPorNo.TryGetValue(n.NodeId, out double m) ? Math.Max(m, requiredMinimumPressureMca) : requiredMinimumPressureMca;
            var criticalNode = consumptionNodes.OrderBy(n => n.AvailablePressureMca - MinimoDe(n)).First();
            double minimoCritico = MinimoDe(criticalNode);

            bool requiresPump = criticalNode.AvailablePressureMca < minimoCritico;
            double amt = 0;
            double powerCv = 0;
            
            // A vazão total do sistema para dimensionar a bomba é a maior vazão orquestrada pela rede principal
            double totalFlow = networkResult.Segments.Any() ? networkResult.Segments.Max(s => s.FlowLitersPerSecond) : 0;

            if (requiresPump)
            {
                // AMT = Pressão que falta para atingir o mínimo normativo no pior nó
                amt = minimoCritico - criticalNode.AvailablePressureMca;
                
                // Fórmula da Potência em CV: P(cv) = (Q(L/s) * AMT(m.c.a)) / (75 * rendimento)
                powerCv = (totalFlow * amt) / (75.0 * pumpEfficiency);
            }

            return new PumpSizingResult(
                requiresPump,
                amt,
                totalFlow,
                powerCv,
                criticalNode.NodeName,
                criticalNode.AvailablePressureMca
            );
        }
    }
}
