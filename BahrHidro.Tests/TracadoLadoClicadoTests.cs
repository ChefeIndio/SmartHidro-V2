using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// O clique na borda (face) da parede indica o lado do ponto hidrossanitário: o offset/tubo tem de seguir esse lado e nunca ir
/// para o lado oposto. Cobre as duas faces, parede desenhada nos dois sentidos e em 0°, 45°, 90°, 180° e 270°.
/// </summary>
public class TracadoLadoClicadoTests
{
    private const double Comp = 3.0;
    private static readonly (double X, double Y) Centro = (5.0, 5.0);

    private static (ParedeCena W, double Ux, double Uy, double Nx, double Ny) Parede(double graus, double esp)
    {
        double a = graus * Math.PI / 180.0, ux = Math.Cos(a), uy = Math.Sin(a);
        var w = new ParedeCena("W", Centro.X - ux * Comp / 2, Centro.Y - uy * Comp / 2, Centro.X + ux * Comp / 2, Centro.Y + uy * Comp / 2, esp, 0, 2.8);
        return (w, ux, uy, -uy, ux);   // normal = u girado +90°
    }

    public static IEnumerable<object[]> Casos()
    {
        foreach (double g in new[] { 0.0, 45.0, 90.0, 180.0, 270.0 })
            foreach (int lado in new[] { 1, -1 })
                yield return new object[] { g, lado };
    }

    // ---------- LadoClicado
    [Theory, MemberData(nameof(Casos))]
    public void Clique_Na_Face_Define_O_Lado(double graus, int lado)
    {
        var (w, _, _, nx, ny) = Parede(graus, 0.12);
        var l = ProjetorParede.LadoClicado(Centro.X + lado * nx * 0.06, Centro.Y + lado * ny * 0.06, 1.0, new[] { w });
        Assert.True(l.Determinado);
        Assert.Equal(lado * nx, l.NormalX, 6);
        Assert.Equal(lado * ny, l.NormalY, 6);
    }

    [Fact]
    public void Clique_Sobre_O_Eixo_Nao_Define_Lado()
    {
        var (w, _, _, _, _) = Parede(0, 0.12);
        var l = ProjetorParede.LadoClicado(Centro.X, Centro.Y, 1.0, new[] { w });
        Assert.False(l.Determinado);
        Assert.Equal(0, l.NormalX);
        Assert.Equal(0, l.NormalY);
    }

    [Fact]
    public void Clique_Longe_De_Toda_Parede_Nao_Define_Lado()
        => Assert.False(ProjetorParede.LadoClicado(50, 50, 1.0, new[] { Parede(0, 0.12).W }).Determinado);

    // ---------- Projetar: a normal (e o offset lateral) seguem o lado clicado
    [Theory, MemberData(nameof(Casos))]
    public void Projetar_Normal_Segue_O_Lado_Do_Clique_Na_Face(double graus, int lado)
    {
        var (w, _, _, nx, ny) = Parede(graus, 0.12);
        var p = ProjetorParede.Projetar(Centro.X + lado * nx * 0.06, Centro.Y + lado * ny * 0.06, 1.0, new[] { w });
        Assert.Equal(lado * nx, p!.NormalX, 6);
        Assert.Equal(lado * ny, p.NormalY, 6);
        Assert.False(p.LadoIndeterminado);
    }

    [Theory, MemberData(nameof(Casos))]
    public void Projetar_Sobre_O_Eixo_Usa_A_Direcao_Do_Clique_Nos_Dois_Lados(double graus, int lado)
    {
        var (w, _, _, nx, ny) = Parede(graus, 0.12);
        var p = ProjetorParede.Projetar(Centro.X, Centro.Y, 1.0, new[] { w }, direcaoPreferida: (lado * nx, lado * ny));
        Assert.Equal(lado * nx, p!.NormalX, 6);
        Assert.Equal(lado * ny, p.NormalY, 6);
        Assert.False(p.LadoIndeterminado);
    }

    [Theory, MemberData(nameof(Casos))]
    public void Direcao_Do_Clique_Vale_Mais_Que_O_Ambiente(double graus, int lado)
    {
        // ambiente só do lado +normal, clique do lado oposto (-lado): o clique manda
        var (w, _, _, nx, ny) = Parede(graus, 0.12);
        var amb = new List<AmbienteCena> { new("Sala", new List<(double, double)>
        {
            (Centro.X + nx * 0.06 - 5, Centro.Y + ny * 0.06 - 5), (Centro.X + nx * 0.06 + 5, Centro.Y + ny * 0.06 - 5),
            (Centro.X + nx * 0.06 + 5, Centro.Y + ny * 0.06 + 5), (Centro.X + nx * 0.06 - 5, Centro.Y + ny * 0.06 + 5) }, false, 0, 2.8) };
        var p = ProjetorParede.Projetar(Centro.X, Centro.Y, 1.0, new[] { w }, direcaoPreferida: (lado * nx, lado * ny), ambientes: amb);
        Assert.Equal(lado * nx, p!.NormalX, 6);
        Assert.Equal(lado * ny, p.NormalY, 6);
    }

    [Fact]
    public void Sobre_O_Eixo_Sem_Direcao_Nem_Ambiente_E_Marcado_Indeterminado()
    {
        var p = ProjetorParede.Projetar(Centro.X, Centro.Y, 1.0, new[] { Parede(0, 0.12).W });
        Assert.True(p!.LadoIndeterminado);
    }

    // ---------- traçado completo: o tubo fica do lado do clique
    private static double Lado(Ponto3 p, double nx, double ny, int lado) => lado * ((p.X - Centro.X) * nx + (p.Y - Centro.Y) * ny);

    [Theory]
    [InlineData(0.0, 1, 0.10)] [InlineData(0.0, -1, 0.10)] [InlineData(90.0, 1, 0.12)] [InlineData(90.0, -1, 0.12)]
    [InlineData(180.0, 1, 0.12)] [InlineData(270.0, -1, 0.20)] [InlineData(45.0, 1, 0.12)] [InlineData(45.0, -1, 0.12)]
    public void Gerar_Clique_Na_Face_Nao_Manda_O_Tubo_Para_O_Lado_Oposto(double graus, int lado, double esp)
    {
        var (w, ux, uy, nx, ny) = Parede(graus, esp);
        double cx = Centro.X + lado * nx * (esp / 2 + 0.005), cy = Centro.Y + lado * ny * (esp / 2 + 0.005);   // clique a 5 mm da face
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", cx, cy, 0, 0.90, lado * nx, lado * ny, 0.7) };
        var origem = new OrigemCena("Caixa", Centro.X + lado * nx * 1.5 - ux * 1.2, Centro.Y + lado * ny * 1.5 - uy * 1.2, 0.5, -lado * nx, -lado * ny);
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { w }, new List<ObstaculoCena>(), 0, 2.7, origem));
        var seg = plano.Segmentos.Where(s => s.AparelhoId == "t1").ToList();
        Assert.NotEmpty(seg);
        Assert.All(seg.SelectMany(s => s.Pontos), p => Assert.True(Lado(p, nx, ny, lado) >= -esp / 2 - 1e-6,
            $"ponto ({p.X:F3}; {p.Y:F3}) passou da face oposta (dist. assinada {Lado(p, nx, ny, lado):F3} m)"));
    }

    [Theory]
    [InlineData(0.0, 1)] [InlineData(0.0, -1)] [InlineData(90.0, 1)] [InlineData(90.0, -1)] [InlineData(180.0, 1)] [InlineData(45.0, -1)]
    public void Gerar_Clique_Sobre_O_Eixo_Com_Lado_Informado_Leva_O_Tubo_Para_O_Lado_Informado(double graus, int lado)
    {
        var (w, ux, uy, nx, ny) = Parede(graus, 0.12);
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", Centro.X, Centro.Y, 0, 0.90, lado * nx, lado * ny, 0.7) };
        var origem = new OrigemCena("Caixa", Centro.X + lado * nx * 1.5 - ux * 1.2, Centro.Y + lado * ny * 1.5 - uy * 1.2, 0.5, -lado * nx, -lado * ny);
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { w }, new List<ObstaculoCena>(), 0, 2.7, origem));
        var seg = plano.Segmentos.Where(s => s.AparelhoId == "t1").ToList();
        Assert.NotEmpty(seg);
        Assert.All(seg.SelectMany(s => s.Pontos), p => Assert.True(Lado(p, nx, ny, lado) >= -0.06 - 1e-6,
            $"ponto ({p.X:F3}; {p.Y:F3}) foi para o lado oposto (dist. assinada {Lado(p, nx, ny, lado):F3} m)"));
        Assert.Contains(seg.SelectMany(s => s.Pontos), p => Lado(p, nx, ny, lado) > 0.05);   // e saiu de fato para o lado do clique
    }

    [Fact]
    public void Gerar_Sobre_O_Eixo_Sem_Lado_Avisa()
    {
        var (w, ux, uy, nx, ny) = Parede(0, 0.12);
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", Centro.X, Centro.Y, 0, 0.90, 0, 0, 0.7) };
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { w }, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Caixa", Centro.X, Centro.Y + 1.5, 0.5, 0, -1)));
        Assert.Contains(plano.Alertas, a => a.Contains("sobre o eixo da parede"));
    }
}
