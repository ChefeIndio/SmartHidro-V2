using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Caixa d'água → (Piso 2) → Piso 1: térreo, sobrado alinhado, sobrado deslocado, válvula de descarga, comprimento mínimo e nomes.</summary>
public class TracadoMultiPisoTests
{
    private const double Z1 = 0.0, Z2 = 3.0;

    private static ParedeCena W(string id, double x1, double x2, double zPiso) => new(id, x1, 0, x2, 0, 0.15, zPiso, zPiso + 2.8);
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double zPiso, double h = 0.6) => new(id, nome, cat, x, 0.0, zPiso, h, 0, 1, 0.5);
    private static AparelhoCena Lav(string id, double x, double z) => Fx(id, "Lavatório", "Lavatório", x, z);
    private static AparelhoCena Chu(string id, double x, double z) => Fx(id, "Chuveiro", "Chuveiro", x, z, 1.1);
    private static AparelhoCena VD(string id, double x, double z) => Fx(id, "Bacia com válvula de descarga", "Bacia sanitária", x, z, 0.3);

    private static CenaHidraulica Cena(IEnumerable<AparelhoCena> fx, params ParedeCena[] paredes)
        => new(fx.ToList(), paredes.ToList(), new List<ObstaculoCena>(), Z1);

    private static CenaHidraulica Terreo() => Cena(new[] { Lav("a", 2.0, Z1), Chu("b", 3.0, Z1) }, W("P1", 0, 6, Z1));
    private static CenaHidraulica Alinhado() => Cena(new[] { Lav("a", 2.0, Z1), Chu("b", 3.0, Z1), Lav("c", 2.0, Z2), Chu("d", 3.0, Z2) }, W("P1", 0, 6, Z1), W("P2", 0, 6, Z2));
    private static CenaHidraulica Deslocado() => Cena(new[] { Lav("a", 2.0, Z1), Chu("b", 3.0, Z1), Lav("c", 7.0, Z2), Chu("d", 8.0, Z2) }, W("P1", 0, 6, Z1), W("P2", 5, 11, Z2));

    private static readonly PontoCaixaAgua CaixaClicada = new(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado);

    private static IEnumerable<SegmentoTracado> Colunas(ResultadoMultiPiso r) => r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Coluna AF", StringComparison.Ordinal));
    private static bool Vertical(SegmentoTracado s) => s.Pontos.Count == 2 && Math.Abs(s.Pontos[0].X - s.Pontos[1].X) < 1e-6 && Math.Abs(s.Pontos[0].Y - s.Pontos[1].Y) < 1e-6;

    private static double DistPontoSegmento(Ponto3 p, Ponto3 a, Ponto3 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z, l2 = dx * dx + dy * dy + dz * dz;
        double t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2, 0, 1);
        double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y, ez = a.Z + t * dz - p.Z;
        return Math.Sqrt(ex * ex + ey * ey + ez * ez);
    }

    [Fact]
    public void Terreo_Liga_Caixa_Direto_Ao_Piso1_Sem_Piso2()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Terreo(), new OpcoesMultiPiso { Caixa = CaixaClicada });

        Assert.True(r.Terreo);
        Assert.Single(r.Pavimentos);
        Assert.DoesNotContain(r.Plano.Segmentos, s => s.Rotulo.Contains("Piso 2"));
        var coluna = Assert.Single(Colunas(r));
        Assert.Equal("Coluna AF - Piso 1", coluna.Rotulo);
        Assert.True(Vertical(coluna));
        Assert.Equal(r.CotaBarrileteM, coluna.Pontos[0].Z, 6);
        Assert.Equal(r.Pavimentos[0].CotaRamalM, coluna.Pontos[1].Z, 6);

        // o pé da coluna encosta no ramal do Piso 1 (sem folga e sem trecho de alimentação extra)
        var pe = coluna.Pontos[1];
        var ramal = r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Piso 1 - ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(ramal);
        Assert.Contains(ramal, s => Enumerable.Range(1, s.Pontos.Count - 1).Any(i => DistPontoSegmento(pe, s.Pontos[i - 1], s.Pontos[i]) < 1e-6));

        // saída da caixa com registro geral e suspiro, antes das colunas
        Assert.Equal("Barrilete - saída da caixa d'água", r.Plano.Segmentos[0].Rotulo);
        Assert.Contains(r.Plano.Registros, g => g.Rotulo.StartsWith("Registro de gaveta geral", StringComparison.Ordinal));
        Assert.Contains(r.Plano.Segmentos, s => s.Rotulo.StartsWith("Suspiro", StringComparison.Ordinal));
        Assert.Contains(r.Plano.Alertas, a => a.Contains("Casa térrea"));
    }

    [Fact]
    public void Sobrado_Alinhado_Automatico_Usa_Coluna_Unica_Com_Te_No_Piso2_E_Segue_Ate_O_Piso1()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Alinhado(), new OpcoesMultiPiso { Caixa = CaixaClicada, Modo = ModoDistribuicaoVertical.Automatico });

        Assert.False(r.Terreo);
        Assert.Equal(ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao, r.ModoAdotado);
        var cols = Colunas(r).ToList();
        Assert.Equal(2, cols.Count);
        Assert.All(cols, c => Assert.True(Vertical(c)));
        Assert.Equal(cols[0].Pontos[0].X, cols[1].Pontos[0].X, 6);          // mesma prumada
        Assert.Equal(cols[0].Pontos[0].Y, cols[1].Pontos[0].Y, 6);
        double ramal2 = r.Pavimentos.First(p => p.Nome == "Piso 2").CotaRamalM, ramal1 = r.Pavimentos.First(p => p.Nome == "Piso 1").CotaRamalM;
        Assert.Equal(ramal2, cols[0].Pontos[1].Z, 6);                        // desce até o Piso 2…
        Assert.Equal(ramal2, cols[1].Pontos[0].Z, 6);                        // …e continua dali
        Assert.Equal(ramal1, cols[1].Pontos[1].Z, 6);                        // até o Piso 1
        Assert.Contains(r.Plano.PontosDeTe, t => Math.Abs(t.Z - ramal2) < 1e-6 && Math.Abs(t.X - cols[0].Pontos[0].X) < 1e-6);
        Assert.Contains(r.Plano.Registros, g => g.Rotulo.Contains("derivação Piso 2"));
        Assert.Contains(r.Plano.Segmentos, s => s.Rotulo.StartsWith("Piso 2 - ", StringComparison.Ordinal));
        Assert.Contains(r.Plano.Segmentos, s => s.Rotulo.StartsWith("Piso 1 - ", StringComparison.Ordinal));
    }

    [Fact]
    public void Sobrado_Deslocado_Automatico_Ramifica_No_Barrilete_Em_Duas_Colunas()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Deslocado(), new OpcoesMultiPiso { Caixa = CaixaClicada, Modo = ModoDistribuicaoVertical.Automatico });

        Assert.Equal(ModoDistribuicaoVertical.RamificacaoNoBarrilete, r.ModoAdotado);
        var cols = Colunas(r).ToList();
        Assert.Equal(2, cols.Count);
        var c2 = cols.Single(c => c.Rotulo == "Coluna AF - Piso 2");
        var c1 = cols.Single(c => c.Rotulo == "Coluna AF - Piso 1");
        Assert.True(Math.Abs(c1.Pontos[0].X - c2.Pontos[0].X) > 1.0, "as colunas devem estar em shafts diferentes");
        Assert.Equal(r.CotaBarrileteM, c1.Pontos[0].Z, 6);                   // as duas partem do barrilete
        Assert.Equal(r.CotaBarrileteM, c2.Pontos[0].Z, 6);
        Assert.Equal(r.Pavimentos.First(p => p.Nome == "Piso 2").CotaRamalM, c2.Pontos[1].Z, 6);
        Assert.Equal(r.Pavimentos.First(p => p.Nome == "Piso 1").CotaRamalM, c1.Pontos[1].Z, 6);
        Assert.Equal(1, r.Plano.PontosDeTe.Count(t => Math.Abs(t.Z - r.CotaBarrileteM) < 1e-6));   // ramifica logo no barrilete
        Assert.Equal(2, r.Plano.Registros.Count(g => g.Rotulo.StartsWith("Registro de gaveta - Coluna Piso", StringComparison.Ordinal)));
    }

    [Fact]
    public void Modo_Forcado_Ramificacao_Em_Pavimentos_Alinhados_Nao_Sobrepoe_As_Colunas()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Alinhado(), new OpcoesMultiPiso { Caixa = CaixaClicada, Modo = ModoDistribuicaoVertical.RamificacaoNoBarrilete });
        var cols = Colunas(r).ToList();
        Assert.Equal(2, cols.Count);
        Assert.NotEqual((cols[0].Pontos[0].X, cols[0].Pontos[0].Y), (cols[1].Pontos[0].X, cols[1].Pontos[0].Y));
    }

    [Fact]
    public void Sobrado_Com_Valvula_De_Descarga_Mantem_Coluna_Exclusiva_Mesmo_Com_Banheiros_Alinhados()
    {
        var cena = Cena(new[]
        {
            Lav("a", 2.0, Z1), VD("vd1", 3.0, Z1),
            Lav("c", 2.0, Z2), VD("vd2", 3.0, Z2)
        }, W("P1", 0, 6, Z1), W("P2", 0, 6, Z2));
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = CaixaClicada, Modo = ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao });

        var exclusivas = r.Plano.Segmentos.Where(s => s.Rotulo.Contains("Descarga exclusiva - coluna", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, exclusivas.Count);
        Assert.All(exclusivas, c => { Assert.True(Vertical(c)); Assert.Equal(r.CotaBarrileteM, c.Pontos[0].Z, 6); Assert.True(c.DiametroMm >= 40.0); });
        var compartilhadas = Colunas(r).ToList();
        Assert.NotEmpty(compartilhadas);

        // nenhuma coluna exclusiva divide prumada com a compartilhada nem entre si
        var xy = exclusivas.Select(c => (Math.Round(c.Pontos[0].X, 3), Math.Round(c.Pontos[0].Y, 3)))
            .Concat(compartilhadas.Select(c => (Math.Round(c.Pontos[0].X, 3), Math.Round(c.Pontos[0].Y, 3))).Distinct()).ToList();
        Assert.Equal(xy.Count, xy.Distinct().Count());

        // cada VD com registro de gaveta exclusivo, ligado ao aparelho
        Assert.Equal(2, r.Plano.Registros.Count(g => g.Tipo == "gaveta" && g.AparelhoId is "vd1" or "vd2"));
        // a coluna compartilhada serve só aos demais pontos (Lavatórios)
        Assert.DoesNotContain(compartilhadas, c => c.AparelhoId is "vd1" or "vd2");
        Assert.Contains(r.Plano.Alertas, a => a.Contains("NBR 5626") && a.Contains("coluna exclusiva"));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Todos_Os_Segmentos_Tem_015m_E_Nomes_Tubo_Sequenciais(int cenario)
    {
        var cena = cenario switch { 0 => Terreo(), 1 => Alinhado(), 2 => Deslocado(), _ => Cena(new[] { Lav("a", 2.0, Z1), VD("v", 3.0, Z1), Lav("c", 2.0, Z2), VD("w", 3.0, Z2) }, W("P1", 0, 6, Z1), W("P2", 0, 6, Z2)) };
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = CaixaClicada });

        // regra de comprimento: 0,15 m entre conexões; 0,10 m na perna que sai do conector do aparelho e nos saltos do barrilete
        foreach (var s in r.Plano.Segmentos)
        {
            bool barrilete = s.Rotulo.StartsWith("Barrilete", StringComparison.Ordinal);
            var curtas = barrilete
                ? ComprimentoMinimoTrecho.Violacoes(s.Pontos, ComprimentoMinimoTrecho.MinimoPontaAparelhoM)
                : ComprimentoMinimoTrecho.ViolacoesComPontaDeAparelho(s.Pontos, s.AparelhoId != null);
            Assert.True(curtas.Count == 0, $"'{s.Rotulo}' perna(s) {string.Join(",", curtas)} curta(s) demais");
        }

        var nomes = NomesTuboPlano.Atribuir(r.Plano);
        Assert.Equal(r.Plano.Segmentos.Count, nomes.Count);
        var todos = nomes.SelectMany(x => x).ToList();
        Assert.NotEmpty(todos);
        Assert.All(todos, n => Assert.Matches(@"^Tubo \d{2,}$", n));
        Assert.Equal(todos.OrderBy(x => x).ToList(), todos);                  // ordem de fluxo = ordem numérica
        Assert.Equal(todos.Count, todos.Distinct().Count());
        Assert.Equal("Tubo 01", todos[0]);
        // a saída da caixa é o primeiro tubo; as colunas vêm antes dos ramais do pavimento que elas servem
        Assert.Equal("Barrilete - saída da caixa d'água", r.Plano.Segmentos[0].Rotulo);
    }

    [Fact]
    public void Sem_Caixa_Informada_Posiciona_No_Centro_De_Carga_Na_Cota_Da_Cobertura()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Alinhado());
        Assert.Equal(OrigemPontoCaixa.Automatico, r.Caixa.Origem);
        Assert.Equal(Z2 + 2.60, r.CotaBarrileteM, 6);
        var shaft = r.Pavimentos[0];
        Assert.InRange(r.Caixa.X, shaft.ShaftX - 1.0, shaft.ShaftX + 1.0);
        Assert.Contains(r.Plano.Alertas, a => a.Contains("automaticamente"));
    }

    [Fact]
    public void Caixa_Baixa_Demais_Tem_A_Cota_Corrigida_Com_Alerta()
    {
        var r = GeradorTracadoMultiPiso.Gerar(Alinhado(), new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1, 2, 3.2, OrigemPontoCaixa.PontoClicado) });
        Assert.True(r.CotaBarrileteM > 3.2);
        Assert.Contains(r.Plano.Alertas, a => a.Contains("abaixo do ramal mais alto"));
    }
}
