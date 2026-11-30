using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Etapa 9: a IA decide só ids (parede, grupos); coordenadas são rejeitadas.</summary>
public class DecisoesIaTests
{
    private static CenaHidraulica Cena() => new(
        new List<AparelhoCena> { new("1", "Lavatório", "Lavatório", 3.0, 0.5, 0, 0.6, 0, 1), new("2", "Chuveiro", "Chuveiro", 3.0, 3.5, 0, 1.1, 0, -1) },
        new List<ParedeCena> { new("S", 0, 0, 6, 0, 0.15, 0, 2.8), new("N", 0, 4, 6, 4, 0.15, 0, 2.8) },
        new List<ObstaculoCena>(), 0.0, 2.7, null);

    [Fact]
    public void Aceita_Decisoes_Validas()
    {
        var d = InterpretadorDecisoes.Interpretar("{\"grupos\":[{\"nome\":\"B\",\"aparelhoIds\":[\"1\",\"2\"]}],\"parede\":{\"1\":\"S\"},\"avisos\":[\"ok\"]}", Cena());
        Assert.Single(d.Grupos);
        Assert.Equal("S", d.ParedePorAparelho["1"]);
        Assert.Contains(d.Avisos, a => a.Contains("ok"));
    }

    [Theory]
    [InlineData("{\"segments\":[]}")]
    [InlineData("{\"parede\":{},\"grupos\":[{\"nome\":\"x\",\"aparelhoIds\":[\"1\"],\"waypointsMeters\":[]}]}")]
    [InlineData("{\"avisos\":[],\"x\":1.0}")]
    public void Rejeita_Geometria(string json)
        => Assert.Throws<InvalidOperationException>(() => InterpretadorDecisoes.Interpretar(json, Cena()));

    [Fact]
    public void Descarta_Ids_Desconhecidos_Com_Aviso()
    {
        var d = InterpretadorDecisoes.Interpretar("{\"parede\":{\"1\":\"Z\",\"9\":\"S\"}}", Cena());
        Assert.Empty(d.ParedePorAparelho);
        Assert.Equal(2, d.Avisos.Count);
    }

    [Fact]
    public void Json_Invalido_Gera_Erro_Claro()
        => Assert.Throws<InvalidOperationException>(() => InterpretadorDecisoes.Interpretar("{nao", Cena()));

    [Fact]
    public void Resumo_Para_Ia_Nao_Tem_Coordenadas_Dos_Aparelhos_Nem_Das_Paredes()
    {
        string r = InterpretadorDecisoes.ResumoParaIa(Cena());
        Assert.Contains("S:", r);
        Assert.DoesNotContain("3.00, 0.50", r);
        Assert.DoesNotContain("X1", r);
    }

    [Fact]
    public void Parede_Sugerida_Muda_O_Snapping_Do_Gerador()
    {
        // aparelho no canto: a parede sul (mais longa) ganha o empate; a IA escolhe a oeste
        var cena = new CenaHidraulica(
            new List<AparelhoCena> { new("1", "Lav", "Lavatório", 0.5, 0.5, 0, 0.6, 0, 1) },
            new List<ParedeCena> { new("S", 0, 0, 6, 0, 0.15, 0, 2.8), new("O", 0, 0, 0, 4, 0.15, 0, 2.8) },
            new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("R", 5.0, 3.0, 0.6, -1, 0));
        var sem = GeradorTracadoAguaFria.Gerar(cena, new OpcoesTracadoAF());
        var com = GeradorTracadoAguaFria.Gerar(cena, new OpcoesTracadoAF { ParedePorAparelho = new Dictionary<string, string> { ["1"] = "O" } });
        bool Tem(PlanoDeTracado pl, double x, double y) => pl.Segmentos.SelectMany(q => q.Pontos).Any(pt => Math.Abs(pt.X - x) < 0.01 && Math.Abs(pt.Y - y) < 0.01);
        // o pé da prumada vai para a parede escolhida: sul → (0,5; 0) ; oeste (sugerida) → (0; 0,5)
        Assert.True(Tem(sem, 0.5, 0.0));
        Assert.False(Tem(sem, 0.0, 0.5));
        Assert.True(Tem(com, 0.0, 0.5));
        Assert.False(Tem(com, 0.5, 0.0));
    }

    [Fact]
    public void Configuracao_Nao_Grava_Chave_Em_Texto_Puro_E_Usa_Modelo_Novo()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "bahr_" + Guid.NewGuid().ToString("N") + ".json");
        BahrHidroApiSettingsStore.CaminhoOverride = tmp;
        try
        {
            BahrHidroApiSettingsStore.Save("sk-ant-segredo", "");
            string conteudo = File.ReadAllText(tmp);
            Assert.DoesNotContain("sk-ant-segredo", conteudo);
            Assert.Contains(BahrHidroApiSettingsStore.ModeloPadrao, conteudo);
            Assert.DoesNotContain("20250514", BahrHidroApiSettingsStore.ModeloPadrao);
        }
        finally { BahrHidroApiSettingsStore.CaminhoOverride = null; if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
