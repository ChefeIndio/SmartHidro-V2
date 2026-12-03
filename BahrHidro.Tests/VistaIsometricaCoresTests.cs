using BahrHidro.Core.Classification;
using BahrHidro.Core.Detailing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Vista 3D isométrica: perfil (não aramado, nível fino, rede preenchida) e cores — azul para água fria, vermelho para água quente.</summary>
public class VistaIsometricaCoresTests
{
    // ---------- perfil da vista
    [Fact]
    public void Perfil_Padrao_Nao_E_Aramado_E_Usa_Detalhe_Fino_Com_Rede_Preenchida()
    {
        var p = PerfilVistaIsometrica.Padrao;
        Assert.Equal(EstiloVisualVista.SombreadoComArestas, p.Estilo);
        Assert.Equal(NivelDetalheVista.Fino, p.Detalhe);
        Assert.True(p.PreencherRedeComCorSolida);
        Assert.False(p.ParecerAramado);
    }

    [Theory]
    [InlineData(EstiloVisualVista.Aramado, true, true)]
    [InlineData(EstiloVisualVista.LinhasOcultas, false, true)]    // HLR só com cor de linha: o problema relatado
    [InlineData(EstiloVisualVista.LinhasOcultas, true, false)]
    [InlineData(EstiloVisualVista.Sombreado, false, false)]
    [InlineData(EstiloVisualVista.SombreadoComArestas, false, false)]
    public void Parecer_Aramado_Detecta_Estilos_Sem_Volume(EstiloVisualVista estilo, bool preenche, bool aramado)
        => Assert.Equal(aramado, new PerfilVistaIsometrica(estilo, NivelDetalheVista.Fino, preenche, 65).ParecerAramado);

    [Fact]
    public void Contexto_Fica_Translucido_Para_A_Rede_Se_Destacar()
        => Assert.InRange(PerfilVistaIsometrica.Padrao.TransparenciaContextoPercent, 50, 90);

    // ---------- cores frio × quente
    [Theory]
    [InlineData("Água Fria")]
    [InlineData("Domestic Cold Water")]
    [InlineData("Água Fria Residencial")]
    public void Agua_Fria_E_Azul(string nome)
    {
        var c = CoresRedeVista.Resolver(nome);
        Assert.Equal("AF", c.Sigla);
        Assert.True(CoresRedeVista.PredominaAzul(c), $"({c.R}, {c.G}, {c.B}) não é azul");
    }

    [Theory]
    [InlineData("Água Quente")]
    [InlineData("Domestic Hot Water")]
    [InlineData("Água Quente Aquecedor")]
    public void Agua_Quente_E_Vermelha(string nome)
    {
        var c = CoresRedeVista.Resolver(nome);
        Assert.Equal("AQ", c.Sigla);
        Assert.True(CoresRedeVista.PredominaVermelho(c), $"({c.R}, {c.G}, {c.B}) não é vermelho");
    }

    [Fact]
    public void Por_Disciplina_Frio_Azul_E_Quente_Vermelho_E_Sao_Distintos()
    {
        var frio = CoresRedeVista.Resolver(DisciplinaHidraulica.AguaFria);
        var quente = CoresRedeVista.Resolver(DisciplinaHidraulica.AguaQuente);
        Assert.True(CoresRedeVista.PredominaAzul(frio));
        Assert.True(CoresRedeVista.PredominaVermelho(quente));
        Assert.NotEqual((frio.R, frio.G, frio.B), (quente.R, quente.G, quente.B));
    }

    [Fact]
    public void Disciplina_Indefinida_Cai_Em_Agua_Fria_Azul()   // comportamento documentado
        => Assert.True(CoresRedeVista.PredominaAzul(CoresRedeVista.Resolver(DisciplinaHidraulica.Indefinida)));

    [Fact]
    public void Nenhum_Outro_Sistema_Usa_Azul_Nem_Vermelho_De_Frio_E_Quente()
    {
        var frio = CoresRedeVista.Resolver(DisciplinaHidraulica.AguaFria);
        var quente = CoresRedeVista.Resolver(DisciplinaHidraulica.AguaQuente);
        foreach (var d in new[] { DisciplinaHidraulica.Esgoto, DisciplinaHidraulica.Ventilacao, DisciplinaHidraulica.Pluvial })
        {
            var c = CoresRedeVista.Resolver(d);
            Assert.NotEqual((frio.R, frio.G, frio.B), (c.R, c.G, c.B));
            Assert.NotEqual((quente.R, quente.G, quente.B), (c.R, c.G, c.B));
        }
        Assert.False(CoresRedeVista.PredominaVermelho(CoresRedeVista.Resolver(DisciplinaHidraulica.Esgoto)));
    }

    [Fact]
    public void Descarga_Exclusiva_Continua_Distinta_Da_Agua_Fria()
    {
        var de = CoresRedeVista.Resolver("Descarga Exclusiva VD-01");
        Assert.Equal("DE", de.Sigla);
        Assert.NotEqual("AF", de.Sigla);
    }

    [Theory]
    [InlineData(DisciplinaHidraulica.AguaFria)]
    [InlineData(DisciplinaHidraulica.AguaQuente)]
    public void Linha_Da_Rede_Tem_Espessura_Visivel(DisciplinaHidraulica d)
        => Assert.True(CoresRedeVista.Resolver(d).LineWeight >= 4);
}
