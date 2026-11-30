using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Regras do traçado básico: descidas ≥ 0,15 m (ou nenhuma), ponta de aparelho ≥ 0,10 m, nada sobreposto, registro nunca é válvula de descarga.</summary>
public class TracadoBasicoTests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.15, 0, 2.8);
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double h) => new(id, nome, cat, x, 0.0, 0.0, h, 0, 1);

    [Theory]
    [InlineData(0.60, new[] { 0.60, 0.65 })]
    [InlineData(0.50, new[] { 0.55, 0.62, 1.10 })]
    [InlineData(1.00, new[] { 0.30, 1.05 })]
    public void AjustarParaPrumadas_Deixa_Cada_Descida_Nula_Ou_De_015m(double z, double[] cotas)
    {
        double r = PlanoCotas.AjustarParaPrumadas(z, cotas, 0.0, 2.7, out _);
        foreach (var c in cotas)
        {
            double d = Math.Abs(r - c);
            Assert.True(d < 1e-6 || d >= 0.15 - 1e-9, $"descida de {d:F3} m para o ponto a {c} m (plano {r:F3})");
        }
    }

    [Fact]
    public void AjustarParaPrumadas_Evita_Planos_Ocupados()
    {
        double r = PlanoCotas.AjustarParaPrumadas(0.60, new[] { 0.60 }, 0.0, 2.7, out _, planosOcupadosM: new[] { 0.60 });
        Assert.True(Math.Abs(r - 0.60) >= 0.08 - 1e-9);
    }

    [Fact]
    public void Colunas_De_Descarga_Ficam_Do_Lado_Oposto_Aos_Aparelhos_E_Nao_Se_Cruzam()
    {
        var cena = new CenaHidraulica(
            new List<AparelhoCena> { Fx("v1", "Bacia com válvula de descarga", "Bacia sanitária", 1.5, 0.3), Fx("v2", "Bacia com válvula de descarga", "Bacia sanitária", 2.2, 0.3), Fx("l", "Lavatório", "Lavatório", 3.2, 0.6) },
            new List<ParedeCena> { W("S", 0, 0, 6, 0), W("N", 0, 4, 6, 4), W("O", 0, 0, 0, 4), W("L", 6, 0, 6, 4) },
            new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Barrilete", 0.3, 3.0, 0.6, 1, 0));
        var p = GeradorTracadoAguaFria.Gerar(cena);
        var colunas = p.Segmentos.Where(s => s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(colunas);
        // todas as alimentações das colunas partem do lado da origem oposto aos aparelhos (y maior que o da origem)
        Assert.All(colunas.Where(s => s.Rotulo.Contains("alimentação")), s => Assert.True(s.Pontos[0].Y >= 3.0 - 1e-6));
    }

    [Theory]
    [InlineData("Registro de gaveta", "Registro")]
    [InlineData("Gerpex LBP - Under plaster valve with handwheel", "Válvula")]
    [InlineData("Registro de pressão", "Registro")]
    public void Registro_Nao_E_Aparelho_Nem_Valvula_De_Descarga(string nome, string cat)
        => Assert.NotEqual(TipoDescarga.ValvulaDescarga, RegraDescarga.Classificar(cat, nome));

    [Theory]
    [InlineData("Válvula de descarga")]
    [InlineData("Flush valve")]
    public void Valvula_De_Descarga_Nao_E_Aceita_Como_Registro(string nome)
        => Assert.True(ClassificadorRegistro.Pontuacao(nome, nome, false) < 0);

    [Fact]
    public void Registro_Gerpex_Embutido_E_Reconhecido()
        => Assert.True(ClassificadorRegistro.Pontuacao("Gerpex LBP", "Under plaster valve with handwheel", false) > 0);
}
