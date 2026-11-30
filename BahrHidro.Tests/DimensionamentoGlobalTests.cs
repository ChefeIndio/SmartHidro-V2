using BahrHidro.Core;
using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

public class NomesTuboTests
{
    /// <summary>Reservatório → T1(2 tubos) → nó → ramal A(1 tubo) e ramal B(1 tubo). Segmentos adicionados fora de ordem de propósito.</summary>
    private static (HydraulicNetwork Rede, HydraulicPipeSegment Tronco, HydraulicPipeSegment RamalA, HydraulicPipeSegment RamalB) Rede()
    {
        var rede = new HydraulicNetwork("T");
        var r = new HydraulicNode { Name = "R", Type = HydraulicNodeType.Reservoir, ElevationMeters = 10 };
        var n = new HydraulicNode { Name = "N", Type = HydraulicNodeType.Junction };
        var a = new HydraulicNode { Name = "A", Type = HydraulicNodeType.ConsumptionPoint, RelativeWeight = 0.7 };
        var b = new HydraulicNode { Name = "B", Type = HydraulicNodeType.ConsumptionPoint, RelativeWeight = 0.3 };
        rede.AddNode(r); rede.AddNode(n); rede.AddNode(a); rede.AddNode(b);
        var ramalB = new HydraulicPipeSegment { Name = "x", StartNodeId = n.Id, EndNodeId = b.Id, LengthMeters = 2, AbsoluteRoughnessMm = 0.0015 };
        var ramalA = new HydraulicPipeSegment { Name = "y", StartNodeId = n.Id, EndNodeId = a.Id, LengthMeters = 3, AbsoluteRoughnessMm = 0.0015 };
        var tronco = new HydraulicPipeSegment { Name = "z", StartNodeId = r.Id, EndNodeId = n.Id, LengthMeters = 5, AbsoluteRoughnessMm = 0.0015 };
        rede.AddSegment(ramalB); rede.AddSegment(ramalA); rede.AddSegment(tronco);
        return (rede, tronco, ramalA, ramalB);
    }

    [Fact]
    public void Ordem_Topologica_Vai_Do_Reservatorio_Aos_Pontos()
    {
        var (rede, tronco, a, b) = Rede();
        var ordem = NomesTubo.OrdemTopologica(rede);
        Assert.Equal(tronco.Id, ordem[0].Id);
        Assert.Equal(new[] { a.Id, b.Id }.ToHashSet(), ordem.Skip(1).Select(s => s.Id).ToHashSet());
    }

    [Fact]
    public void Nomes_Sao_Sequenciais_Com_Zero_A_Esquerda_Na_Ordem_Topologica()
    {
        var (rede, tronco, a, b) = Rede();
        var marcas = new Dictionary<Guid, IReadOnlyList<string?>>
        {
            [tronco.Id] = new string?[] { null, "" },
            [a.Id] = new string?[] { "Pipe 17" },
            [b.Id] = new string?[] { null }
        };
        var r = NomesTubo.Atribuir(rede, marcas);
        Assert.Equal(new[] { "Tubo 01", "Tubo 02" }, r.PorSegmento[tronco.Id]);
        Assert.Equal("Tubo 01 a 02", r.RotuloDoSegmento[tronco.Id]);
        var todos = r.PorSegmento.Values.SelectMany(x => x).ToList();
        Assert.Equal(new[] { "Tubo 01", "Tubo 02", "Tubo 03", "Tubo 04" }, todos.OrderBy(x => x));
    }

    [Fact]
    public void Largura_Cresce_Com_O_Total()
    {
        Assert.Equal("Tubo 01", NomesTubo.Formatar(1, 99));
        Assert.Equal("Tubo 099", NomesTubo.Formatar(99, 100));
        Assert.Equal("Tubo 007", NomesTubo.Formatar(7, 250));
    }

    [Fact]
    public void Marca_Ja_No_Padrao_E_Preservada_E_Duplicada_Recebe_Novo_Numero()
    {
        var (rede, tronco, a, b) = Rede();
        var marcas = new Dictionary<Guid, IReadOnlyList<string?>>
        {
            [tronco.Id] = new string?[] { "Tubo 3" },     // preservada (normalizada para "Tubo 03")
            [a.Id] = new string?[] { "tubo 03" },         // duplicada → novo número
            [b.Id] = new string?[] { "Tubo 02" }          // preservada
        };
        var r = NomesTubo.Atribuir(rede, marcas);
        Assert.Equal("Tubo 03", r.PorSegmento[tronco.Id][0]);
        Assert.Equal("Tubo 02", r.PorSegmento[b.Id][0]);
        Assert.Equal("Tubo 01", r.PorSegmento[a.Id][0]);
        Assert.Equal(3, r.PorSegmento.Values.SelectMany(x => x).Distinct().Count());
    }

    [Fact]
    public void AplicarRotulos_Renomeia_Os_Trechos_Da_Rede()
    {
        var (rede, tronco, a, b) = Rede();
        var marcas = rede.Segments.ToDictionary(s => s.Id, _ => (IReadOnlyList<string?>)new string?[] { null });
        var r = NomesTubo.Atribuir(rede, marcas);
        NomesTubo.AplicarRotulos(rede, r.RotuloDoSegmento);
        Assert.Equal("Tubo 01", rede.FindSegment(tronco.Id)!.Name);
        Assert.All(rede.Segments, s => Assert.StartsWith("Tubo 0", s.Name));
    }
}

public class DimensionamentoGlobalTests
{
    private static readonly List<PipeDiameterOption> Pvc = new()
    {
        new("DE 20", 17.0), new("DE 25", 21.6), new("DE 32", 27.8), new("DE 40", 35.2), new("DE 50", 44.0), new("DE 60", 53.4)
    };

    private static (HydraulicNetwork Rede, Guid Tronco, Guid RamalA, Guid RamalB) Rede()
    {
        var rede = new HydraulicNetwork("G");
        var r = new HydraulicNode { Name = "R", Type = HydraulicNodeType.Reservoir, ElevationMeters = 8 };
        var n = new HydraulicNode { Name = "N", Type = HydraulicNodeType.Junction, ElevationMeters = 0 };
        var a = new HydraulicNode { Name = "A", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0, RelativeWeight = 12.0 };
        var b = new HydraulicNode { Name = "B", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0, RelativeWeight = 12.0 };
        rede.AddNode(r); rede.AddNode(n); rede.AddNode(a); rede.AddNode(b);
        var t = new HydraulicPipeSegment { Name = "Tubo 01", StartNodeId = r.Id, EndNodeId = n.Id, LengthMeters = 6, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.0 };
        var ra = new HydraulicPipeSegment { Name = "Tubo 02", StartNodeId = n.Id, EndNodeId = a.Id, LengthMeters = 4, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.5 };
        var rb = new HydraulicPipeSegment { Name = "Tubo 03", StartNodeId = n.Id, EndNodeId = b.Id, LengthMeters = 4, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.5 };
        rede.AddSegment(t); rede.AddSegment(ra); rede.AddSegment(rb);
        return (rede, t.Id, ra.Id, rb.Id);
    }

    [Fact]
    public void Dimensiona_A_Rede_Inteira_De_Uma_So_Vez()
    {
        var (rede, tronco, ra, rb) = Rede();
        var r = DimensionamentoGlobal.Executar(rede, Pvc);

        Assert.Equal(3, r.DiametrosFinaisMm.Count);
        Assert.All(r.DiametrosFinaisMm.Values, d => Assert.True(d > 0));
        var q = r.Projeto.Calculo.Segments.ToDictionary(s => s.SegmentId, s => s.FlowLitersPerSecond);
        // vazão do tronco = função da soma dos pesos de jusante (maior que cada ramal)
        Assert.True(q[tronco] > q[ra]);
        Assert.True(q[tronco] > q[rb]);
        Assert.True(r.DiametrosFinaisMm[tronco] >= r.DiametrosFinaisMm[ra]);
        Assert.Empty(r.TrechosManuais);
    }

    [Fact]
    public void Pesos_Acumulados_Somam_Tudo_A_Jusante()
    {
        var (rede, tronco, ra, rb) = Rede();
        var pesos = DimensionamentoGlobal.PesosAcumulados(rede);
        Assert.Equal(24.0, pesos[tronco], 6);
        Assert.Equal(12.0, pesos[ra], 6);
        Assert.Equal(12.0, pesos[rb], 6);
    }

    [Fact]
    public void Recalcula_Toda_A_Rede_Apos_Alterar_O_Diametro_De_Um_Tubo()
    {
        var (rede, tronco, ra, rb) = Rede();
        var antes = DimensionamentoGlobal.Executar(rede, Pvc);
        double velAntes = antes.Projeto.Calculo.Segments.Single(s => s.SegmentId == ra).VelocityMetersPerSecond;
        double pressaoAntes = antes.Projeto.Calculo.Nodes.Single(n => n.NodeName == "A").AvailablePressureMca;

        // projetista força o ramal A para o menor diâmetro
        Assert.True(antes.DiametrosFinaisMm[ra] > 17.0, "Pré-condição: o automático deve escolher mais que o menor diâmetro.");
        var manual = new Dictionary<Guid, double> { [ra] = 17.0 };
        var depois = DimensionamentoGlobal.Executar(rede, Pvc, manual);

        Assert.Equal(17.0, depois.DiametrosFinaisMm[ra], 3);
        Assert.Contains(ra, depois.TrechosManuais);
        double velDepois = depois.Projeto.Calculo.Segments.Single(s => s.SegmentId == ra).VelocityMetersPerSecond;
        double pressaoDepois = depois.Projeto.Calculo.Nodes.Single(n => n.NodeName == "A").AvailablePressureMca;
        Assert.True(velDepois > velAntes, "Diâmetro menor deve elevar a velocidade.");
        Assert.True(pressaoDepois < pressaoAntes, "Mais perda de carga reduz a pressão no ponto.");
        // os demais trechos continuam dimensionados na mesma chamada
        Assert.True(depois.DiametrosFinaisMm[tronco] > 0 && depois.DiametrosFinaisMm[rb] > 0);
        // a rede original não é alterada pela simulação
        Assert.Null(rede.FindSegment(ra)!.InternalDiameterMm);
    }
}

public class ComprimentoMinimoTrechoTests
{
    private static Ponto3 P(double x, double y, double z = 0) => new(x, y, z);

    [Fact]
    public void Perna_Curta_Inicial_E_Alongada_Para_015m_Sem_Mover_As_Pontas()
    {
        var pts = new[] { P(0, 0), P(0.10, 0), P(0.10, 2), P(1.0, 2) };
        var r = ComprimentoMinimoTrecho.Garantir(pts);
        Assert.Empty(ComprimentoMinimoTrecho.Violacoes(r));
        Assert.Equal(pts[0], r[0]);
        Assert.Equal(pts[^1], r[^1]);
        Assert.Equal(pts.Length, r.Count);
    }

    [Fact]
    public void Degrau_Curto_No_Meio_E_Corrigido_Deslocando_O_Resto()
    {
        // joelho de 8 cm entre dois trechos longos (diâmetro maior não cabe)
        var pts = new[] { P(0, 0), P(0, 1), P(0.08, 1), P(0.08, 3), P(2, 3) };
        var r = ComprimentoMinimoTrecho.Garantir(pts);
        Assert.Empty(ComprimentoMinimoTrecho.Violacoes(r));
        Assert.Equal(pts[0], r[0]);
        Assert.Equal(pts[^1], r[^1]);
    }

    [Fact]
    public void Trecho_Que_Ja_Cumpre_Nao_Muda()
    {
        var pts = new[] { P(0, 0), P(0, 1), P(1, 1) };
        Assert.Equal(pts, ComprimentoMinimoTrecho.Garantir(pts));
    }

    [Fact]
    public void Violacoes_Lista_As_Pernas_Abaixo_Do_Minimo()
    {
        var v = ComprimentoMinimoTrecho.Violacoes(new[] { P(0, 0), P(0.1, 0), P(0.1, 1) });
        Assert.Equal(new[] { 0 }, v);
        Assert.Equal(0.15, ComprimentoMinimoTrecho.MinimoM);
    }
}
