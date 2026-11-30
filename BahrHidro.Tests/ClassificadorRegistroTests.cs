using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

public class ClassificadorRegistroTests
{
    [Theory]
    [InlineData("Gerpex LBP", "Under plaster valve with handwheel")]
    [InlineData("Gerpex LBP - Under plaster valve with handwheel", "DN25")]
    [InlineData("Registro de Gaveta", "25 mm")]
    [InlineData("Válvula de esfera", "32")]
    [InlineData("Gate valve", "DN40")]
    public void Reconhece_Registros_De_Bloqueio(string familia, string tipo)
        => Assert.True(ClassificadorRegistro.Pontuacao(familia, tipo, false) >= 0);

    [Theory]
    [InlineData("Válvula de descarga", "Hydra")]
    [InlineData("Válvula de retenção", "25")]
    [InlineData("Torneira de boia", "1/2")]
    [InlineData("Registro de pressão", "25")]
    public void Nao_Usa_Como_Gaveta_O_Que_Nao_E_Bloqueio(string familia, string tipo)
        => Assert.Equal(-1, ClassificadorRegistro.Pontuacao(familia, tipo, false));

    [Fact]
    public void Gaveta_Vence_Embutido_Que_Vence_Esfera()
    {
        int gaveta = ClassificadorRegistro.Pontuacao("Registro de gaveta", "", false);
        int embutido = ClassificadorRegistro.Pontuacao("Gerpex LBP", "Under plaster valve with handwheel", false);
        int esfera = ClassificadorRegistro.Pontuacao("Válvula de esfera", "", false);
        Assert.True(gaveta > embutido && embutido > esfera);
    }

    [Fact]
    public void Registro_De_Pressao_Prefere_O_De_Pressao_Mas_Aceita_O_Embutido()
    {
        Assert.True(ClassificadorRegistro.Pontuacao("Registro de pressão", "", true) > ClassificadorRegistro.Pontuacao("Gerpex LBP", "Under plaster valve with handwheel", true));
        Assert.True(ClassificadorRegistro.Pontuacao("Gerpex LBP", "Under plaster valve with handwheel", true) > 0);
    }
}
