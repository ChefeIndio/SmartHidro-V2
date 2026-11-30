using BahrHidro.Core.Hydraulic.Sewer;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Etapa 8: esgoto NBR 8160 — caimento contínuo, caixa sifonada antes do tubo de queda, 45°.</summary>
public class TracadoEsgotoTests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.15, -0.5, 2.8);
    private static List<ParedeCena> Sala(double w = 6, double h = 4) => new() { W("S", 0, 0, w, 0), W("N", 0, h, w, h), W("O", 0, 0, 0, h), W("L", w, 0, w, h) };
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double y)
        => new(id, nome, cat, x, y, 0.0, 0.0, 0, 1);

    private static CenaHidraulica Banheiro(bool comOrigem = true)
    {
        var fx = new List<AparelhoCena>
        {
            Fx("vaso", "Vaso sanitário", "Vaso sanitário", 4.5, 1.0),
            Fx("lav", "Lavatório", "Lavatório", 3.0, 0.6),
            Fx("chu", "Chuveiro", "Chuveiro", 2.0, 0.6),
        };
        var origem = comOrigem ? new OrigemCena("Tubo de queda", 0.3, 3.0, -0.2, 1, 0) : null;
        return new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, origem);
    }

    private static IEnumerable<(Ponto3 A, Ponto3 B)> Trechos(SegmentoTracado s)
        => Enumerable.Range(1, s.Pontos.Count - 1).Select(i => (s.Pontos[i - 1], s.Pontos[i]));

    [Fact]
    public void Aparelhos_De_Banheiro_Passam_Por_Uma_Caixa_Sifonada()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        var cx = Assert.Single(p.CaixasSifonadas);
        Assert.Contains("lav", cx.AparelhoIds);
        Assert.Contains("chu", cx.AparelhoIds);
        Assert.DoesNotContain("vaso", cx.AparelhoIds);
    }

    [Fact]
    public void Vaso_Usa_DN100()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        var desc = p.Segmentos.First(s => s.AparelhoId == "vaso");
        Assert.True(desc.DiametroMm >= 100);
    }

    [Fact]
    public void Caimento_Continuo_Cota_Sobe_No_Sentido_Contrario_Ao_Fluxo()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        foreach (var s in p.Segmentos.Where(s => s.AparelhoId == null && s.CaimentoPercent > 0))
            foreach (var (a, b) in Trechos(s))
            {
                double len = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
                if (len < 1e-6) continue;
                Assert.True(Math.Abs(b.Z - a.Z) >= len * s.CaimentoPercent / 100.0 - 1e-6, "declividade abaixo do mínimo da norma");
            }
    }

    [Fact]
    public void Declividade_Respeita_Minimo_Por_DN()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        foreach (var s in p.Segmentos.Where(s => s.CaimentoPercent > 0))
            Assert.True(s.CaimentoPercent >= Nbr8160Tabelas.DeclividadeMinimaPercent((int)s.DiametroMm) - 1e-9);
    }

    [Fact]
    public void Cota_Do_Coletor_Na_Origem_E_A_Do_Tubo_De_Queda()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        var lig = p.Segmentos.First(s => s.Rotulo.Contains("ligação ao tubo de queda"));
        Assert.Equal(-0.2, lig.Pontos[0].Z, 6);
        Assert.Equal(-0.2, lig.Pontos[^1].Z, 6);
    }

    [Fact]
    public void Ramal_Do_Banheiro_Chega_A_Caixa_Antes_Do_Coletor()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        var cx = p.CaixasSifonadas[0];
        var ramais = p.Segmentos.Where(s => s.Rotulo.Contains(cx.Id)).ToList();
        Assert.NotEmpty(ramais);
        Assert.Contains(ramais, s => s.Pontos.Any(pt => Math.Abs(pt.X - cx.Entrada.X) < 1e-6 && Math.Abs(pt.Y - cx.Entrada.Y) < 1e-6));
    }

    [Fact]
    public void Sem_Caixa_Para_Cozinha()
    {
        var fx = new List<AparelhoCena> { Fx("pia", "Pia de cozinha", "Pia", 3, 0.6) };
        var cena = new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Queda", 0.3, 3, -0.2, 1, 0));
        var p = GeradorTracadoEsgoto.Gerar(cena);
        Assert.Empty(p.CaixasSifonadas);
        Assert.All(p.Segmentos, s => Assert.True(s.DiametroMm >= 50));
    }

    [Fact]
    public void Trechos_Horizontais_Sao_Ortogonais_Ou_A_45_Graus()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        foreach (var s in p.Segmentos)
            foreach (var (a, b) in Trechos(s))
            {
                double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y);
                if (dx < 1e-6 || dy < 1e-6) continue;
                Assert.True(Math.Abs(dx - dy) < 1e-4, "trecho horizontal fora de 0/45/90");
            }
    }

    [Fact]
    public void Sem_Origem_Gera_Alerta_E_Plano()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro(false));
        Assert.NotEmpty(p.Segmentos);
        Assert.Contains(p.Alertas, a => a.Contains("tubo de queda"));
    }

    [Fact]
    public void Desnivel_Insuficiente_Gera_Alerta()
    {
        var fx = new List<AparelhoCena> { Fx("vaso", "Vaso sanitário", "Vaso sanitário", 5.8, 3.8) };
        var cena = new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Queda", 0.3, 0.3, -0.02, 1, 0));
        var p = GeradorTracadoEsgoto.Gerar(cena);
        Assert.Contains(p.Alertas, a => a.Contains("caimento"));
    }

    [Fact]
    public void Saida_Da_Caixa_Desce_Ate_O_Coletor_Sem_Salto_De_Cota()
    {
        var p = GeradorTracadoEsgoto.Gerar(Banheiro());
        var cx = p.CaixasSifonadas[0];
        var pontas = p.Segmentos.SelectMany(s => s.Pontos).Where(pt => Math.Abs(pt.X - cx.Saida.X) < 1e-6 && Math.Abs(pt.Y - cx.Saida.Y) < 1e-6).ToList();
        Assert.Contains(pontas, pt => Math.Abs(pt.Z - cx.Saida.Z) < 1e-6);
        Assert.True(pontas.Count >= 2);
    }

    [Fact]
    public void Mudanca_De_Direcao_Horizontal_Nunca_E_Joelho_De_90()
    {
        // vaso longe do tubo de queda em x e y: o caminho tem pelo menos uma mudança de direção
        var fx = new List<AparelhoCena> { Fx("vaso", "Vaso sanitário", "Vaso sanitário", 5.0, 3.5) };
        var cena = new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Queda", 0.3, 0.6, -0.2, 1, 0));
        var p = GeradorTracadoEsgoto.Gerar(cena);
        foreach (var s in p.Segmentos)
            for (int i = 2; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 2]; var b = s.Pontos[i - 1]; var c = s.Pontos[i];
                double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
                double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
                if (lu < 1e-6 || lv < 1e-6) continue;
                double cos = (ux * vx + uy * vy) / (lu * lv);
                Assert.False(Math.Abs(cos) < 1e-6, $"joelho de 90° horizontal em '{s.Rotulo}'");
            }
        Assert.Contains(p.Segmentos, s => Enumerable.Range(1, s.Pontos.Count - 1).Any(i =>
            Math.Abs(Math.Abs(s.Pontos[i].X - s.Pontos[i - 1].X) - Math.Abs(s.Pontos[i].Y - s.Pontos[i - 1].Y)) < 1e-4 && Math.Abs(s.Pontos[i].X - s.Pontos[i - 1].X) > 1e-6));
    }
}
