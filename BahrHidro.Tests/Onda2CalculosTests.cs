using BahrHidro.Core;
using BahrHidro.Core.Hydraulic;
using BahrHidro.Core.Hydraulic.Network;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Onda 2: rugosidade por material, Fair-Whipple-Hsiao, pressão mínima por aparelho e diagnóstico normativo.</summary>
public class Onda2CalculosTests
{
    private static readonly List<PipeDiameterOption> Pvc = new()
    {
        new("DE 20", 17.0), new("DE 25", 21.6), new("DE 32", 27.8), new("DE 40", 35.2), new("DE 50", 44.0), new("DE 60", 53.4), new("DE 75", 66.6)
    };

    [Theory]
    [InlineData("Tubo PVC soldável Amanco", 0.0015)]
    [InlineData("PPR Tigre Termofusão", 0.007)]
    [InlineData("Aço galvanizado", 0.15)]
    [InlineData("Cobre classe E", 0.0015)]
    [InlineData("CPVC", 0.0015)]
    [InlineData("PEX multicamada", 0.007)]
    [InlineData(null, 0.0015)]
    public void Rugosidade_Por_Material(string? nome, double esperadoMm)
        => Assert.Equal(esperadoMm, RugosidadeMaterial.Mm(nome), 6);

    [Fact]
    public void FairWhippleHsiao_Pvc_Valor_Numerico_Conhecido()
    {
        // Q = 1 L/s, D = 25 mm: J = 8,69e6 · 1^1,75 · 25^-4,75 kPa/m
        double esperadoKpa = 8.69e6 * Math.Pow(25.0, -4.75);
        Assert.Equal(esperadoKpa, FairWhippleHsiao.PerdaUnitariaKpaPorM(1.0, 25.0), 9);
        Assert.Equal(1.98, esperadoKpa, 1);                                          // ≈ 1,98 kPa/m
        Assert.Equal(esperadoKpa / 9.80665, FairWhippleHsiao.PerdaUnitariaMcaPorM(1.0, 25.0), 9);
    }

    [Fact]
    public void FairWhippleHsiao_E_DarcyWeisbach_Concordam_Em_Pvc_Na_Faixa_De_Projeto()
    {
        // PVC DN 25 interno 21,6 mm, 0,4 L/s: os dois métodos devem ficar dentro de 25% um do outro
        var dw = HydraulicSegmentCalculator.Calculate(0.4, 10.0, 21.6, 0.0015, 1.004e-6, 0);
        var fwh = HydraulicSegmentCalculator.Calculate(0.4, 10.0, 21.6, 0.0015, 1.004e-6, 0, MetodoPerdaCarga.FairWhippleHsiao, MaterialFwh.Plastico);
        Assert.InRange(fwh.HeadLossMeters / dw.HeadLossMeters, 0.75, 1.25);
        Assert.Equal(dw.VelocityMetersPerSecond, fwh.VelocityMetersPerSecond, 9);
    }

    [Fact]
    public void Aco_Galvanizado_Perde_Mais_Que_Plastico_No_Mesmo_Trecho()
        => Assert.True(FairWhippleHsiao.PerdaUnitariaMcaPorM(0.8, 27.0, MaterialFwh.AcoGalvanizado) > FairWhippleHsiao.PerdaUnitariaMcaPorM(0.8, 27.0, MaterialFwh.Plastico));

    [Fact]
    public void Metodo_Padrao_Continua_Darcy_Weisbach()
    {
        var a = HydraulicSegmentCalculator.Calculate(0.5, 12.0, 27.8, 0.0015, 1.004e-6, 2.0);
        var b = HydraulicSegmentCalculator.Calculate(0.5, 12.0, 27.8, 0.0015, 1.004e-6, 2.0, MetodoPerdaCarga.DarcyWeisbach, MaterialFwh.Plastico);
        Assert.Equal(a.TotalHeadLossMeters, b.TotalHeadLossMeters, 12);
    }

    [Theory]
    [InlineData("Bacia com válvula de descarga", 1.5)]
    [InlineData("Mictório com válvula", 1.5)]
    [InlineData("Chuveiro", 2.0)]
    [InlineData("Chuveiro elétrico", 2.0)]
    [InlineData("Lavatório", 1.0)]
    [InlineData("Vaso Sanitário com caixa acoplada", 1.0)]
    [InlineData("PC-1234", 1.0)]
    public void Pressao_Minima_Por_Aparelho(string nome, double esperadoMca)
        => Assert.Equal(esperadoMca, PressaoMinimaAparelho.Mca(nome), 6);

    private static (HydraulicNetwork Rede, Guid Chuveiro) RedeChuveiro(double cotaReservatorio)
    {
        var rede = new HydraulicNetwork("T");
        var res = new HydraulicNode { Name = "Reservatório", Type = HydraulicNodeType.Reservoir, ElevationMeters = cotaReservatorio };
        var ch = new HydraulicNode { Name = "Chuveiro", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0.0, RelativeWeight = 0.4 };
        rede.AddNode(res); rede.AddNode(ch);
        rede.AddSegment(new HydraulicPipeSegment { Name = "Tubo 01", StartNodeId = res.Id, EndNodeId = ch.Id, LengthMeters = 2.0, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.0 });
        return (rede, ch.Id);
    }

    [Fact]
    public void Chuveiro_Com_1_5_mca_Passa_No_Minimo_Geral_Mas_Reprova_No_Minimo_Do_Chuveiro()
    {
        var (rede, id) = RedeChuveiro(1.5);
        var geral = HydraulicNetworkDesigner.Dimensionar(rede, Pvc, new CriteriosRedeAgua());
        Assert.True(geral.Verificacoes.Single().AtendeDinamica, "pré-condição: com o mínimo geral de 1,0 m.c.a. o ponto passa");

        var porAparelho = new CriteriosRedeAgua { PressaoMinimaPorNo = PressaoMinimaAparelho.PorNos(rede.Nodes) };
        var proj = HydraulicNetworkDesigner.Dimensionar(rede, Pvc, porAparelho);
        var v = proj.Verificacoes.Single();
        Assert.Equal(2.0, v.PressaoMinimaExigidaMca, 6);
        Assert.False(v.AtendeDinamica);
        Assert.False(proj.Conforme);
    }

    [Fact]
    public void Diagnostico_Aponta_Pressao_Insuficiente_Com_Sugestao_E_Ordena_Por_Gravidade()
    {
        var (rede, id) = RedeChuveiro(1.5);
        var crit = new CriteriosRedeAgua { PressaoMinimaPorNo = PressaoMinimaAparelho.PorNos(rede.Nodes) };
        var proj = HydraulicNetworkDesigner.Dimensionar(rede, Pvc, crit);
        var d = DiagnosticoRede.Gerar(proj, crit);
        var pres = Assert.Single(d, o => o.Codigo == "PRES-MIN");
        Assert.Equal(SeveridadeDiagnostico.Critico, pres.Severidade);
        Assert.Equal("Chuveiro", pres.NomeAlvo);
        Assert.Equal(id, pres.IdAlvo);
        Assert.False(string.IsNullOrWhiteSpace(pres.Sugestao));
        Assert.Equal(d.OrderBy(o => o.Severidade).Select(o => o.Codigo).ToList(), d.Select(o => o.Codigo).ToList().OrderBy(c => d.First(o => o.Codigo == c).Severidade).ToList());
    }

    [Fact]
    public void Diagnostico_Aponta_Pressao_Estatica_Excessiva_E_Velocidade()
    {
        var rede = new HydraulicNetwork("T");
        var res = new HydraulicNode { Name = "Reservatório", Type = HydraulicNodeType.Reservoir, ElevationMeters = 55.0 };
        var p = new HydraulicNode { Name = "Lavatório", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0.0, RelativeWeight = 40.0 };
        rede.AddNode(res); rede.AddNode(p);
        // diâmetro manual pequeno para uma vazão alta: velocidade acima de 3 m/s
        rede.AddSegment(new HydraulicPipeSegment { Name = "Tubo 01", StartNodeId = res.Id, EndNodeId = p.Id, LengthMeters = 5, InternalDiameterMm = 17.0, AbsoluteRoughnessMm = 0.0015 });
        var proj = HydraulicNetworkDesigner.Dimensionar(rede, Pvc);
        var d = DiagnosticoRede.Gerar(proj);
        Assert.Contains(d, o => o.Codigo == "PRES-EST" && o.Sugestao.Contains("VRP"));
        Assert.Contains(d, o => o.Codigo == "VEL-MAX" && o.NomeAlvo == "Tubo 01");
    }

    [Fact]
    public void Solver_Aceita_Metodo_FWH_E_Muda_A_Perda_Sem_Mudar_A_Vazao()
    {
        var (rede, id) = RedeChuveiro(8.0);
        var dw = HydraulicNetworkSolver.Solve(rede, 1.004e-6, Pvc, 3.0);
        var fwh = HydraulicNetworkSolver.Solve(rede, 1.004e-6, Pvc, 3.0, MetodoPerdaCarga.FairWhippleHsiao, MaterialFwh.Plastico);
        Assert.Equal(dw.Segments[0].FlowLitersPerSecond, fwh.Segments[0].FlowLitersPerSecond, 9);
        Assert.NotEqual(dw.Segments[0].TotalHeadLossMeters, fwh.Segments[0].TotalHeadLossMeters);
    }
}
