using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Modo LSF (Light Steel Framing): distribuição horizontal no entreforro, fora da faixa das paredes (montantes); dentro da parede só
/// descidas verticais retas (ΔX≈0, ΔY≈0, ΔZ&lt;0) até a cota do aparelho; alvenaria (ModoLsf = false) continua como antes.
/// </summary>
public class TracadoLsfTests
{
    private const double Forro = 2.70, Folga = 0.30, Esp = 0.12, ZPlano = Forro - Folga;

    private static (CenaHidraulica Cena, ParedeCena Parede) Cena()
    {
        // parede principal ao longo de X em y = 5; duas outras paredes formam o ambiente; origem no outro cômodo
        var w = new ParedeCena("W", 3, 5, 7, 5, Esp, 0, 2.8);
        var outras = new[] { w, new ParedeCena("W2", 7, 1, 7, 5, Esp, 0, 2.8), new ParedeCena("W3", 3, 1, 3, 5, Esp, 0, 2.8) };
        var aps = new[]
        {
            new AparelhoCena("lav", "Lavatório", "Lavatório", 4.0, 4.9, 0, 0.60, 0, -1, 0.3),
            new AparelhoCena("vs", "Vaso", "Vaso sanitário", 5.0, 4.9, 0, 0.30, 0, -1, 0.3),
            new AparelhoCena("ch", "Chuveiro", "Chuveiro", 6.2, 4.9, 0, 2.10, 0, -1, 0.4),
        };
        var origem = new OrigemCena("Caixa", 1.0, 2.0, 0.5, 1, 0);
        return (new CenaHidraulica(aps, outras, new List<ObstaculoCena>(), 0, null, origem), w);
    }

    private static PlanoDeTracado Gerar(bool lsf, double? forro = null)
    {
        var (c, _) = Cena();
        return GeradorTracadoAguaFria.Gerar(c with { CotaForroM = forro }, new OpcoesTracadoAF { ModoLsf = lsf });
    }

    private static double Hyp(double a, double b) => Math.Sqrt(a * a + b * b);
    private static bool NaFaixaDaParede(double x, double y) => Math.Abs(y - 5.0) < Esp / 2 - 1e-6 && x > 3 - 1e-6 && x < 7 + 1e-6;

    [Fact]
    public void Lsf_Distribuicao_Horizontal_Fica_Na_Cota_Do_Entreforro()
    {
        var p = Gerar(true, Forro);
        var horizontais = p.Segmentos.SelectMany(s => s.Pontos.Zip(s.Pontos.Skip(1), (a, b) => (a, b)))
            .Where(t => Math.Abs(t.a.Z - t.b.Z) < 1e-6 && Hyp(t.a.X - t.b.X, t.a.Y - t.b.Y) > 0.30).ToList();
        Assert.NotEmpty(horizontais);
        // todo trecho horizontal "longo" (distribuição) está no plano do entreforro; só as pernas curtas de saída ficam na cota do aparelho
        Assert.All(horizontais, t => Assert.Equal(ZPlano, t.a.Z, 3));
    }

    [Fact]
    public void Lsf_Trechos_Dentro_Da_Parede_Sao_Descidas_Verticais_Ate_A_Cota_Do_Aparelho()
    {
        var p = Gerar(true, Forro);
        var alturas = new Dictionary<string, double> { ["lav"] = 0.60, ["vs"] = 0.30, ["ch"] = 2.10 };
        foreach (var seg in p.Segmentos)
            for (int i = 0; i + 1 < seg.Pontos.Count; i++)
            {
                var a = seg.Pontos[i]; var b = seg.Pontos[i + 1];
                double dxy = Hyp(a.X - b.X, a.Y - b.Y);
                bool noMeio = NaFaixaDaParede((a.X + b.X) / 2, (a.Y + b.Y) / 2) && NaFaixaDaParede(a.X, a.Y) && NaFaixaDaParede(b.X, b.Y);
                if (!noMeio) continue;
                if (Math.Abs(a.Z - b.Z) < 1e-6) // horizontal dentro da faixa: só a perna perpendicular de saída (≤ meia espessura)
                {
                    Assert.True(dxy <= Esp / 2 + 1e-6 && Math.Abs(a.X - b.X) < 1e-6, $"horizontal dentro da parede: ({a.X:F3};{a.Y:F3}) → ({b.X:F3};{b.Y:F3}) em {seg.Rotulo}");
                    continue;
                }
                Assert.True(Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6, "trecho inclinado dentro da parede");
                Assert.True(b.Z - a.Z != 0);
            }
        // cada aparelho: a descida vertical vai do entreforro até a cota do conector (ΔZ<0 sentido aparelho)
        foreach (var (id, h) in alturas)
        {
            var seg = p.Segmentos.First(s => s.AparelhoId == id);
            var vert = seg.Pontos.Zip(seg.Pontos.Skip(1), (a, b) => (a, b)).Where(t => Hyp(t.a.X - t.b.X, t.a.Y - t.b.Y) < 1e-6 && Math.Abs(t.a.Z - t.b.Z) > 1e-6).ToList();
            Assert.NotEmpty(vert);
            double topo = vert.Max(t => Math.Max(t.a.Z, t.b.Z)), baixo = vert.Min(t => Math.Min(t.a.Z, t.b.Z));
            Assert.True(Math.Abs(topo - ZPlano) < 1e-3 || Math.Abs(baixo - ZPlano) < 1e-3, $"{id}: descida não parte do entreforro (topo {topo:F2}, base {baixo:F2})");
            Assert.True(Math.Min(Math.Abs(topo - h), Math.Abs(baixo - h)) < 1e-3, $"{id}: descida não chega à cota {h:F2} m");
        }
    }

    [Fact]
    public void Lsf_Sem_Forro_Na_Cena_Deriva_O_Forro_Da_Altura_Das_Paredes()
    {
        var p = Gerar(true, null);   // paredes até 2,80 m → forro 2,80 → plano 2,50
        double z = p.Segmentos.SelectMany(s => s.Pontos).Max(t => t.Z);
        Assert.Equal(2.80 - Folga, z, 3);
    }

    [Fact]
    public void Lsf_Pe_Da_Descida_Fica_Do_Lado_Clicado()
    {
        var p = Gerar(true, Forro);
        // cliques em y < 5 (lado do ambiente, normal −Y): a descida e a saída do aparelho (abaixo do entreforro) não passam do eixo para y > 5;
        // o trecho no entreforro é livre (fora da parede) e pode correr de qualquer lado
        foreach (var s in p.Segmentos.Where(s => s.AparelhoId != null))
            Assert.All(s.Pontos.Where(t => t.Z < ZPlano - 1e-3), t => Assert.True(t.Y <= 5.0 + 1e-6, $"ponto ({t.X:F2};{t.Y:F2};{t.Z:F2}) no lado oposto"));
    }

    [Fact]
    public void Alvenaria_Nao_Muda_Com_ModoLsf_Desligado()
    {
        var a = Gerar(false, Forro); var b = Gerar(false, Forro);
        Assert.Equal(a.Segmentos.Count, b.Segmentos.Count);
        // sem LSF o plano é o da altura fixa (0,60 m + ajuste de prumadas), nunca o entreforro
        Assert.DoesNotContain(a.Segmentos.SelectMany(s => s.Pontos), t => Math.Abs(t.Z - ZPlano) < 1e-6);
    }

    // ------------------------------------------------------------ cálculo hidráulico (NBR 5626): cota do forro + descida real
    private static (double Perda, double Pressao) Rede(double horizontalM, double descidaM)
    {
        var net = new HydraulicNetwork("LSF");
        var cx = new HydraulicNode { Name = "Caixa", Type = HydraulicNodeType.Reservoir, ElevationMeters = 8.0 };
        var tee = new HydraulicNode { Name = "Tê forro", Type = HydraulicNodeType.Junction, ElevationMeters = ZPlano };
        var ponto = new HydraulicNode { Name = "Chuveiro", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = ZPlano - descidaM, RelativeWeight = 0.4 };
        foreach (var n in new[] { cx, tee, ponto }) net.AddNode(n);
        net.AddSegment(new HydraulicPipeSegment { Name = "forro", StartNodeId = cx.Id, EndNodeId = tee.Id, LengthMeters = horizontalM, InternalDiameterMm = 20, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.2 });
        net.AddSegment(new HydraulicPipeSegment { Name = "descida", StartNodeId = tee.Id, EndNodeId = ponto.Id, LengthMeters = descidaM, InternalDiameterMm = 20, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 0.9 });
        var r = HydraulicNetworkSolver.Solve(net);
        double perda = r.Segments.Sum(s => s.TotalHeadLossMeters);
        var n3 = r.Nodes.First(n => n.NodeName == "Chuveiro");
        Assert.Equal(ZPlano - descidaM, n3.ElevationMeters, 6);
        return (perda, n3.AvailablePressureMca);
    }

    [Fact]
    public void Calculo_Considera_Cota_Do_Forro_E_Comprimento_Real_Da_Descida()
    {
        var curta = Rede(6.0, 0.30);      // chuveiro 2,10 m
        var longa = Rede(6.0, 2.10);      // lavatório 0,30 m: descida real de 2,10 m
        Assert.True(longa.Perda > curta.Perda, "a descida mais longa precisa somar perda de carga");
        // pressão no ponto = carga na caixa − perdas − cota do ponto (Z_forro → Z_ponto)
        Assert.Equal(8.0 - longa.Perda - (ZPlano - 2.10), longa.Pressao, 4);
        Assert.Equal(8.0 - curta.Perda - (ZPlano - 0.30), curta.Pressao, 4);
    }
}
