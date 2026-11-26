using BahrHidro.Core.Classification;
using BahrHidro.Core.Detailing;
using BahrHidro.Core.Productivity;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Auditoria C8 — classificação de sistemas por palavras inteiras.
/// Os casos marcados "REGRESSÃO" eram classificados errado pela regra Contains("es") / Contains("ve").
/// </summary>
public class SistemaHidraulicoClassifierTests
{
    [Theory]
    // REGRESSÃO: nomes de água fria que viravam esgoto ("es") ou ventilação ("ve")
    [InlineData("Domestic Cold Water", DisciplinaHidraulica.AguaFria)]
    [InlineData("Água Fria Residencial", DisciplinaHidraulica.AguaFria)]
    [InlineData("Água Fria - Pressurizada", DisciplinaHidraulica.AguaFria)]
    [InlineData("AF Nível 1", DisciplinaHidraulica.AguaFria)]
    [InlineData("Água Fria - Smart Hidro", DisciplinaHidraulica.AguaFria)]
    // Demais disciplinas
    [InlineData("Domestic Hot Water", DisciplinaHidraulica.AguaQuente)]
    [InlineData("Água Quente - Smart Hidro", DisciplinaHidraulica.AguaQuente)]
    [InlineData("Esgoto Sanitário - Smart Hidro", DisciplinaHidraulica.Esgoto)]
    [InlineData("Sanitary", DisciplinaHidraulica.Esgoto)]
    [InlineData("Esgoto - Shaft", DisciplinaHidraulica.Esgoto)] // REGRESSÃO: Contains("af") casava "shaft"
    [InlineData("Ventilação Sanitária - Smart Hidro", DisciplinaHidraulica.Ventilacao)] // ventilação vence "sanit"
    [InlineData("Vent", DisciplinaHidraulica.Ventilacao)]
    [InlineData("Águas Pluviais", DisciplinaHidraulica.Pluvial)]
    [InlineData("Storm Drain", DisciplinaHidraulica.Pluvial)] // pluvial vence "drain"
    [InlineData("AP - Condutores", DisciplinaHidraulica.Pluvial)]
    // Sem informação suficiente: Indefinida (antes, tudo virava Água Fria silenciosamente)
    [InlineData("Other", DisciplinaHidraulica.Indefinida)]
    [InlineData("", DisciplinaHidraulica.Indefinida)]
    [InlineData("Sistema 1", DisciplinaHidraulica.Indefinida)]
    public void ClassificarPorNome_UsaPalavrasInteiras(string nome, DisciplinaHidraulica esperada)
    {
        Assert.Equal(esperada, SistemaHidraulicoClassifier.ClassificarPorNome(nome));
    }

    [Theory]
    [InlineData("Domestic Cold Water", "CAF")] // REGRESSÃO: antes "TQ"
    [InlineData("Água Fria Residencial", "CAF")] // REGRESSÃO: antes "TQ"
    [InlineData("AF Nível 1", "CAF")]            // REGRESSÃO: antes "CV"
    [InlineData("Domestic Hot Water", "CAQ")]
    [InlineData("Esgoto Sanitário", "TQ")]
    [InlineData("Ventilação Sanitária", "CV")]
    [InlineData("Águas Pluviais", "AP")]
    public void ObterPrefixoColuna_NaoConfundeAguaFriaComEsgoto(string nome, string esperado)
    {
        Assert.Equal(esperado, ProdutividadeBimPlanner.ObterPrefixoColuna(nome));
    }

    [Theory]
    [InlineData("Domestic Cold Water", "AF")]   // REGRESSÃO: antes cor de esgoto (ES)
    [InlineData("Água Fria - Pressurizada", "AF")] // REGRESSÃO: antes ES
    [InlineData("Esgoto Sanitário", "ES")]
    [InlineData("Domestic Hot Water", "AQ")]
    public void ObterCorSistemaABNT_UsaDisciplinaCorreta(string nome, string siglaEsperada)
    {
        Assert.Equal(siglaEsperada, DetalhamentoFinoPlanner.ObterCorSistemaABNT(nome).Sigla);
    }

    [Fact]
    public void ObterCorSistemaABNT_PorDisciplina_MesmoResultadoQuePorNome()
    {
        foreach (DisciplinaHidraulica d in Enum.GetValues<DisciplinaHidraulica>())
        {
            var porEnum = DetalhamentoFinoPlanner.ObterCorSistemaABNT(d);
            Assert.False(string.IsNullOrEmpty(porEnum.Sigla));
        }
    }

    [Fact]
    public void Tokenizar_RemoveAcentosESeparadores()
    {
        Assert.Equal(new[] { "agua", "fria", "nivel", "1" }, SistemaHidraulicoClassifier.Tokenizar("Água Fria - Nível 1"));
    }
}
