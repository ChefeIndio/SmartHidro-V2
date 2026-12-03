using BahrHidro.Core.Detailing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Layout da prancha: posições, escala, sem sobreposição, fora do selo, e largura das colunas das tabelas.</summary>
public class LayoutPranchaTests
{
    private const double A1L = 0.841, A1A = 0.594;
    private const double A3L = 0.420, A3A = 0.297;

    private static ItemVistaPrancha V(string id, double w, double h, int esc = 25) => new(id, w, h, esc);
    private static ItemTabelaPrancha T(string id, double w, double h) => new(id, w, h);

    private static ResultadoLayoutPrancha Calc(double l, double a, IReadOnlyList<ItemVistaPrancha> v, IReadOnlyList<ItemTabelaPrancha> t, ReservaFolha? r = null)
        => LayoutPrancha.Calcular(l, a, v, t, r);

    // ---------- área útil
    [Fact]
    public void AreaUtil_Desconta_Margem_E_Faixa_Do_Selo()
    {
        var u = LayoutPrancha.AreaUtil(A1L, A1A, ReservaFolha.Padrao);
        Assert.Equal(0.010, u.X0, 6);
        Assert.Equal(A1L - 0.010 - 0.170, u.X1, 6);
        Assert.Equal(A1A - 0.010, u.Y1, 6);
    }

    [Fact]
    public void AreaUtil_Folha_Invalida_Ou_Reserva_Total_Lanca()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LayoutPrancha.AreaUtil(0, A1A, ReservaFolha.Padrao));
        Assert.Throws<ArgumentException>(() => LayoutPrancha.AreaUtil(0.10, 0.10, new ReservaFolha(0.01, 0.20, 0)));
    }

    // ---------- escala
    [Theory]
    [InlineData(10.0, 5.0, 0.40, 0.30, 25)]    // 10 m / 25 = 0,40 m cabe; 1:20 daria 0,50 m
    [InlineData(2.0, 2.0, 0.40, 0.30, 10)]     // 2 m / 10 = 0,20 m; 1:5 daria 0,40 mas 0,40 > 0,30 em altura
    [InlineData(0.2, 0.2, 0.40, 0.30, 1)]
    public void EscolherEscala_Pega_A_Maior_Que_Cabe(double w, double h, double dw, double dh, int esperada)
        => Assert.Equal(esperada, LayoutPrancha.EscolherEscala(w, h, dw, dh));

    [Fact]
    public void EscolherEscala_Nada_Cabe_Retorna_Nulo()
        => Assert.Null(LayoutPrancha.EscolherEscala(1000, 1000, 0.1, 0.1));

    // ---------- vistas
    [Fact]
    public void Vista_Unica_Fica_Na_Area_Util_E_Sem_Alerta()
    {
        var r = Calc(A1L, A1A, new[] { V("3D", 12, 8) }, Array.Empty<ItemTabelaPrancha>());
        Assert.Single(r.Vistas);
        Assert.Empty(r.Alertas);
        Assert.Empty(LayoutPrancha.Auditar(r));
        Assert.True(r.AreaUtil.Contem(r.Vistas[0].Area));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(6)]
    public void Varias_Vistas_Nao_Se_Sobrepoem_E_Ficam_Fora_Do_Selo(int n)
    {
        var vistas = Enumerable.Range(0, n).Select(i => V($"v{i}", 8 + i, 6 + i)).ToList();
        var r = Calc(A1L, A1A, vistas, Array.Empty<ItemTabelaPrancha>());
        Assert.Equal(n, r.Vistas.Count);
        Assert.Empty(LayoutPrancha.Auditar(r));
        double xSelo = A1L - ReservaFolha.Padrao.SeloDireitaM;
        Assert.All(r.Vistas, v => Assert.True(v.Area.X1 <= xSelo + 1e-9));
    }

    [Fact]
    public void Escala_Cresce_Quando_A_Vista_E_Pequena_E_Nunca_Estoura_A_Celula()
    {
        var r = Calc(A1L, A1A, new[] { V("grande", 30, 20), V("pequena", 1.5, 1.0) }, Array.Empty<ItemTabelaPrancha>());
        var g = r.Vistas.Single(v => v.Id == "grande");
        var p = r.Vistas.Single(v => v.Id == "pequena");
        Assert.True(p.Escala < g.Escala);
        Assert.Empty(LayoutPrancha.Auditar(r));
    }

    [Fact]
    public void Vista_Que_Nao_Cabe_Em_Nenhuma_Escala_Gera_Alerta_E_Mantem_Escala()
    {
        var r = Calc(A3L, A3A, new[] { V("enorme", 5000, 5000, 100) }, Array.Empty<ItemTabelaPrancha>());
        Assert.Single(r.Alertas);
        Assert.Equal(100, r.Vistas[0].Escala);
    }

    [Fact]
    public void Folha_A3_Menor_Que_A1_Usa_Escalas_Menores_Para_A_Mesma_Vista()
    {
        var a1 = Calc(A1L, A1A, new[] { V("x", 12, 8) }, Array.Empty<ItemTabelaPrancha>()).Vistas[0].Escala;
        var a3 = Calc(A3L, A3A, new[] { V("x", 12, 8) }, Array.Empty<ItemTabelaPrancha>(), new ReservaFolha(0.010, 0.10, 0)).Vistas[0].Escala;
        Assert.True(a3 > a1);
    }

    [Fact]
    public void Sem_Vistas_Nem_Tabelas_Retorna_Vazio()
    {
        var r = Calc(A1L, A1A, Array.Empty<ItemVistaPrancha>(), Array.Empty<ItemTabelaPrancha>());
        Assert.Empty(r.Vistas); Assert.Empty(r.Tabelas); Assert.Empty(LayoutPrancha.Auditar(r));
    }

    // ---------- tabelas
    [Fact]
    public void Tabelas_Ficam_Empilhadas_A_Direita_Sem_Sobrepor_As_Vistas()
    {
        var r = Calc(A1L, A1A,
            new[] { V("a", 10, 7), V("b", 10, 7), V("c", 10, 7) },
            new[] { T("tubos", 0.20, 0.15), T("conexoes", 0.20, 0.12), T("aparelhos", 0.18, 0.10) });
        Assert.Equal(3, r.Tabelas.Count);
        Assert.Empty(LayoutPrancha.Auditar(r));
        Assert.All(r.Tabelas, t => Assert.True(t.Area.X1 <= A1L - ReservaFolha.Padrao.SeloDireitaM + 1e-9));
        Assert.All(r.Vistas, v => Assert.All(r.Tabelas, t => Assert.False(v.Area.Intersecta(t.Area))));
    }

    [Fact]
    public void Tabela_Que_Estoura_A_Altura_Abre_Nova_Coluna_Sem_Sobrepor()
    {
        var tabs = new[] { T("t1", 0.15, 0.30), T("t2", 0.15, 0.30) };
        var r = Calc(A1L, A1A, new[] { V("v", 6, 4) }, tabs);
        Assert.Empty(LayoutPrancha.Auditar(r));
        Assert.True(r.Tabelas.Select(t => t.Area.X0).Distinct().Count() >= 2);
        Assert.True(r.Vistas[0].Area.Largura > 0);
    }

    [Fact]
    public void Tabelas_Que_Espremeriam_As_Vistas_Vao_Para_Outra_Folha()
    {
        var tabs = new[] { T("t1", 0.20, 0.30), T("t2", 0.20, 0.30), T("t3", 0.20, 0.30), T("t4", 0.20, 0.30) };
        var r = Calc(A1L, A1A, new[] { V("v", 6, 4) }, tabs);
        Assert.NotEmpty(r.TabelasExcedentes!);
        Assert.Equal(tabs.Length, r.Tabelas.Count + r.TabelasExcedentes!.Count);
        Assert.Empty(LayoutPrancha.Auditar(r));
    }

    [Fact]
    public void Folha_So_De_Tabelas_Aceita_Mais_Colunas()
    {
        var tabs = new[] { T("t1", 0.20, 0.30), T("t2", 0.20, 0.30), T("t3", 0.20, 0.30) };
        var r = Calc(A1L, A1A, Array.Empty<ItemVistaPrancha>(), tabs);
        Assert.Equal(3, r.Tabelas.Count);
        Assert.Empty(r.TabelasExcedentes!);
        Assert.Empty(LayoutPrancha.Auditar(r));
    }

    [Fact]
    public void Tabela_Mais_Alta_Que_A_Folha_Gera_Alerta_E_Nao_Some()
    {
        var r = Calc(A1L, A1A, Array.Empty<ItemVistaPrancha>(), new[] { T("gigante", 0.20, 2.0) });
        Assert.Single(r.Tabelas);
        Assert.True(r.Tabelas[0].ExcedeAlturaDaFolha);
        Assert.Contains(r.Alertas, a => a.Contains("gigante"));
    }

    [Fact]
    public void Tabela_Sem_Tamanho_E_Ignorada_Com_Alerta()
    {
        var r = Calc(A1L, A1A, Array.Empty<ItemVistaPrancha>(), new[] { T("vazia", 0, 0) });
        Assert.Empty(r.Tabelas);
        Assert.Single(r.Alertas);
    }

    [Fact]
    public void Muitas_Tabelas_Largas_Nao_Deixam_Vista_Sobreposta()
    {
        var tabs = Enumerable.Range(0, 6).Select(i => T($"t{i}", 0.25, 0.25)).ToList();
        var r = Calc(A1L, A1A, new[] { V("a", 6, 4), V("b", 6, 4) }, tabs);
        Assert.Empty(LayoutPrancha.Auditar(r));
    }

    [Fact]
    public void Auditar_Detecta_Sobreposicao_Forcada()
    {
        var util = LayoutPrancha.AreaUtil(A1L, A1A, ReservaFolha.Padrao);
        var r = new ResultadoLayoutPrancha(
            new[] { new VistaPosicionada("a", new RetanguloPapel(0.1, 0.1, 0.3, 0.3), 25) },
            new[] { new TabelaPosicionada("t", new RetanguloPapel(0.2, 0.2, 0.4, 0.4), false) },
            util, Array.Empty<string>());
        Assert.Contains(LayoutPrancha.Auditar(r), e => e.Contains("sobrepõe"));
    }

    [Fact]
    public void Auditar_Detecta_Item_Invadindo_O_Selo()
    {
        var util = LayoutPrancha.AreaUtil(A1L, A1A, ReservaFolha.Padrao);
        var r = new ResultadoLayoutPrancha(
            new[] { new VistaPosicionada("a", new RetanguloPapel(0.5, 0.1, 0.80, 0.3), 25) },
            Array.Empty<TabelaPosicionada>(), util, Array.Empty<string>());
        Assert.Contains(LayoutPrancha.Auditar(r), e => e.Contains("área útil"));
    }

    [Fact]
    public void Retangulos_Encostados_Nao_Contam_Como_Sobreposicao()
        => Assert.False(new RetanguloPapel(0, 0, 1, 1).Intersecta(new RetanguloPapel(1, 0, 2, 1)));

    // ---------- formatação das colunas
    [Fact]
    public void Colunas_Usam_O_Maior_Entre_Titulo_E_Conteudo()
    {
        var w = FormatoTabelaPrancha.LarguraColunas(new[]
        {
            new ColunaTabela("Sistema", 20, false),
            new ColunaTabela("Ø", 3, true),
        }, 0.50);
        Assert.True(w[0] > w[1]);
        Assert.True(w[1] >= FormatoTabelaPrancha.LarguraMinimaColunaM);
    }

    [Fact]
    public void Colunas_Reduzidas_Proporcionalmente_Respeitam_Maximo_E_Minimo()
    {
        var cols = new[]
        {
            new ColunaTabela("Tubulação / Material", 60, false),
            new ColunaTabela("Sistema", 40, false),
            new ColunaTabela("Diâmetro", 8, true),
            new ColunaTabela("Comprimento Total", 10, true),
        };
        var w = FormatoTabelaPrancha.LarguraColunas(cols, 0.30);
        Assert.True(w.Sum() <= 0.30 + 1e-9);
        Assert.All(w, x => Assert.True(x >= FormatoTabelaPrancha.LarguraMinimaColunaM - 1e-9));
    }

    [Fact]
    public void Colunas_Maximo_Menor_Que_Minimo_Lanca()
        => Assert.Throws<ArgumentOutOfRangeException>(() =>
            FormatoTabelaPrancha.LarguraColunas(new[] { new ColunaTabela("a", 1, false), new ColunaTabela("b", 1, false) }, 0.01));
}
