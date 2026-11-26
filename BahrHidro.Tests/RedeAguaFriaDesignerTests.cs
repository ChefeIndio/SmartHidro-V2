using BahrHidro.Core;
using BahrHidro.Core.Hydraulic.Network;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Auditoria C12 — o dimensionamento passa a verificar a pressão dinâmica mínima nos pontos e a
/// pressão estática máxima (NBR 5626:2020), aumentando bitolas no caminho crítico quando necessário.
/// </summary>
public class RedeAguaFriaDesignerTests
{
    // Diâmetros internos de PVC soldável (NBR 5648) — um único material
    private static readonly List<PipeDiameterOption> Pvc = new()
    {
        new("DE 20", 17.0), new("DE 25", 21.6), new("DE 32", 27.8), new("DE 40", 35.2),
        new("DE 50", 44.0), new("DE 60", 53.4), new("DE 75", 66.6), new("DE 85", 75.6), new("DE 110", 97.8)
    };

    /// <summary>Reservatório → tronco longo → nó → ponto de consumo.</summary>
    private static (HydraulicNetwork Rede, Guid Ponto) RedeSimples(double cotaReservatorio, double comprimentoTronco, double peso)
    {
        var rede = new HydraulicNetwork("Teste");
        var res = new HydraulicNode { Name = "Reservatório", Type = HydraulicNodeType.Reservoir, ElevationMeters = cotaReservatorio };
        var no = new HydraulicNode { Name = "Nó", Type = HydraulicNodeType.Junction, ElevationMeters = 0.0 };
        var ponto = new HydraulicNode { Name = "Chuveiro", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0.0, RelativeWeight = peso };
        rede.AddNode(res); rede.AddNode(no); rede.AddNode(ponto);
        rede.AddSegment(new HydraulicPipeSegment { Name = "Tronco", StartNodeId = res.Id, EndNodeId = no.Id, LengthMeters = comprimentoTronco, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 2.0 });
        rede.AddSegment(new HydraulicPipeSegment { Name = "Ramal", StartNodeId = no.Id, EndNodeId = ponto.Id, LengthMeters = 3.0, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.5 });
        return (rede, ponto.Id);
    }

    [Fact]
    public void SoVelocidade_DeixaPontoSemPressao_DesignerCorrigeAumentandoBitola()
    {
        // Reservatório 2,5 m acima, tronco de 40 m, válvula de descarga (P = 32 → Q ≈ 1,7 L/s)
        var (rede, ponto) = RedeSimples(2.5, 40.0, 32.0);

        // Comportamento antigo: só velocidade ≤ 3 m/s
        var antigo = HydraulicNetworkSolver.Solve(rede, 0.000001004, Pvc, 3.0);
        double pAntigo = antigo.Nodes.Single(n => n.NodeId == ponto).AvailablePressureMca;
        Assert.True(pAntigo < 1.0, $"Pré-condição do teste: a seleção só por velocidade deveria falhar (P = {pAntigo:F2}).");

        var projeto = HydraulicNetworkDesigner.Dimensionar(rede, Pvc);
        var verificacao = projeto.Verificacoes.Single(v => v.NodeId == ponto);

        Assert.True(projeto.Conforme, string.Join(" | ", projeto.Alertas));
        Assert.True(verificacao.PressaoDinamicaMca >= 1.0);
        Assert.NotEmpty(projeto.AumentosPorPressao);
        Assert.All(projeto.Calculo.Segments, s => Assert.True(s.VelocityMetersPerSecond <= 3.0 + 1e-9));
    }

    [Fact]
    public void PressaoMinimaDoFabricante_PorNo_ESatisfeita()
    {
        var (rede, ponto) = RedeSimples(6.0, 15.0, 0.4);
        var criterios = new CriteriosRedeAgua { PressaoMinimaPorNo = new Dictionary<Guid, double> { [ponto] = 4.0 } };

        var projeto = HydraulicNetworkDesigner.Dimensionar(rede, Pvc, criterios);
        var v = projeto.Verificacoes.Single(x => x.NodeId == ponto);

        Assert.Equal(4.0, v.PressaoMinimaExigidaMca);
        Assert.True(v.AtendeDinamica, $"P = {v.PressaoDinamicaMca:F2}");
    }

    [Fact]
    public void DesnivelInsuficiente_DeclaraNaoConformeEPedePressurizacao()
    {
        var (rede, _) = RedeSimples(0.6, 5.0, 0.4); // carga estática de 0,6 m < 1,0 m exigido
        var projeto = HydraulicNetworkDesigner.Dimensionar(rede, Pvc);

        Assert.False(projeto.Conforme);
        Assert.Contains(projeto.Alertas, a => a.Contains("pressurização"));
    }

    [Fact]
    public void PressaoEstaticaAcimaDe40_ExigeVrp()
    {
        var (rede, ponto) = RedeSimples(45.0, 10.0, 0.4);
        var projeto = HydraulicNetworkDesigner.Dimensionar(rede, Pvc);

        Assert.False(projeto.Verificacoes.Single(v => v.NodeId == ponto).AtendeEstatica);
        Assert.False(projeto.Conforme);
        Assert.Contains(projeto.Alertas, a => a.Contains("VRP"));
    }

    [Fact]
    public void TrechoManual_NuncaEAlterado()
    {
        var (rede, ponto) = RedeSimples(2.5, 40.0, 32.0);
        var tronco = rede.Segments.Single(s => s.Name == "Tronco");
        rede.UpdateSegment(new HydraulicPipeSegment
        {
            Id = tronco.Id, Name = tronco.Name, StartNodeId = tronco.StartNodeId, EndNodeId = tronco.EndNodeId,
            LengthMeters = tronco.LengthMeters, AbsoluteRoughnessMm = tronco.AbsoluteRoughnessMm,
            TotalLossCoefficientK = tronco.TotalLossCoefficientK, InternalDiameterMm = 35.2
        });

        var projeto = HydraulicNetworkDesigner.Dimensionar(rede, Pvc);
        Assert.Equal(35.2, projeto.Calculo.Segments.Single(s => s.SegmentId == tronco.Id).SelectedDiameterMm);
        Assert.DoesNotContain(projeto.AumentosPorPressao, a => a.SegmentId == tronco.Id);
    }
}
