using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Critério estrito do lado clicado: o tubo do aparelho fica do mesmo lado do EIXO da parede em que o usuário clicou:
/// nenhum ponto no lado oposto e o pé da prumada com (pontoTubo − pontoEixo) · vClick &gt; 0. O teste antigo (<see cref="TracadoLadoClicadoTests"/>) só exigia
/// "não passar da face oposta", o que deixa o tubo na metade/face oposta da parede passar.
/// A inversão <c>Wall.Flipped</c> é simulada desenhando a mesma parede nos dois sentidos (a normal do Revit troca de sinal);
/// o Core só enxerga o eixo (X1,Y1 → X2,Y2), nunca a orientação do Revit — por isso o resultado não pode depender dela.
/// </summary>
public class TracadoLadoClicadoEixoTests
{
    private const double Comp = 3.0;
    private static readonly (double X, double Y) Centro = (5.0, 5.0);

    private static (ParedeCena W, double Ux, double Uy, double Nx, double Ny) Parede(double graus, double esp, bool desenhadaAoContrario)
    {
        double a = graus * Math.PI / 180.0, ux = Math.Cos(a), uy = Math.Sin(a);
        double x1 = Centro.X - ux * Comp / 2, y1 = Centro.Y - uy * Comp / 2, x2 = Centro.X + ux * Comp / 2, y2 = Centro.Y + uy * Comp / 2;
        if (desenhadaAoContrario) { (x1, y1, x2, y2) = (x2, y2, x1, y1); ux = -ux; uy = -uy; }
        return (new ParedeCena("W", x1, y1, x2, y2, esp, 0, 2.8), ux, uy, -uy, ux);
    }

    /// <summary>Distância assinada ao eixo da parede, positiva no lado do clique (n = vClick normalizado).</summary>
    private static double LadoDoClique(Ponto3 p, double nx, double ny) => (p.X - Centro.X) * nx + (p.Y - Centro.Y) * ny;


    /// <summary>
    /// Critério do lado clicado: (1) NENHUM ponto do tubo cai no lado oposto do eixo; (2) o pé da prumada (fim da primeira perna, a partir do
    /// conector) fica DENTRO da parede, na metade do lado do clique: 0 ≤ (pontoTubo − pontoEixo)·vClick ≤ espessura/2. O tronco que acompanha a
    /// parede e o pé podem correr exatamente sobre o eixo (dist. 0): é o centro da parede, não o lado oposto. Parede de espessura desconhecida (0)
    /// não limita a frente.
    /// </summary>
    private static void AssertLadoDoClique(IReadOnlyList<Ponto3> pts, double nx, double ny, string ctx = "", double esp = 0.0)
    {
        Assert.True(pts.Count >= 2, ctx + " tubo sem pontos");
        Assert.All(pts, p => Assert.True(LadoDoClique(p, nx, ny) >= -1e-6,
            $"{ctx} ponto ({p.X:F3}; {p.Y:F3}; {p.Z:F2}) está no lado OPOSTO ao clique (dist. ao eixo {LadoDoClique(p, nx, ny):F3} m)"));
        var pe = pts[1];
        double d = LadoDoClique(pe, nx, ny);
        Assert.True(d >= -1e-6, $"{ctx} pé da prumada ({pe.X:F3}; {pe.Y:F3}) no lado oposto (dist. {d:F3} m)");
        if (esp > 0)
            Assert.True(d <= esp / 2 + 1e-6, $"{ctx} pé da prumada ({pe.X:F3}; {pe.Y:F3}) À FRENTE da parede, fora dela (dist. {d:F3} m > {esp / 2:F3} m)");
    }

    private static PlanoDeTracado Gerar(ParedeCena w, double ux, double uy, double nx, double ny, IEnumerable<(string Id, string Nome, string Cat, double Along, double Perp, double H)> aps)
    {
        // Along: posição ao longo da parede; Perp: distância assinada ao eixo (já com o sinal do lado clicado). dir = vClick normalizado
        double sx = Math.Sign(aps.First().Perp);
        var lista = aps.Select(t => new AparelhoCena(t.Id, t.Nome, t.Cat, Centro.X + ux * t.Along + nx * t.Perp, Centro.Y + uy * t.Along + ny * t.Perp, 0, t.H, sx * nx, sx * ny, 0.7)).ToList();
        var origem = new OrigemCena("Caixa", Centro.X + nx * sx * 1.5 - ux * 1.4, Centro.Y + ny * sx * 1.5 - uy * 1.4, 0.5, -sx * nx, -sx * ny);
        return GeradorTracadoAguaFria.Gerar(new CenaHidraulica(lista, new[] { w }, new List<ObstaculoCena>(), 0, 2.7, origem));
    }

    public static IEnumerable<object[]> Casos()
    {
        foreach (double g in new[] { 0.0, 90.0, 180.0, 270.0, 45.0 })           // horizontal, vertical, inclinada
            foreach (bool contrario in new[] { false, true })                    // Wall.Flipped / sentido de desenho
                foreach (int lado in new[] { 1, -1 })                             // face "interna" vs "externa"
                    yield return new object[] { g, contrario, lado };
    }

    // ---------- 1. conector NA face clicada (clique na borda da parede): o caso do relato
    [Theory, MemberData(nameof(Casos))]
    public void Clique_Na_Face_Mantem_Todo_O_Tubo_Do_Lado_Do_Clique(double graus, bool contrario, int lado)
    {
        const double esp = 0.12;
        var (w, ux, uy, nx, ny) = Parede(graus, esp, contrario);
        var plano = Gerar(w, ux, uy, nx, ny, new[] { ("t1", "Chuveiro 01", "Chuveiro", 0.0, lado * (esp / 2 + 0.005), 1.10) });
        var pts = plano.Segmentos.Where(s => s.AparelhoId == "t1").SelectMany(s => s.Pontos).ToList();
        Assert.NotEmpty(pts);
        AssertLadoDoClique(pts, lado * nx, lado * ny, esp: esp);
    }

    // ---------- 2. paredes de espessuras variadas (drywall 7 cm, bloco 12/20 cm)
    [Theory]
    [InlineData(0.07)] [InlineData(0.10)] [InlineData(0.12)] [InlineData(0.15)] [InlineData(0.20)]
    public void Espessuras_Variadas_Tubo_Fica_Do_Lado_Do_Clique(double esp)
    {
        foreach (double g in new[] { 0.0, 90.0, 180.0, 270.0 })
            foreach (int lado in new[] { 1, -1 })
            {
                var (w, ux, uy, nx, ny) = Parede(g, esp, false);
                var plano = Gerar(w, ux, uy, nx, ny, new[] { ("t1", "Lavatório 01", "Lavatório", 0.0, lado * (esp / 2 + 0.005), 0.60) });
                var pts = plano.Segmentos.Where(s => s.AparelhoId == "t1").SelectMany(s => s.Pontos).ToList();
                Assert.NotEmpty(pts);
                AssertLadoDoClique(pts, lado * nx, lado * ny, $"{g}° lado {lado} esp {esp}:", esp: esp);
            }
    }

    // ---------- 3. conector afastado da parede (família com conector na frente da peça): continua do lado do clique
    [Theory]
    [InlineData(0.0, 1, 0.12)] [InlineData(0.0, -1, 0.12)] [InlineData(90.0, 1, 0.20)] [InlineData(270.0, -1, 0.20)] [InlineData(180.0, 1, 0.12)]
    public void Conector_Afastado_Tubo_Fica_Do_Lado_Do_Clique(double graus, int lado, double esp)
    {
        var (w, ux, uy, nx, ny) = Parede(graus, esp, false);
        var plano = Gerar(w, ux, uy, nx, ny, new[] { ("t1", "Vaso 01", "Vaso", 0.0, lado * 0.25, 0.30) });
        var pts = plano.Segmentos.Where(s => s.AparelhoId == "t1").SelectMany(s => s.Pontos).ToList();
        Assert.NotEmpty(pts);
        AssertLadoDoClique(pts, lado * nx, lado * ny, esp: esp);
    }

    // ---------- 4. vários aparelhos na mesma parede e do mesmo lado (lavatório + vaso): nenhum cruza o eixo
    [Theory]
    [InlineData(0.0, 1)] [InlineData(0.0, -1)] [InlineData(90.0, 1)] [InlineData(90.0, -1)] [InlineData(180.0, 1)] [InlineData(270.0, -1)]
    public void Lavatorio_E_Vaso_Na_Mesma_Parede_Ficam_Do_Lado_Do_Clique(double graus, int lado)
    {
        const double esp = 0.12;
        var (w, ux, uy, nx, ny) = Parede(graus, esp, false);
        var plano = Gerar(w, ux, uy, nx, ny, new[]
        {
            ("t1", "Lavatório 01", "Lavatório", -0.60, lado * (esp / 2 + 0.005), 0.60),
            ("t2", "Vaso 01", "Vaso", 0.50, lado * (esp / 2 + 0.005), 0.30),
        });
        foreach (var id in new[] { "t1", "t2" })
        {
            var pts = plano.Segmentos.Where(s => s.AparelhoId == id).SelectMany(s => s.Pontos).ToList();
            Assert.NotEmpty(pts);
            AssertLadoDoClique(pts, lado * nx, lado * ny, id + ":", esp);
        }
    }

    // ---------- 5. todo o plano (inclusive o tronco/ramal compartilhado), não só o segmento do aparelho
    [Theory]
    [InlineData(0.0, 1)] [InlineData(90.0, -1)] [InlineData(180.0, -1)] [InlineData(270.0, 1)]
    public void Plano_Inteiro_Fica_Do_Lado_Do_Clique(double graus, int lado)
    {
        const double esp = 0.12;
        var (w, ux, uy, nx, ny) = Parede(graus, esp, false);
        var plano = Gerar(w, ux, uy, nx, ny, new[]
        {
            ("t1", "Lavatório 01", "Lavatório", -0.60, lado * (esp / 2 + 0.005), 0.60),
            ("t2", "Vaso 01", "Vaso", 0.50, lado * (esp / 2 + 0.005), 0.30),
        });
        Assert.All(plano.Segmentos.SelectMany(s => s.Pontos), p => Assert.True(LadoDoClique(p, lado * nx, lado * ny) >= -1e-6,
            $"ponto ({p.X:F3}; {p.Y:F3}; {p.Z:F2}) do lado oposto (dist. ao eixo {LadoDoClique(p, lado * nx, lado * ny):F3} m)"));
        foreach (var id in new[] { "t1", "t2" })
            AssertLadoDoClique(plano.Segmentos.First(s => s.AparelhoId == id).Pontos, lado * nx, lado * ny, id + ":", esp);
    }
}

public class TracadoPernaParaForaDaParedeTests
{
    private const double Comp = 3.0;
    private static readonly (double X, double Y) C = (5.0, 5.0);

    [Theory]
    [InlineData(0.0, 1, 0.12)] [InlineData(0.0, -1, 0.12)] [InlineData(90.0, 1, 0.12)] [InlineData(90.0, -1, 0.10)]
    [InlineData(180.0, 1, 0.12)] [InlineData(270.0, -1, 0.15)] [InlineData(45.0, 1, 0.12)] [InlineData(45.0, -1, 0.12)]
    public void Prumada_Termina_Em_Joelho_Com_Perna_Para_Fora_Da_Parede(double graus, int lado, double esp)
    {
        double a = graus * Math.PI / 180.0, ux = Math.Cos(a), uy = Math.Sin(a), nx = -uy, ny = ux;
        var w = new ParedeCena("W", C.X - ux * Comp / 2, C.Y - uy * Comp / 2, C.X + ux * Comp / 2, C.Y + uy * Comp / 2, esp, 0, 2.8);
        double cx = C.X + lado * nx * (esp / 2 + 0.005), cy = C.Y + lado * ny * (esp / 2 + 0.005);   // clique na face
        var ap = new List<AparelhoCena> { new("t1", "Chuveiro 01", "Chuveiro", cx, cy, 0, 1.10, lado * nx, lado * ny, 0.7) };
        var origem = new OrigemCena("Caixa", C.X + lado * nx * 1.5 - ux * 1.4, C.Y + lado * ny * 1.5 - uy * 1.4, 0.5, -lado * nx, -lado * ny);
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { w }, new List<ObstaculoCena>(), 0, 2.7, origem));
        var pts = plano.Segmentos.First(s => s.AparelhoId == "t1").Pontos;

        double D(Ponto3 p) => lado * ((p.X - C.X) * nx + (p.Y - C.Y) * ny);   // distância ao eixo, + no lado do clique
        var ponta = pts[0]; var pe = pts[1]; var desce = pts[2];

        // 1) perna horizontal da ponta (junto ao aparelho) ≥ 10 cm, na cota do ponto, perpendicular à parede
        Assert.Equal(ponta.Z, pe.Z, 6);
        Assert.True(ComprimentoMinimoTrecho.Comprimento(ponta, pe) >= ComprimentoMinimoTrecho.MinimoPontaAparelhoM - 1e-6, "perna da ponta < 10 cm");
        Assert.Equal(0.0, (pe.X - ponta.X) * ux + (pe.Y - ponta.Y) * uy, 6);
        // 2) a ponta fica FORA da parede (além da face clicada) e o pé da prumada DENTRO dela, no lado do clique: o joelho muda a direção para fora
        Assert.True(D(ponta) > esp / 2, $"ponta não saiu da parede (dist. {D(ponta):F3})");
        Assert.InRange(D(pe), -1e-6, esp / 2 + 1e-6);
        // 3) do pé a prumada desce na vertical (segundo joelho)
        Assert.Equal(pe.X, desce.X, 6); Assert.Equal(pe.Y, desce.Y, 6); Assert.NotEqual(pe.Z, desce.Z);
    }
}
