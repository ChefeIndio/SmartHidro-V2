using BahrHidro.Core.Classification;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Tipo de tubo "só Default", famílias carregadas depois, e joelho/tê em Ø 25 mm (regras puras do Core; a sonda do Revit é verificada no checklist).</summary>
public class PlanejadorTipoTuboTests
{
    private static ConexaoTemplate C(long id, string fam, string tipo = "Padrão", ClasseConexao c = ClasseConexao.Desconhecida) => new(id, fam, tipo, c);
    private static TipoTuboTemplate T(long id, string n, bool pronto) => new(id, n, pronto);
    private static readonly TipoSistemaTemplate Sis = new(1, "Água Fria", DisciplinaHidraulica.AguaFria);

    [Theory]
    [InlineData("Joelho 90 PVC Soldável", ClasseConexao.Joelho)]
    [InlineData("Cotovelo 90", ClasseConexao.Joelho)]
    [InlineData("Elbow - Generic", ClasseConexao.Joelho)]
    [InlineData("Codo PVC", ClasseConexao.Joelho)]
    [InlineData("Tê PVC Soldável", ClasseConexao.Te)]
    [InlineData("Tee - Generic", ClasseConexao.Te)]
    [InlineData("Derivação Y", ClasseConexao.Te)]
    [InlineData("Redução 32x25", ClasseConexao.Reducao)]
    [InlineData("Luva de correr", ClasseConexao.Uniao)]
    [InlineData("Tampão 25", ClasseConexao.Tampao)]
    [InlineData("Registro de gaveta", ClasseConexao.Desconhecida)]
    [InlineData("Teto", ClasseConexao.Desconhecida)]   // "te" só casa como palavra inteira
    public void Classifica_Peca_Pelo_Nome_Em_PT_EN_ES(string nome, ClasseConexao esperado)
        => Assert.Equal(esperado, PlanejadorTipoTubo.ClassePorNome(nome, null));

    [Fact]
    public void Part_Type_Da_Familia_Tem_Prioridade_Sobre_O_Nome()
        => Assert.Equal(ClasseConexao.Te, PlanejadorTipoTubo.ClasseEfetiva(C(1, "Joelho enganoso", "x", ClasseConexao.Te)));

    [Fact]
    public void Candidatas_So_Do_Grupo_Pedido_Citando_O_Diametro_Primeiro_E_Aninhada_Por_Ultimo()
    {
        var lista = new[]
        {
            C(1, "Joelho 90 aninhada"), C(2, "Joelho 90 DN 32"), C(3, "Joelho 90 Ø25"), C(4, "Tê 25"), C(5, "Joelho 90 125"), C(6, "Registro 25")
        };
        var j = PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Joelho, 25).Select(c => c.Id).ToList();
        Assert.Equal(new long[] { 3, 2, 5, 1 }, j);           // 25 isolado primeiro; "125" não conta como 25; aninhada por último
        Assert.Equal(new long[] { 4 }, PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Juncao, 25).Select(c => c.Id));
    }

    [Fact]
    public void Candidatas_Com_Entrada_Nula_Duplicada_Ou_Vazia_Nao_Quebra()
    {
        Assert.Empty(PlanejadorTipoTubo.Candidatas(null, GrupoConexao.Joelho, 25));
        Assert.Empty(PlanejadorTipoTubo.Candidatas(new List<ConexaoTemplate>(), GrupoConexao.Juncao, 0));
        Assert.Single(PlanejadorTipoTubo.Candidatas(new[] { C(1, "Joelho"), C(1, "Joelho") }, GrupoConexao.Joelho, -5));
    }

    [Theory]
    [InlineData("25", 25, true), InlineData("DN 25", 25, true), InlineData("Ø25", 25, true), InlineData("25mm", 25, true)]
    [InlineData("125", 25, false), InlineData("250", 25, false), InlineData("2,5", 25, false), InlineData("", 25, false), InlineData("25", 0, false)]
    public void Cita_Diametro_So_Como_Numero_Isolado(string nome, double dn, bool esperado)
        => Assert.Equal(esperado, PlanejadorTipoTubo.CitaDiametro(nome, dn));

    [Fact]
    public void Nome_Unico_Nao_Repete_Nem_Pisa_Em_Nome_Existente()
    {
        Assert.Equal("PVC - Smart Hidro", PlanejadorTipoTubo.NomeUnico(null, new string?[] { "Default" }));
        Assert.Equal("PVC - Smart Hidro (2)", PlanejadorTipoTubo.NomeUnico("", new string?[] { "pvc - smart hidro", null }));
        Assert.Equal("PVC - Smart Hidro (3)", PlanejadorTipoTubo.NomeUnico(null, new string?[] { "PVC - Smart Hidro", "PVC - Smart Hidro (2)" }));
    }

    [Fact]
    public void Mensagem_Sem_Familias_Manda_Carregar_E_Sem_Diametro_Manda_Trocar()
    {
        var m1 = PlanejadorTipoTubo.MensagemSemConexao("Default", 25, new List<ConexaoTemplate>(), false, false, "Tê: failed to insert tee");
        Assert.Contains("0 família(s) de joelho", m1); Assert.Contains("Carregar famílias", m1); Assert.Contains("failed to insert tee", m1);
        var m2 = PlanejadorTipoTubo.MensagemSemConexao("X", 25, new[] { C(1, "Joelho 90"), C(2, "Tê") }, true, false, null);
        Assert.Contains("não tem tê", m2); Assert.DoesNotContain("não tem joelho", m2); Assert.Contains("não atendem", m2);
    }

    // ---------- ciclo "só Default → carrega famílias → tipo criado → lista atualizada"
    [Fact]
    public void So_Default_No_Projeto_Da_Erro_Acionavel_E_Nunca_Cria_Tipo_Generico()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, 1, new[] { T(1, "Default", false) }, new[] { Sis });
        Assert.False(r.Ok); Assert.False(r.DuplicarBase);
        Assert.Contains("Carregar famílias", r.Erro); Assert.Contains("não cria tipo genérico", r.Erro);
    }

    [Fact]
    public void Depois_Do_Tipo_Da_Familia_Criado_O_Resolvedor_Usa_Ele()
    {
        var tipos = new[] { T(1, "Default", false), T(2, "Amanco PVC Soldável", true) };
        foreach (long pedido in new long[] { 1, 2 })   // usuário ainda com "Default" selecionado, ou já com o novo
        {
            var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, pedido, 1, tipos, new[] { Sis });
            Assert.Equal(2, r.TipoTuboId); Assert.False(r.DuplicarBase); Assert.False(r.PrepararTipoTubo);
        }
    }

    [Fact]
    public void Tipo_Proprio_Sem_Preferencias_E_Preparado_No_Lugar_Sem_Duplicar()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 7, 1, new[] { T(1, "Default", false), T(7, "PVC Soldável", false) }, new[] { Sis });
        Assert.Equal(7, r.TipoTuboId); Assert.True(r.PrepararTipoTubo); Assert.False(r.DuplicarBase);
    }

    [Fact]
    public void Lista_Sem_Nenhum_Tipo_Continua_Dando_Erro_Claro()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, 1, new List<TipoTuboTemplate>(), new[] { Sis });
        Assert.False(r.Ok); Assert.Contains("PipeType", r.Erro);
    }

    // ---------- família indicada pelo usuário
    private static ConexaoTemplate F(long id, long fam, string nome, ClasseConexao c) => new(id, nome, "Ø25", c, fam);

    [Fact]
    public void Familia_Indicada_Vem_Antes_Mesmo_Quando_A_Outra_Cita_O_Diametro()
    {
        var lista = new[] { F(1, 10, "Joelho 90 Ø25 Genérico", ClasseConexao.Joelho), F(2, 20, "Amanco Joelho 90", ClasseConexao.Joelho) };
        var indic = new HashSet<long> { 20 };
        Assert.Equal(new long[] { 2, 1 }, PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Joelho, 25, indic).Select(c => c.Id));
        Assert.Equal(new long[] { 2 }, PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Joelho, 25, indic, somenteIndicadas: true).Select(c => c.Id));
    }

    [Fact]
    public void Somente_Indicadas_Sem_Peca_Do_Grupo_Nao_Esvazia_A_Lista()
    {
        // indicou só uma família de joelho; para tê continua valendo qualquer família carregada
        var lista = new[] { F(1, 10, "Joelho 90", ClasseConexao.Joelho), F(2, 20, "Tê genérico", ClasseConexao.Te) };
        var indic = new HashSet<long> { 10 };
        Assert.False(PlanejadorTipoTubo.TemIndicadas(lista, GrupoConexao.Juncao, indic));
        Assert.True(PlanejadorTipoTubo.TemIndicadas(lista, GrupoConexao.Joelho, indic));
        Assert.Single(PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Juncao, 25, indic, true));
        Assert.False(PlanejadorTipoTubo.TemIndicadas(lista, GrupoConexao.Joelho, null));
        Assert.False(PlanejadorTipoTubo.TemIndicadas(lista, GrupoConexao.Joelho, new HashSet<long>()));
    }

    [Fact]
    public void Familia_Amanco_Sem_Peca_No_Diametro_E_Nomeada_Na_Mensagem()
    {
        var m = PlanejadorTipoTubo.MensagemFamiliaSemPeca("Amanco PVC", 25, "tê", new string?[] { "Amanco Tê Soldável : DN 32", "Amanco Tê Soldável : DN 32", null }, "Tê: failed to insert tee");
        Assert.Contains("Amanco Tê Soldável", m); Assert.Contains("Ø 25 mm", m); Assert.Contains("tê", m);
        Assert.Contains("Amanco PVC", m); Assert.Contains("não trocou", m); Assert.Contains("failed to insert tee", m);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(m, "Amanco Tê Soldável : DN 32").Count);   // sem repetição
        Assert.Contains("(nenhuma)", PlanejadorTipoTubo.MensagemFamiliaSemPeca("X", 40, "joelho", null!, null));
    }

    [Fact]
    public void Usuario_Escolheu_Tipo_Amanco_Mesmo_Sem_Pronto_E_Ha_Outro_Pronto_O_Amanco_Vence()
    {
        var tipos = new[] { T(1, "Default", false), T(2, "PVC Genérico", true), T(3, "Amanco PVC Soldável", false) };
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 3, 1, tipos, new[] { Sis });
        Assert.Equal(3, r.TipoTuboId); Assert.True(r.PrepararTipoTubo);
    }

    [Fact]
    public void Usuario_Escolheu_Tipo_Pronto_Ele_E_Usado_Sem_Preparo_E_Sem_Aviso()
    {
        var tipos = new[] { T(1, "Default", false), T(2, "PVC Genérico", true), T(3, "Amanco PVC Soldável", true) };
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 3, 1, tipos, new[] { Sis });
        Assert.Equal(3, r.TipoTuboId); Assert.False(r.PrepararTipoTubo); Assert.Empty(r.Avisos);
    }

    [Fact]
    public void Default_Selecionado_Com_Tipo_Smart_Hidro_Ja_Criado_Usa_O_Smart_Hidro()
    {
        var tipos = new[] { T(1, "Default", false), T(2, "PVC Genérico", true), T(9, "PVC - Smart Hidro", true) };
        Assert.Equal(9, ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, 1, tipos, new[] { Sis }).TipoTuboId);
    }

    // ---------- regras de arquitetura: ZNãoUsar, Roscável × Soldável, nome real da família
    [Theory]
    [InlineData("ZNãoUsar Joelho 90", true)]
    [InlineData("Z Nao Usar - Tê", true)]
    [InlineData("zNaoUsar", true)]
    [InlineData("Do Not Use Elbow", true)]
    [InlineData("Amanco Joelho 90 Soldável", false)]
    [InlineData("Usar sempre", false)]
    [InlineData("", false)]
    public void Familias_Marcadas_Para_Nao_Uso_Sao_Bloqueadas(string nome, bool esperado)
        => Assert.Equal(esperado, PlanejadorTipoTubo.Bloqueada(nome));

    [Theory]
    [InlineData("Amanco PVC Soldável", "Joelho 90 Roscável", false)]
    [InlineData("Amanco PVC Roscável", "Tê Soldável", false)]
    [InlineData("Amanco PVC Soldável", "Joelho 90 Soldável", true)]
    [InlineData("Tubo PVC", "Joelho Roscável", true)]            // tipo sem linha no nome: não dá para afirmar conflito
    [InlineData("PVC Soldável", "Joelho 90", true)]              // peça sem linha no nome
    [InlineData("PVC Soldável", "Joelho BSP", false)]
    [InlineData("PVC Soldável", "Joelho NPT", false)]
    [InlineData("Esgoto JEI", "Joelho Junta Elástica", true)]
    public void Nunca_Mistura_Linha_Roscavel_Com_Soldavel(string tubo, string conexao, bool esperado)
        => Assert.Equal(esperado, PlanejadorTipoTubo.LinhasCompativeis(tubo, conexao));

    [Fact]
    public void Candidatas_Excluem_ZNaoUsar_E_Linha_Incompativel_Mesmo_Sendo_Indicadas()
    {
        var lista = new[]
        {
            F(1, 10, "ZNãoUsar Joelho 90 Soldável", ClasseConexao.Joelho), F(2, 10, "Joelho 90 Roscável", ClasseConexao.Joelho), F(3, 10, "Joelho 90 Soldável", ClasseConexao.Joelho)
        };
        var indic = new HashSet<long> { 10 };
        Assert.Equal(new long[] { 3 }, PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Joelho, 25, indic, true, "Amanco PVC Soldável").Select(c => c.Id));
        Assert.DoesNotContain(1, PlanejadorTipoTubo.Candidatas(lista, GrupoConexao.Joelho, 25).Select(c => (int)c.Id));
        Assert.Empty(PlanejadorTipoTubo.Candidatas(new[] { lista[0] }, GrupoConexao.Joelho, 25));
    }

    [Fact]
    public void Permitida_Combina_Bloqueio_E_Linha()
    {
        Assert.False(PlanejadorTipoTubo.Permitida("ZNãoUsar Luva", "Padrão", "PVC"));
        Assert.False(PlanejadorTipoTubo.Permitida("Luva Roscável", "25", "PVC Soldável"));
        Assert.True(PlanejadorTipoTubo.Permitida("Luva Soldável", "25", "PVC Soldável"));
    }

    [Fact]
    public void Tipo_De_Tubo_Leva_O_Nome_Real_Da_Familia()
    {
        Assert.Equal("Amanco Joelho 90 Soldável", PlanejadorTipoTubo.NomeTipoDaFamilia(new string?[] { "Amanco Joelho 90 Soldável", "amanco joelho 90 soldável" }));
        Assert.Equal("Amanco", PlanejadorTipoTubo.NomeTipoDaFamilia(new string?[] { "Amanco Joelho 90", "Amanco Tê" }));
        Assert.Equal("Joelho X", PlanejadorTipoTubo.NomeTipoDaFamilia(new string?[] { "Tê Y", "Joelho X" }));   // sem prefixo comum: ordem alfabética estável
        Assert.Null(PlanejadorTipoTubo.NomeTipoDaFamilia(null));
        Assert.Null(PlanejadorTipoTubo.NomeTipoDaFamilia(new string?[] { "", "  ", null }));
        Assert.DoesNotContain("Tubo SmartHidro", PlanejadorTipoTubo.NomeUnico("Amanco", new string?[] { "Default" }));
    }

    [Theory]
    [InlineData("Cobertura.dwg", true), InlineData("Telhado.dwg", true), InlineData("Roof Plan.dwg", true), InlineData("Planta Baixa Hidro.dwg", false), InlineData("Aparelhos.dwg", false), InlineData(null, false)]
    public void Referencias_Cad_De_Cobertura_Sao_Ignoradas(string? nome, bool esperado)
        => Assert.Equal(esperado, FiltroOrigemCad.Ignorar(nome));
}
