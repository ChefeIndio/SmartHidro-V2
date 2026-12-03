using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Network
{
    /// <summary>Critérios de verificação da rede de água fria/quente (ABNT NBR 5626:2020).</summary>
    public sealed class CriteriosRedeAgua
    {
        /// <summary>Velocidade máxima nas tubulações (m/s). NBR 5626:2020: 3,0 m/s.</summary>
        public double VelocidadeMaximaMs { get; init; } = 3.0;

        /// <summary>Pressão dinâmica mínima nos pontos de utilização (m.c.a.). NBR 5626:2020: 10 kPa ≈ 1,0 m.c.a.</summary>
        public double PressaoDinamicaMinimaPontoMca { get; init; } = 1.0;

        /// <summary>Pressão estática máxima nos pontos de utilização (m.c.a.). NBR 5626:2020: 400 kPa ≈ 40 m.c.a.</summary>
        public double PressaoEstaticaMaximaMca { get; init; } = 40.0;

        /// <summary>
        /// Pressões mínimas específicas por nó (ex.: válvula de descarga, aquecedor de passagem),
        /// conforme dados do fabricante. Substituem o mínimo geral quando maiores.
        /// </summary>
        public IReadOnlyDictionary<Guid, double> PressaoMinimaPorNo { get; init; } = new Dictionary<Guid, double>();

        /// <summary>Método da perda distribuída. Padrão: Darcy-Weisbach com rugosidade por material; alternativa: Fair-Whipple-Hsiao.</summary>
        public MetodoPerdaCarga MetodoPerda { get; init; } = MetodoPerdaCarga.DarcyWeisbach;

        /// <summary>Material usado pelas constantes do método Fair-Whipple-Hsiao.</summary>
        public MaterialFwh MaterialFwh { get; init; } = MaterialFwh.Plastico;

        /// <summary>Limite de iterações do aumento de bitolas.</summary>
        public int IteracoesMaximas { get; init; } = 200;
    }

    public sealed record VerificacaoPressaoNo(
        Guid NodeId,
        string NodeName,
        double PressaoDinamicaMca,
        double PressaoMinimaExigidaMca,
        double PressaoEstaticaMca,
        bool AtendeDinamica,
        bool AtendeEstatica);

    public sealed record AlteracaoBitola(Guid SegmentId, string SegmentName, double DiametroAnteriorMm, double DiametroNovoMm, string Motivo);

    public sealed record ProjetoRedeResultado(
        NetworkCalculationResult Calculo,
        IReadOnlyList<VerificacaoPressaoNo> Verificacoes,
        IReadOnlyList<AlteracaoBitola> AumentosPorPressao,
        IReadOnlyList<string> Alertas,
        bool Conforme,
        int Iteracoes);

    /// <summary>
    /// Dimensionamento iterativo da rede ramificada (ABNT NBR 5626:2020).
    ///
    /// Auditoria C12: o fluxo anterior escolhia a menor bitola que respeitava apenas a velocidade
    /// máxima — podendo inclusive REDUZIR diâmetros do modelo — sem verificar a pressão dinâmica
    /// mínima nos pontos nem a pressão estática máxima. Aqui:
    ///   1) parte do dimensionamento por velocidade (trechos manuais são preservados);
    ///   2) enquanto houver ponto abaixo da pressão mínima, aumenta uma bitola no trecho de maior
    ///      perda unitária do caminho reservatório → ponto crítico;
    ///   3) verifica a pressão estática máxima e informa a necessidade de VRP;
    ///   4) se não houver mais o que aumentar, declara a rede não conforme (pressurização necessária).
    /// O catálogo deve conter UM material (não misturar PVC, PPR, CPVC...).
    /// </summary>
    public static class HydraulicNetworkDesigner
    {
        public static ProjetoRedeResultado Dimensionar(
            HydraulicNetwork rede,
            IReadOnlyList<PipeDiameterOption> catalogoDoMaterial,
            CriteriosRedeAgua? criterios = null,
            double viscosidadeCinematicaM2s = 0.000001004)
        {
            ArgumentNullException.ThrowIfNull(rede);
            if (catalogoDoMaterial == null || catalogoDoMaterial.Count == 0)
                throw new ArgumentException("Informe o catálogo de diâmetros de UM material para dimensionar a rede.");
            criterios ??= new CriteriosRedeAgua();

            var bitolas = catalogoDoMaterial.OrderBy(b => b.InternalDiameterMm).ToList();
            var alertas = new List<string>();
            var aumentos = new List<AlteracaoBitola>();

            // 1) Dimensionamento inicial por velocidade, fixando os diâmetros escolhidos
            var inicial = HydraulicNetworkSolver.Solve(rede, viscosidadeCinematicaM2s, bitolas, criterios.VelocidadeMaximaMs, criterios.MetodoPerda, criterios.MaterialFwh);
            var trabalho = Clonar(rede, inicial.Segments.ToDictionary(s => s.SegmentId, s => s.SelectedDiameterMm));
            var manuais = new HashSet<Guid>(rede.Segments.Where(s => s.InternalDiameterMm.HasValue).Select(s => s.Id));

            NetworkCalculationResult resultado = HydraulicNetworkSolver.Solve(trabalho, viscosidadeCinematicaM2s, bitolas, criterios.VelocidadeMaximaMs, criterios.MetodoPerda, criterios.MaterialFwh);
            int iter = 0;
            bool semSaida = false;

            // 2) Aumento iterativo pelo caminho crítico
            while (iter < criterios.IteracoesMaximas)
            {
                var critico = resultado.Nodes
                    .Where(n => n.NodeType == HydraulicNodeType.ConsumptionPoint)
                    .Select(n => (No: n, Deficit: PressaoMinima(n.NodeId, criterios) - n.AvailablePressureMca))
                    .Where(x => x.Deficit > 1e-6)
                    .OrderByDescending(x => x.Deficit)
                    .FirstOrDefault();

                if (critico.No is null) break;

                var caminho = CaminhoAteReservatorio(trabalho, critico.No.NodeId);
                var segResultados = resultado.Segments.ToDictionary(s => s.SegmentId);

                var candidato = caminho
                    .Where(s => !manuais.Contains(s.Id))
                    .Where(s => ProximaBitola(bitolas, segResultados[s.Id].SelectedDiameterMm) != null)
                    .OrderByDescending(s => segResultados[s.Id].TotalHeadLossMeters / Math.Max(0.01, s.LengthMeters))
                    .FirstOrDefault();

                if (candidato is null)
                {
                    semSaida = true;
                    alertas.Add($"Pressão insuficiente em '{critico.No.NodeName}' ({critico.No.AvailablePressureMca:F2} m.c.a. < " +
                                $"{PressaoMinima(critico.No.NodeId, criterios):F2} m.c.a.) mesmo com as maiores bitolas do catálogo no caminho crítico: " +
                                "prever pressurização (bomba/pressurizador) ou elevar o reservatório.");
                    break;
                }

                double atual = segResultados[candidato.Id].SelectedDiameterMm;
                double nova = ProximaBitola(bitolas, atual)!.InternalDiameterMm;
                aumentos.Add(new AlteracaoBitola(candidato.Id, candidato.Name, atual, nova,
                    $"Ponto '{critico.No.NodeName}' com {critico.No.AvailablePressureMca:F2} m.c.a. (mín. {PressaoMinima(critico.No.NodeId, criterios):F2})"));

                trabalho.UpdateSegment(ComDiametro(candidato, nova));
                resultado = HydraulicNetworkSolver.Solve(trabalho, viscosidadeCinematicaM2s, bitolas, criterios.VelocidadeMaximaMs, criterios.MetodoPerda, criterios.MaterialFwh);
                iter++;
            }

            if (iter >= criterios.IteracoesMaximas)
                alertas.Add($"Limite de {criterios.IteracoesMaximas} iterações atingido sem atender todas as pressões mínimas.");

            // 3) Verificações finais
            var reservatorios = trabalho.Nodes.Where(n => n.Type == HydraulicNodeType.Reservoir).ToList();
            double cargaEstatica = reservatorios.Count > 0 ? reservatorios.Max(r => r.NivelMaximoAguaElevationMeters ?? r.ElevationMeters) : 0.0;

            var verificacoes = new List<VerificacaoPressaoNo>();
            foreach (var n in resultado.Nodes.Where(n => n.NodeType == HydraulicNodeType.ConsumptionPoint))
            {
                double pMin = PressaoMinima(n.NodeId, criterios);
                double pEst = cargaEstatica - n.ElevationMeters;
                bool okDin = n.AvailablePressureMca + 1e-6 >= pMin;
                bool okEst = pEst <= criterios.PressaoEstaticaMaximaMca + 1e-6;
                verificacoes.Add(new VerificacaoPressaoNo(n.NodeId, n.NodeName, n.AvailablePressureMca, pMin, pEst, okDin, okEst));
                if (!okEst)
                    alertas.Add($"Pressão estática de {pEst:F1} m.c.a. em '{n.NodeName}' excede {criterios.PressaoEstaticaMaximaMca:F0} m.c.a.: prever válvula redutora de pressão (VRP) ou zoneamento.");
            }

            foreach (var s in resultado.Segments.Where(s => s.VelocityMetersPerSecond > criterios.VelocidadeMaximaMs + 1e-6))
                alertas.Add($"Trecho '{s.SegmentName}' com {s.VelocityMetersPerSecond:F2} m/s acima de {criterios.VelocidadeMaximaMs:F1} m/s (diâmetro definido manualmente).");

            bool conforme = !semSaida && verificacoes.All(v => v.AtendeDinamica && v.AtendeEstatica) &&
                            resultado.Segments.All(s => s.VelocityMetersPerSecond <= criterios.VelocidadeMaximaMs + 1e-6);

            return new ProjetoRedeResultado(resultado, verificacoes, aumentos, alertas, conforme, iter);
        }

        private static double PressaoMinima(Guid noId, CriteriosRedeAgua c)
            => c.PressaoMinimaPorNo.TryGetValue(noId, out double p) ? Math.Max(p, c.PressaoDinamicaMinimaPontoMca) : c.PressaoDinamicaMinimaPontoMca;

        private static PipeDiameterOption? ProximaBitola(List<PipeDiameterOption> bitolas, double atualMm)
            => bitolas.FirstOrDefault(b => b.InternalDiameterMm > atualMm + 0.05);

        /// <summary>Trechos do reservatório até o nó, assumindo rede ramificada (um trecho de entrada por nó).</summary>
        public static List<HydraulicPipeSegment> CaminhoAteReservatorio(HydraulicNetwork rede, Guid noId)
        {
            var entradaPorNo = rede.Segments.GroupBy(s => s.EndNodeId).ToDictionary(g => g.Key, g => g.First());
            var caminho = new List<HydraulicPipeSegment>();
            var visitados = new HashSet<Guid>();
            Guid atual = noId;
            while (entradaPorNo.TryGetValue(atual, out var seg) && visitados.Add(atual))
            {
                caminho.Add(seg);
                atual = seg.StartNodeId;
            }
            return caminho;
        }

        private static HydraulicNetwork Clonar(HydraulicNetwork origem, IReadOnlyDictionary<Guid, double> diametros)
        {
            var copia = new HydraulicNetwork(origem.Name);
            foreach (var n in origem.Nodes) copia.AddNode(n);
            foreach (var s in origem.Segments)
            {
                double? d = s.InternalDiameterMm ?? (diametros.TryGetValue(s.Id, out double v) && v > 0 ? v : null);
                copia.AddSegment(d.HasValue ? ComDiametro(s, d.Value) : s);
            }
            return copia;
        }

        private static HydraulicPipeSegment ComDiametro(HydraulicPipeSegment s, double diametroMm) => new()
        {
            Id = s.Id,
            Name = s.Name,
            StartNodeId = s.StartNodeId,
            EndNodeId = s.EndNodeId,
            LengthMeters = s.LengthMeters,
            InternalDiameterMm = diametroMm,
            AbsoluteRoughnessMm = s.AbsoluteRoughnessMm,
            TotalLossCoefficientK = s.TotalLossCoefficientK,
            FlowLitersPerSecond = s.FlowLitersPerSecond
        };
    }
}
