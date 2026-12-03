using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Fluxo COM caixa d'água: prumada entre níveis, lado do aparelho (nunca o lado oposto da parede) e rejeição de rotas por ambientes sem
/// aparelho (circulação, dormitório) e por áreas externas (sacada).
/// </summary>
public class CaixaDaguaPrumadaAmbientesTests
{
    private const double Z1 = 0.0, Z2 = 3.0;
    private static readonly PontoCaixaAgua Caixa = new(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado);

    private static List<(double, double)> Ret(double x0, double y0, double x1, double y1) => new() { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };
    private static ParedeCena W(string id, double x1, double x2, double z) => new(id, x1, 0, x2, 0, 0.15, z, z + 2.8);
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double z, double dirY, double h = 0.6) => new(id, nome, cat, x, 0.0, z, h, 0, dirY, 0.5);
    private static AparelhoCena Lav(string id, double x, double z, double dirY = 1) => Fx(id, "Lavatório", "Lavatório", x, z, dirY);
    private static AparelhoCena Chu(string id, double x, double z, double dirY = 1) => Fx(id, "Chuveiro", "Chuveiro", x, z, dirY, 1.1);

    private static IEnumerable<AmbienteCena> Andar(double z, string banheiro, double xb0, double xb1, string vizinho, double xv0, double xv1)
    {
        yield return new AmbienteCena(banheiro, Ret(xb0, 0.075, xb1, 3), false, z, z + 2.8);
        yield return new AmbienteCena(vizinho, Ret(xv0, 0.075, xv1, 3), false, z, z + 2.8);
        yield return new AmbienteCena("Sacada", Ret(xb0, -3, xv1, -0.075), true, z, z + 2.8);
    }

    /// <summary>Sobrado alinhado: Banheiro x∈[0,4] nos dois pisos; Circulação (térreo) e Dormitório (superior) x∈[4,8], sem aparelho.</summary>
    private static CenaHidraulica Alinhado()
    {
        var fx = new[] { Lav("a", 2.0, Z1), Chu("b", 3.0, Z1), Lav("c", 2.0, Z2), Chu("d", 3.0, Z2) };
        var amb = Andar(Z1, "Banheiro", 0, 4, "Circulação", 4, 8).Concat(Andar(Z2, "Banheiro suíte", 0, 4, "Dormitório", 4, 8)).ToList();
        var cena = new CenaHidraulica(fx, new[] { W("P1", 0, 8, Z1), W("P2", 0, 8, Z2) }, new List<ObstaculoCena>(), Z1, Ambientes: amb);
        return cena with { Ambientes = GeometriaAmbiente.MarcarHidraulicos(cena.Ambientes, cena.Aparelhos) };
    }

    /// <summary>Superior deslocado: aparelhos do piso 2 em x=6..7 (Banheiro suíte x∈[5,8]); no térreo, x∈[4,8] é circulação.</summary>
    private static CenaHidraulica Deslocado()
    {
        var fx = new[] { Lav("a", 2.0, Z1), Chu("b", 3.0, Z1), Lav("c", 6.0, Z2), Chu("d", 7.0, Z2) };
        var amb = new List<AmbienteCena>
        {
            new("Banheiro", Ret(0, 0.075, 4, 3), false, Z1, Z1 + 2.8),
            new("Circulação", Ret(4, 0.075, 8, 3), false, Z1, Z1 + 2.8),
            new("Dormitório", Ret(0, 0.075, 5, 3), false, Z2, Z2 + 2.8),
            new("Banheiro suíte", Ret(5, 0.075, 8, 3), false, Z2, Z2 + 2.8),
        };
        var cena = new CenaHidraulica(fx, new[] { W("P1", 0, 8, Z1), W("P2", 0, 8, Z2) }, new List<ObstaculoCena>(), Z1, Ambientes: amb);
        return cena with { Ambientes = GeometriaAmbiente.MarcarHidraulicos(cena.Ambientes, cena.Aparelhos) };
    }

    private static IEnumerable<SegmentoTracado> Colunas(ResultadoMultiPiso r) => r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Coluna AF", StringComparison.Ordinal));
    private static IEnumerable<FalhaPlano> FalhasDeAmbiente(ResultadoMultiPiso r, IReadOnlyList<AmbienteCena> amb)
        => AuditorPlanoTracado.Auditar(r.Plano, ambientes: amb).Where(f => f.Tipo is TipoFalhaPlano.AreaNaoHidraulica or TipoFalhaPlano.ForaDoAmbiente);

    // ---------- ambientes hidráulicos
    [Fact]
    public void Ambiente_Com_Aparelho_E_Hidraulico_E_Sem_Aparelho_Nao()
    {
        var amb = Alinhado().Ambientes!;
        Assert.True(amb.Single(a => a.Nome == "Banheiro").Hidraulico);
        Assert.True(amb.Single(a => a.Nome == "Banheiro suíte").Hidraulico);
        Assert.False(amb.Single(a => a.Nome == "Circulação").Hidraulico);
        Assert.False(amb.Single(a => a.Nome == "Dormitório").Hidraulico);
    }

    [Fact]
    public void Aparelho_De_Outro_Pavimento_Nao_Torna_O_Ambiente_Hidraulico()
    {
        // aparelho só no térreo: o ambiente do piso superior no mesmo X continua não hidráulico
        var amb = new List<AmbienteCena> { new("Dormitório", Ret(0, 0, 4, 3), false, Z2, Z2 + 2.8) };
        var m = GeometriaAmbiente.MarcarHidraulicos(amb, new[] { Lav("a", 2.0, Z1) });
        Assert.False(m![0].Hidraulico);
    }

    [Fact]
    public void Sem_Ambientes_Marcar_Devolve_Como_Veio()
    {
        Assert.Null(GeometriaAmbiente.MarcarHidraulicos(null, new[] { Lav("a", 1, 0) }));
        Assert.Empty(GeometriaAmbiente.MarcarHidraulicos(new List<AmbienteCena>(), new[] { Lav("a", 1, 0) })!);
    }

    // ---------- auditoria
    [Fact]
    public void Auditor_Rejeita_Coluna_Em_Ambiente_Sem_Aparelho_Mas_Libera_Barrilete()
    {
        var amb = Alinhado().Ambientes!;
        var coluna = new SegmentoTracado("Coluna AF - Piso 1", "Água Fria", 32, 0, new[] { new Ponto3(6, 1, 2.5), new Ponto3(6, 1, 0.5) });
        var barrilete = new SegmentoTracado("Barrilete - trecho 1", "Água Fria", 32, 0, new[] { new Ponto3(6, 1, 2.5), new Ponto3(7, 1, 2.5) });
        var f1 = AuditorPlanoTracado.Auditar(new PlanoDeTracado(new[] { coluna }, new List<string>(), Array.Empty<Ponto3>(), null, null), ambientes: amb);
        var f2 = AuditorPlanoTracado.Auditar(new PlanoDeTracado(new[] { barrilete }, new List<string>(), Array.Empty<Ponto3>(), null, null), ambientes: amb);
        Assert.Contains(f1, f => f.Tipo == TipoFalhaPlano.AreaNaoHidraulica);
        Assert.DoesNotContain(f2, f => f.Tipo == TipoFalhaPlano.AreaNaoHidraulica);
    }

    [Fact]
    public void Auditor_Sem_Marcacao_Hidraulica_Nao_Julga_Como_Antes()
    {
        var amb = new List<AmbienteCena> { new("Circulação", Ret(4, 0, 8, 3), false, 0, 2.8) };   // Hidraulico padrão = true
        var coluna = new SegmentoTracado("Coluna AF - Piso 1", "Água Fria", 32, 0, new[] { new Ponto3(6, 1, 2.5), new Ponto3(6, 1, 0.5) });
        var f = AuditorPlanoTracado.Auditar(new PlanoDeTracado(new[] { coluna }, new List<string>(), Array.Empty<Ponto3>(), null, null), ambientes: amb);
        Assert.DoesNotContain(f, x => x.Tipo == TipoFalhaPlano.AreaNaoHidraulica);
    }

    // ---------- shaft
    [Fact]
    public void Shaft_No_Centroide_Em_Circulacao_Vai_Para_O_Ambiente_Do_Aparelho_Mais_Pesado()
    {
        var fx = new[]
        {
            new AparelhoCena("a", "Chuveiro", "Chuveiro", 1.0, 1.0, 0, 1.1, 1, 0, 2.0),    // Banheiro x∈[0,2]
            new AparelhoCena("b", "Lavatório", "Lavatório", 7.0, 1.0, 0, 0.6, -1, 0, 1.0), // Lavabo x∈[6,8]
        };
        var amb = GeometriaAmbiente.MarcarHidraulicos(new List<AmbienteCena>
        {
            new("Banheiro", Ret(0, 0, 2, 3), false, 0, 2.8),
            new("Circulação", Ret(2, 0, 6, 3), false, 0, 2.8),
            new("Lavabo", Ret(6, 0, 8, 3), false, 0, 2.8),
        }, fx)!;
        var paredes = new[] { new ParedeCena("m", 4, 0, 4, 3, 0.15, 0, 2.8) };

        var antigo = GeradorTracadoMultiPiso.Shaft(fx, paredes, 0);
        var novo = GeradorTracadoMultiPiso.Shaft(fx, paredes, 0, amb);

        Assert.InRange(antigo.X, 3.5, 4.5);                       // caía na parede da circulação
        Assert.True(novo.X < 2.0);                                // agora dentro do Banheiro (aparelho mais pesado)
        Assert.Equal(GeometriaAmbiente.Situacao.Valido, GeometriaAmbiente.Classificar(amb, novo.X, novo.Y, 1.0, 0.25));
    }

    [Fact]
    public void Shaft_Sem_Ambientes_Mantem_O_Calculo_Anterior()
    {
        var fx = new[] { Lav("a", 2.0, 0), Chu("b", 3.0, 0) };
        var paredes = new[] { W("P", 0, 6, 0) };
        Assert.Equal(GeradorTracadoMultiPiso.Shaft(fx, paredes, 0), GeradorTracadoMultiPiso.Shaft(fx, paredes, 0, null));
    }

    // ---------- fluxo com caixa d'água
    [Fact]
    public void Com_Caixa_Prumada_Alinhada_Liga_Os_Dois_Niveis_Sem_Falhas_De_Ambiente()
    {
        var cena = Alinhado();
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });

        Assert.False(r.Terreo);
        Assert.Equal(2, r.Pavimentos.Count);
        Assert.Empty(FalhasDeAmbiente(r, cena.Ambientes!));

        // a coluna é contínua: cada tubo começa onde o anterior terminou, no mesmo eixo, do barrilete ao ramal mais baixo
        var cols = Colunas(r).OrderByDescending(s => s.Pontos[0].Z).ToList();
        Assert.True(cols.Count >= 2);
        for (int i = 1; i < cols.Count; i++)
        {
            Assert.Equal(cols[i - 1].Pontos[^1].Z, cols[i].Pontos[0].Z, 6);
            Assert.Equal(cols[i - 1].Pontos[0].X, cols[i].Pontos[0].X, 6);
            Assert.Equal(cols[i - 1].Pontos[0].Y, cols[i].Pontos[0].Y, 6);
        }
        Assert.Equal(r.CotaBarrileteM, cols[0].Pontos[0].Z, 6);
    }

    [Fact]
    public void Com_Caixa_Clicada_Abaixo_Do_Ultimo_Piso_O_Barrilete_Sobe_E_A_Coluna_Continua_Valida()
    {
        var cena = Alinhado();
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1.0, 2.0, 1.0, OrigemPontoCaixa.PontoClicado) });
        double ramalTopo = r.Pavimentos.Max(p => p.CotaRamalM);
        Assert.True(r.CotaBarrileteM >= ramalTopo + 0.50 - 1e-9);
        Assert.Contains(r.Plano.Alertas, a => a.Contains("abaixo do ramal mais alto"));
        Assert.Empty(FalhasDeAmbiente(r, cena.Ambientes!));
    }

    [Fact]
    public void Coluna_Unica_Pedida_Com_Piso_Superior_Deslocado_Separa_O_Piso_Cujo_Eixo_Cairia_Em_Circulacao()
    {
        var cena = Deslocado();
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa, Modo = ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao });

        Assert.Contains(r.Plano.Alertas, a => a.Contains("ambiente sem aparelho"));
        // nada passa pela circulação do térreo (z < 2,9); o que sobra é o trecho que cruza o pavimento de cima (próximo teste)
        Assert.DoesNotContain(FalhasDeAmbiente(r, cena.Ambientes!), f => f.Ponto.Z < 2.9);
        // nenhuma coluna AF fica em x∈[4,8] ao passar pelo térreo (circulação)
        foreach (var c in Colunas(r))
        {
            double zMin = Math.Min(c.Pontos[0].Z, c.Pontos[^1].Z), zMax = Math.Max(c.Pontos[0].Z, c.Pontos[^1].Z);
            if (zMin < Z1 + 2.8)
                Assert.True(c.Pontos[0].X < 4.0 - 1e-9, $"'{c.Rotulo}' passa pela circulação do térreo em x={c.Pontos[0].X:F2}");
        }
    }

    [Fact]
    public void Coluna_Do_Piso_Baixo_Que_Cruza_O_Dormitorio_De_Cima_E_Denunciada_Pela_Auditoria()
    {
        // pavimentos deslocados: a descida do térreo (x≈2,5) atravessa o Dormitório do piso superior. Não há posição válida:
        // o plano sai, mas a auditoria rejeita o trecho com nome e ponto, em vez de passar em silêncio.
        var cena = Deslocado();
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });
        Assert.Equal(2, r.Pavimentos.Count);
        var falhas = FalhasDeAmbiente(r, cena.Ambientes!).ToList();
        Assert.Contains(falhas, f => f.Tipo == TipoFalhaPlano.AreaNaoHidraulica && f.Mensagem.Contains("Coluna AF - Piso 1"));
        Assert.DoesNotContain(falhas, f => f.Mensagem.Contains("Piso 2"));
    }

    // ---------- lado do aparelho com caixa (nunca o lado oposto da parede)
    [Theory]
    [InlineData(1.0)]    // aparelho voltado para +Y: ambiente em y>0, sacada em y<0
    public void Com_Caixa_Ramais_Do_Aparelho_Ficam_Do_Lado_Do_Ambiente_E_Nunca_Na_Sacada(double dirY)
    {
        var fx = new[] { Lav("a", 2.0, Z1, dirY), Chu("b", 3.0, Z1, dirY), Lav("c", 2.0, Z2, dirY), Chu("d", 3.0, Z2, dirY) };
        var amb = Andar(Z1, "Banheiro", 0, 4, "Circulação", 4, 8).Concat(Andar(Z2, "Banheiro suíte", 0, 4, "Dormitório", 4, 8)).ToList();
        var cena = new CenaHidraulica(fx, new[] { W("P1", 0, 8, Z1), W("P2", 0, 8, Z2) }, new List<ObstaculoCena>(), Z1, Ambientes: amb);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });

        var ramais = r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Piso", StringComparison.Ordinal));
        Assert.NotEmpty(ramais);
        // face da parede do lado da sacada: y = -0,075; nenhum ponto de ramal pode passar dela
        Assert.All(ramais.SelectMany(s => s.Pontos), p => Assert.True(p.Y >= -0.075 - 1e-6, $"ponto em y={p.Y:F3} do lado da sacada"));
        Assert.Empty(AuditorPlanoTracado.Auditar(r.Plano, ambientes: GeometriaAmbiente.MarcarHidraulicos(amb, fx)).Where(f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente));
    }

    [Fact]
    public void Com_Caixa_Aparelho_Voltado_Para_Menos_Y_Ramais_Ficam_Em_Menos_Y()
    {
        // espelhado: ambiente do banheiro em y<0, circulação em y>0
        var fx = new[] { Lav("a", 2.0, Z1, -1), Chu("b", 3.0, Z1, -1) };
        var amb = new List<AmbienteCena>
        {
            new("Banheiro", Ret(0, -3, 4, -0.075), false, Z1, Z1 + 2.8),
            new("Circulação", Ret(0, 0.075, 4, 3), false, Z1, Z1 + 2.8),
        };
        var cena = new CenaHidraulica(fx, new[] { W("P1", 0, 8, Z1) }, new List<ObstaculoCena>(), Z1, Ambientes: amb);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1.0, -2.0, 3.0, OrigemPontoCaixa.PontoClicado) });

        var ramais = r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Piso 1", StringComparison.Ordinal));
        Assert.NotEmpty(ramais);
        Assert.All(ramais.SelectMany(s => s.Pontos), p => Assert.True(p.Y <= 0.075 + 1e-6, $"ponto em y={p.Y:F3} do lado da circulação"));
    }

    // ---------- caixa não altera a cena de entrada
    [Fact]
    public void Gerar_Com_Caixa_Nao_Muda_Os_Ambientes_Da_Cena_Original()
    {
        var cena = Alinhado();
        var antes = cena.Ambientes!.Select(a => a.Hidraulico).ToList();
        GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });
        Assert.Equal(antes, cena.Ambientes!.Select(a => a.Hidraulico).ToList());
    }

    // ---------- auditoria do repositório: achado 1 (base rebaixada) e achado 6 (barrilete baixo)
    [Fact]
    public void Ambiente_Com_Base_Rebaixada_Continua_Hidraulico()
    {
        // banheiro com laje rebaixada: o ambiente começa 0,50 m abaixo do piso do aparelho
        var amb = new List<AmbienteCena> { new("Banheiro", Ret(0, 0, 4, 3), false, -0.5, 2.8) };
        var m = GeometriaAmbiente.MarcarHidraulicos(amb, new[] { Lav("a", 2.0, 0.0) });
        Assert.True(m![0].Hidraulico);
    }

    [Fact]
    public void Ambiente_Com_Base_Deslocada_Nao_Marca_O_Pavimento_De_Cima()
    {
        var amb = new List<AmbienteCena> { new("Dormitório", Ret(0, 0, 4, 3), false, 0.0, 3.0) };   // vai até o nível de cima
        var m = GeometriaAmbiente.MarcarHidraulicos(amb, new[] { Lav("c", 2.0, 3.0) });
        Assert.False(m![0].Hidraulico);
    }

    [Fact]
    public void Barrilete_Baixo_No_Meio_Do_Comodo_E_Falha_E_No_Forro_Nao_E()
    {
        var amb = Alinhado().Ambientes!;   // Circulação z∈[0; 2,8] sem aparelho
        PlanoDeTracado P(double z) => new(new[] { new SegmentoTracado("Barrilete - trecho 1", "Água Fria", 32, 0, new[] { new Ponto3(5, 1, z), new Ponto3(7, 1, z) }) },
            new List<string>(), Array.Empty<Ponto3>(), null, null);
        Assert.Contains(AuditorPlanoTracado.Auditar(P(1.0), ambientes: amb), f => f.Tipo == TipoFalhaPlano.AreaNaoHidraulica);
        Assert.DoesNotContain(AuditorPlanoTracado.Auditar(P(2.6), ambientes: amb), f => f.Tipo == TipoFalhaPlano.AreaNaoHidraulica);
    }

    [Fact]
    public void Tolerancia_De_Ambiente_E_Unica()
        => Assert.Equal(GeometriaAmbiente.ToleranciaPadraoM, 0.25);
}
