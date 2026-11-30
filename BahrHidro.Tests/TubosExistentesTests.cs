using BahrHidro.Core.Catalog;
using Xunit;

namespace BahrHidro.Tests;

public class TubosExistentesTests
{
    private static PipeTypeExistenteDto T(long id, string nome, bool pronto = true, string familia = "Pipe Types", string desc = "")
        => new(id, nome, familia, desc, pronto);

    [Fact]
    public void Lista_Todos_Os_Tipos_Validos_Incluindo_Amanco_E_Nomes_Customizados()
    {
        var r = TubosExistentesMapper.Mapear(new[]
        {
            T(1, "Default"), T(2, "Amanco PVC Soldável"), T(3, "Tubo Água Fria obra 12"), T(4, "Tigre Esgoto Série Normal"), T(5, "  ")
        });
        Assert.Equal(3, r.Count);
        Assert.Contains(r, x => x.Id == 2 && x.Fabricante == "Amanco" && x.Material == "PVC" && x.Sistema == "Água Fria");
        Assert.Contains(r, x => x.Id == 3 && x.Fabricante == "");                      // nome customizado continua listado
        Assert.Contains(r, x => x.Id == 4 && x.Sistema == "Esgoto");
        Assert.DoesNotContain(r, x => x.Nome == "Default");
    }

    [Fact]
    public void Default_Fica_Se_For_O_Unico_Tipo()
    {
        var r = TubosExistentesMapper.Mapear(new[] { T(1, "Default") });
        Assert.Single(r);
    }

    [Fact]
    public void Prontos_E_De_Fabricante_Conhecido_Vem_Primeiro()
    {
        var r = TubosExistentesMapper.Mapear(new[] { T(1, "Zeta", pronto: false), T(2, "Beta"), T(3, "Amanco CPVC Água Quente") });
        Assert.Equal(3, r[0].Id);
        Assert.Equal(2, r[1].Id);
        Assert.False(r[2].Pronto);
    }

    [Fact]
    public void Descricao_E_Familia_Tambem_Identificam_O_Fabricante()
    {
        var r = TubosExistentesMapper.Mapear(new[] { T(1, "Tubo 25", familia: "Linha Amanco", desc: "PPR | 20-110") });
        Assert.Equal("Amanco", r[0].Fabricante);
        Assert.Equal("PPR", r[0].Material);
        Assert.Equal("Água Quente", r[0].Sistema);
    }

    [Fact]
    public void Ids_Duplicados_Sao_Unificados_E_Exibicao_Indica_Situacao()
    {
        var r = TubosExistentesMapper.Mapear(new[] { T(7, "Amanco PVC", pronto: false), T(7, "Amanco PVC") });
        var x = Assert.Single(r);
        Assert.Contains("incompleto", x.Exibicao);
        Assert.Contains("joelho", x.Situacao);
    }
}
