using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Etapas 1-3 do traçado "nível projetista": DTOs da cena, snapping perpendicular e planos de cota.</summary>
public class CenaProjecaoCotasTests
{
    private static ParedeCena Parede(string id, double x1, double y1, double x2, double y2, double esp = 0.15)
        => new(id, x1, y1, x2, y2, esp, 0, 2.8);

    // ------------------------------------------------------------------ snapping
    [Fact]
    public void Projecao_E_Perpendicular_Ao_Eixo_E_Aponta_Para_O_Aparelho()
    {
        var p = ProjetorParede.Projetar(1.3, 0.4, 0.6, new[] { Parede("P", 0, 0, 4, 0) });
        Assert.NotNull(p);
        Assert.Equal(1.3, p!.X, 6);
        Assert.Equal(0.0, p.Y, 6);
        Assert.Equal(0.0, p.NormalX, 6);
        Assert.Equal(1.0, p.NormalY, 6);
        Assert.True(p.Perpendicular);
    }

    [Fact]
    public void Projecao_Em_Parede_Diagonal_Mantem_Perpendicularidade()
    {
        double t = 30 * Math.PI / 180;
        var w = Parede("D", 0, 0, 4 * Math.Cos(t), 4 * Math.Sin(t));
        double mx = 2 * Math.Cos(t), my = 2 * Math.Sin(t);
        var p = ProjetorParede.Projetar(mx - 0.3 * Math.Sin(t), my + 0.3 * Math.Cos(t), 1.0, new[] { w })!;
        Assert.Equal(mx, p.X, 6);
        Assert.Equal(my, p.Y, 6);
        // normal ⟂ eixo
        Assert.Equal(0.0, p.NormalX * Math.Cos(t) + p.NormalY * Math.Sin(t), 6);
        Assert.Equal(0.3, p.DistanciaM, 6);
    }

    [Fact]
    public void Projecao_Escolhe_A_Parede_Mais_Proxima()
    {
        var paredes = new[] { Parede("longe", 0, 1.0, 4, 1.0), Parede("perto", 0, 0, 4, 0) };
        Assert.Equal("perto", ProjetorParede.Projetar(2, 0.2, 1, paredes)!.ParedeId);
    }

    [Fact]
    public void Projecao_Empate_Prefere_A_Parede_Mais_Longa()
    {
        var paredes = new[] { Parede("curta", 0, 0.5, 0.4, 0.5), Parede("longa", -2, -0.5, 3, -0.5) };
        // ponto em y=0, x=0.2: ambas a 0,5 m
        Assert.Equal("longa", ProjetorParede.Projetar(0.2, 0.0, 1, paredes)!.ParedeId);
    }

    [Fact]
    public void Projecao_Prefere_Parede_Com_Projecao_Dentro_Do_Comprimento()
    {
        // a parede "ponta" está mais perto, mas o ponto está além da sua extremidade (projeção presa à ponta)
        var paredes = new[] { Parede("ponta", 0, 0, 1, 0), Parede("lateral", 0, 0.6, 6, 0.6) };
        var p = ProjetorParede.Projetar(3.0, 0.3, 1, paredes)!;
        Assert.Equal("lateral", p.ParedeId);
        Assert.True(p.Perpendicular);
    }

    [Fact]
    public void Projecao_So_Ponta_Disponivel_Marca_Nao_Perpendicular()
    {
        var p = ProjetorParede.Projetar(1.4, 0.3, 1, new[] { Parede("ponta", 0, 0, 1, 0) })!;
        Assert.False(p.Perpendicular);
        Assert.Equal(1.0, p.X, 6);
    }

    [Fact]
    public void Projecao_Ignora_Parede_De_Outro_Pavimento_E_Alem_Do_Alcance()
    {
        var outroPavimento = new ParedeCena("alta", 0, 0, 4, 0, 0.15, 3.0, 5.8);
        Assert.Null(ProjetorParede.Projetar(1, 0.2, 0.6, new[] { outroPavimento }));
        Assert.Null(ProjetorParede.Projetar(1, 2.0, 0.6, new[] { Parede("P", 0, 0, 4, 0) }));
    }

    [Fact]
    public void Projecao_Na_Face_Desloca_Meia_Espessura_Para_O_Ambiente()
    {
        var p = ProjetorParede.Projetar(1, 0.4, 1, new[] { Parede("P", 0, 0, 4, 0, 0.20) }, naFace: true)!;
        Assert.Equal(0.10, p.Y, 6);
    }

    [Fact]
    public void Projecao_Ponto_Sobre_O_Eixo_Usa_Direcao_Preferida()
    {
        var w = new[] { Parede("P", 0, 0, 4, 0) };
        Assert.Equal(-1.0, ProjetorParede.Projetar(1, 0, 1, w, direcaoPreferida: (0, -1))!.NormalY, 6);
        Assert.Equal(1.0, ProjetorParede.Projetar(1, 0, 1, w, direcaoPreferida: (0, 1))!.NormalY, 6);
    }

    // ------------------------------------------------------------------ cotas
    [Fact]
    public void Cota_AlturaFixa_E_Piso_Mais_Altura()
        => Assert.Equal(0.60, PlanoCotas.CotaRamal(0, 2.7, new OpcoesCotas { AlturaRamalM = 0.60 }, out var av), 6);

    [Fact]
    public void Cota_Piso_Diferente_De_Zero_Desloca_O_Plano()
        => Assert.Equal(3.30, PlanoCotas.CotaRamal(3.0, 5.7, new OpcoesCotas { AlturaRamalM = 0.30 }, out _), 6);

    [Fact]
    public void Cota_Forro_E_Forro_Menos_Folga()
        => Assert.Equal(2.40, PlanoCotas.CotaRamal(0, 2.70, new OpcoesCotas { Modo = ModoPlanoRamal.Forro, FolgaForroM = 0.30 }, out _), 6);

    [Fact]
    public void Cota_Forro_Sem_Forro_Cai_Na_Altura_Fixa_Com_Aviso()
    {
        double z = PlanoCotas.CotaRamal(0, null, new OpcoesCotas { Modo = ModoPlanoRamal.Forro }, out var aviso);
        Assert.Equal(0.60, z, 6);
        Assert.Contains("Forro não informado", aviso);
    }

    [Fact]
    public void Cota_Acima_Do_Forro_E_Limitada_Com_Aviso()
    {
        double z = PlanoCotas.CotaRamal(0, 0.65, new OpcoesCotas { AlturaRamalM = 0.60, MargemMinimaM = 0.10 }, out var aviso);
        Assert.Equal(0.55, z, 6);
        Assert.NotNull(aviso);
    }

    [Fact]
    public void Prumada_E_Estritamente_Vertical()
    {
        var s = PlanoCotas.PrumadaReta(2.0, 3.0, 1.1, 0.6);
        Assert.Equal(2, s.Count);
        Assert.All(s, p => { Assert.Equal(2.0, p.X); Assert.Equal(3.0, p.Y); });
    }

    [Fact]
    public void Prumada_Ja_Na_Cota_E_Vazia()
        => Assert.Empty(PlanoCotas.PrumadaReta(0, 0, 0.6, 0.6));

    // ------------------------------------------------------------------ DTOs
    [Fact]
    public void PlanoDeTracado_Soma_Comprimentos_3D()
    {
        var plano = new PlanoDeTracado(new[]
        {
            new SegmentoTracado("a", "AF", 25, 0, new[] { new Ponto3(0, 0, 0), new Ponto3(3, 0, 0), new Ponto3(3, 0, 4) })
        }, Array.Empty<string>());
        Assert.Equal(7.0, plano.ComprimentoTotalM, 6);
    }

    [Fact]
    public void Aparelho_Cota_Do_Ponto_E_Piso_Mais_Altura()
        => Assert.Equal(3.6, new AparelhoCena("1", "Pia", "Pia", 0, 0, 3.0, 0.6, 0, 1).CotaPontoM, 6);
}
