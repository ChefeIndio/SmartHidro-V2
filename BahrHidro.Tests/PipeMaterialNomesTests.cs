using BahrHidro.Core.Catalog;
using Xunit;

namespace BahrHidro.Tests;

public class PipeMaterialNomesTests
{
    [Fact]
    public void TodoMaterialDoCatalogoTemNomeDeExibicao()
    {
        // O combo de material ficava em branco; todo valor do enum precisa de um texto legível
        foreach (PipeMaterial m in Enum.GetValues<PipeMaterial>())
            Assert.False(string.IsNullOrWhiteSpace(PipeMaterialNomes.Descricao(m)), $"{m} sem nome de exibição");
    }

    [Theory]
    [InlineData(PipeMaterial.PvcSoldavel, "PVC Soldável")]
    [InlineData(PipeMaterial.PvcRoscavel, "PVC Roscável")]
    [InlineData(PipeMaterial.Ppr, "PPR")]
    public void NomesDosMateriaisConhecidos(PipeMaterial material, string esperado) =>
        Assert.Equal(esperado, PipeMaterialNomes.Descricao(material));
}
