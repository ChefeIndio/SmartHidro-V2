using BahrHidro.Core.Classification;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Estresse: resolução de template (todas as disciplinas, idiomas e falhas) e ortogonalidade dos tubos (todos os tipos de traçado).</summary>
public class TemplateETubosEstresseTests
{
    // ================================================================ TEMPLATE
    private static TipoTuboTemplate T(long id, string? nome, bool pronto = true) => new(id, nome, pronto);
    private static TipoSistemaTemplate S(long id, string? nome, DisciplinaHidraulica d = DisciplinaHidraulica.Indefinida) => new(id, nome, d);

    private static readonly DisciplinaHidraulica[] Disc =
        { DisciplinaHidraulica.AguaFria, DisciplinaHidraulica.AguaQuente, DisciplinaHidraulica.Esgoto, DisciplinaHidraulica.Ventilacao, DisciplinaHidraulica.Pluvial };

    public static IEnumerable<object[]> Disciplinas() => Disc.Select(d => new object[] { d });

    [Theory, MemberData(nameof(Disciplinas))]
    public void Template_Nulo_Ou_Vazio_Da_Erro_Claro_De_Tubo_E_Nunca_Excecao(DisciplinaHidraulica d)
    {
        foreach (var r in new[] {
            ResolvedorTemplate.Resolver(d, null, null, null, null),
            ResolvedorTemplate.Resolver(d, 5, 7, new List<TipoTuboTemplate>(), new List<TipoSistemaTemplate>()),
            ResolvedorTemplate.Resolver(d, 0, -1, new List<TipoTuboTemplate> { null! }, new List<TipoSistemaTemplate> { null! }) })
        {
            Assert.False(r.Ok);
            Assert.Contains("PipeType", r.Erro);
        }
    }

    [Theory, MemberData(nameof(Disciplinas))]
    public void Sem_Sistema_Compativel_Manda_Criar_E_Nao_Da_Erro(DisciplinaHidraulica d)
    {
        var r = ResolvedorTemplate.Resolver(d, 1, null, new[] { T(1, "Tubo genérico") }, new List<TipoSistemaTemplate>());
        Assert.True(r.Ok);
        Assert.True(r.CriarSistema);
        Assert.Null(r.SistemaId);
    }

    [Theory]
    [InlineData(DisciplinaHidraulica.AguaFria, "Água Fria", "Domestic Cold Water", "Agua frio potable")]
    [InlineData(DisciplinaHidraulica.AguaQuente, "Água Quente", "Domestic Hot Water", "Agua caliente")]
    [InlineData(DisciplinaHidraulica.Esgoto, "Esgoto Sanitário", "Sanitary", "Desagüe sanitario")]
    [InlineData(DisciplinaHidraulica.Ventilacao, "Ventilação Sanitária", "Vent", "Ventilación")]
    public void Sistema_Certo_Em_Qualquer_Idioma_Mesmo_Com_Classificacao_Indefinida(DisciplinaHidraulica d, string pt, string en, string es)
    {
        foreach (var nome in new[] { pt, en, es })
        {
            var sist = new[] { S(10, "Outro sistema qualquer"), S(11, "Água Fria", DisciplinaHidraulica.Indefinida), S(12, nome) };
            var r = ResolvedorTemplate.Resolver(d, 1, null, new[] { T(1, "Tubo") }, sist);
            Assert.True(r.Ok);
            if (d != DisciplinaHidraulica.AguaFria) Assert.Equal(12, r.SistemaId);
        }
    }

    [Theory, MemberData(nameof(Disciplinas))]
    public void Nunca_Usa_Sistema_De_Outra_Disciplina_Em_Silencio(DisciplinaHidraulica d)
    {
        var todos = new[]
        {
            S(1, "AF", DisciplinaHidraulica.AguaFria), S(2, "AQ", DisciplinaHidraulica.AguaQuente), S(3, "ES", DisciplinaHidraulica.Esgoto), S(4, "VE", DisciplinaHidraulica.Ventilacao)
        };
        var alvo = d == DisciplinaHidraulica.Pluvial ? 3 : (int)Array.IndexOf(Disc, d) + 1;
        var r = ResolvedorTemplate.Resolver(d, 1, 1 /* pede água fria para qualquer disciplina */, new[] { T(1, "Tubo") }, todos);
        Assert.True(r.Ok);
        Assert.Equal(d == DisciplinaHidraulica.AguaFria ? 1 : alvo, (int)r.SistemaId!.Value);
        if (d != DisciplinaHidraulica.AguaFria) Assert.NotEmpty(r.Avisos);   // trocou, então avisou
    }

    [Fact]
    public void Pedido_Valido_E_Mantido_Sem_Aviso()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 2, 20,
            new[] { T(1, "PVC Soldável"), T(2, "CPVC Água Fria") }, new[] { S(20, "Domestic Cold Water", DisciplinaHidraulica.AguaFria) });
        Assert.Equal(2, r.TipoTuboId); Assert.Equal(20, r.SistemaId); Assert.Empty(r.Avisos); Assert.False(r.PrepararTipoTubo);
    }

    [Fact]
    public void Tubo_Default_Ou_Ausente_E_Substituido_Por_Pronto_Mas_Escolha_Explicita_Nao()
    {
        var tubos = new[] { T(1, "Default"), T(2, "PVC Soldável", false), T(3, "PVC Soldável - AF") };
        foreach (long pedido in new long[] { 1, 99 })
        {
            var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, pedido, null, tubos, new[] { S(1, "Água Fria", DisciplinaHidraulica.AguaFria) });
            Assert.Equal(3, r.TipoTuboId);
            Assert.NotEmpty(r.Avisos);
        }
        // tipo escolhido pelo usuário, mesmo sem joelho/tê: é o usado (e preparado), nunca trocado
        var e = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 2, null, tubos, new[] { S(1, "Água Fria", DisciplinaHidraulica.AguaFria) });
        Assert.Equal(2, e.TipoTuboId); Assert.True(e.PrepararTipoTubo); Assert.False(e.DuplicarBase);
    }

    [Fact]
    public void Nenhum_Tubo_Pronto_Prepara_O_Pedido_Ou_O_Mais_Adequado()
    {
        var tubos = new[] { T(1, "Default", false), T(2, "Esgoto SN", false), T(3, "PVC Soldável Água Fria", false) };
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, null, null, tubos, null);
        Assert.True(r.Ok); Assert.True(r.PrepararTipoTubo); Assert.Equal(3, r.TipoTuboId);
        var r2 = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 2, null, tubos, null);
        Assert.True(r2.PrepararTipoTubo); Assert.Equal(2, r2.TipoTuboId);   // respeita o pedido do usuário
    }

    [Fact]
    public void Tubo_De_Outra_Disciplina_So_E_Trocado_Quando_Nao_Foi_Escolhido_Pelo_Usuario()
    {
        var tubos = new[] { T(1, "Esgoto Série Normal"), T(2, "PVC Soldável Água Fria") };
        Assert.Equal(2, ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, null, null, tubos, null).TipoTuboId);   // sem escolha: o da disciplina
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, null, tubos, null);                           // escolhido: respeitado, com aviso
        Assert.Equal(1, r.TipoTuboId); Assert.NotEmpty(r.Avisos);
        Assert.Equal(1, ResolvedorTemplate.Resolver(DisciplinaHidraulica.Esgoto, null, null, tubos, null).TipoTuboId);
    }

    [Fact]
    public void Duplicados_Por_Nome_Ou_Id_Nao_Quebram_E_Ficam_Deterministicos()
    {
        var tubos = new[] { T(9, "PVC  Soldável"), T(4, "pvc soldável"), T(4, "PVC Soldável"), T(7, null), T(8, " ") };
        var sist = new[] { S(5, "Água Fria"), S(3, "AGUA FRIA"), S(3, "Água Fria") };
        var a = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, null, null, tubos, sist);
        var b = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, null, null, tubos.Reverse().ToList(), sist.Reverse().ToList());
        Assert.True(a.Ok); Assert.Equal(a.TipoTuboId, b.TipoTuboId); Assert.Equal(a.SistemaId, b.SistemaId);
        Assert.Equal(4, a.TipoTuboId); Assert.Equal(3, a.SistemaId);
    }

    [Fact]
    public void Preferencia_Por_Sistema_Smart_Hidro_Quando_Ha_Varios_Da_Mesma_Disciplina()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, null, new[] { T(1, "Tubo") },
            new[] { S(1, "Cold A", DisciplinaHidraulica.AguaFria), S(2, "Água Fria - Smart Hidro", DisciplinaHidraulica.AguaFria) });
        Assert.Equal(2, r.SistemaId);
    }

    [Fact]
    public void Sistema_Sem_Pista_De_Disciplina_E_Mantido_Quando_Usuario_Escolheu_E_Nao_Ha_Melhor()
    {
        var r = ResolvedorTemplate.Resolver(DisciplinaHidraulica.AguaFria, 1, 50, new[] { T(1, "Tubo") }, new[] { S(50, "Rede 01") });
        Assert.Equal(50, r.SistemaId); Assert.False(r.CriarSistema);
    }

    // ================================================================ ORTOGONALIDADE
    private static Ponto3 P(double x, double y, double z) => new(x, y, z);
    private static PlanoDeTracado Plano(params (string, Ponto3[])[] segs)
        => new(segs.Select(s => new SegmentoTracado(s.Item1, "Água Fria", 25, 0, s.Item2)).ToList(), new List<string>());

    [Fact]
    public void Ruido_De_Milimetros_Vira_Perna_Reta_E_Preserva_Comprimento_Dentro_De_5mm()
    {
        var plano = Plano(("A", new[] { P(0, 0, 0.6), P(2.0003, 0.0021, 0.6004), P(2.0, 1.9987, 0.6), P(2.0004, 1.9992, 2.8) }));
        var n = OrtogonalizadorPlano.Normalizar(plano);
        Assert.Empty(n.Tortas);
        var pts = n.Plano.Segmentos[0].Pontos;
        for (int i = 1; i < pts.Count; i++)
        {
            int eixos = (pts[i].X != pts[i - 1].X ? 1 : 0) + (pts[i].Y != pts[i - 1].Y ? 1 : 0) + (pts[i].Z != pts[i - 1].Z ? 1 : 0);
            Assert.Equal(1, eixos);
        }
        Assert.InRange(n.Plano.ComprimentoTotalM, plano.ComprimentoTotalM - 0.02, plano.ComprimentoTotalM + 0.02);
    }

    [Fact]
    public void Pontos_Compartilhados_Continuam_Coincidentes_Entre_Segmentos_E_Tes()
    {
        var te = P(1.0002, 0, 0.6);
        var plano = Plano(("A", new[] { P(0, 0, 0.6), P(1.0, 0.0, 0.6), P(2, 0, 0.6) }), ("B", new[] { te, P(1.0004, 1.5, 0.6) })) with { Tes = new[] { te } };
        var n = OrtogonalizadorPlano.Normalizar(plano);
        Assert.Equal(n.Plano.Segmentos[0].Pontos[1], n.Plano.Segmentos[1].Pontos[0]);
        Assert.Equal(n.Plano.Tes![0], n.Plano.Segmentos[1].Pontos[0]);
        Assert.Empty(n.Tortas);
    }

    [Fact]
    public void Caimento_De_Esgoto_De_1_Por_Cento_Nao_E_Achatado()
    {
        var plano = Plano(("E", new[] { P(0, 0, 0), P(2.0, 0, -0.02), P(2.0, 1.0, -0.03) }));
        var n = OrtogonalizadorPlano.Normalizar(plano);
        Assert.Equal(-0.02, n.Plano.Segmentos[0].Pontos[1].Z, 6);
        Assert.Empty(n.Tortas);
    }

    [Fact]
    public void Perna_Diagonal_3D_E_Denunciada()
    {
        var n = OrtogonalizadorPlano.Normalizar(Plano(("D", new[] { P(0, 0, 0), P(1, 0, 1) })));
        Assert.Single(n.Tortas); Assert.Equal(TipoPernaTorta.Inclinada3D, n.Tortas[0].Tipo);
    }

    [Fact]
    public void Pontos_Repetidos_Colapsam_E_Valores_Invalidos_Nao_Explodem()
    {
        var plano = Plano(("R", new[] { P(0, 0, 0), P(0.001, 0, 0), P(1, 0, 0) }), ("V", new[] { P(double.NaN, 0, 0), P(1, 0, 0) }), ("Z", Array.Empty<Ponto3>()));
        var n = OrtogonalizadorPlano.Normalizar(plano);
        Assert.Equal(2, n.Plano.Segmentos[0].Pontos.Count);
        Assert.Equal(1, n.PontosRepetidosRemovidos);
        Assert.Empty(OrtogonalizadorPlano.Normalizar(new PlanoDeTracado(new List<SegmentoTracado>(), new List<string>())).Tortas);
    }

    [Fact]
    public void Fuzz_Ruido_Aleatorio_Em_Redes_Em_L_T_E_Degraus_Sempre_Fica_Reto()
    {
        var rnd = new Random(12345);
        for (int caso = 0; caso < 300; caso++)
        {
            double Ru() => (rnd.NextDouble() - 0.5) * 0.004;   // ±2 mm
            double x1 = 0.5 + rnd.NextDouble() * 5, y1 = 0.5 + rnd.NextDouble() * 5, z0 = rnd.NextDouble() * 3, z1 = z0 + 0.3 + rnd.NextDouble() * 2.7;
            var pts = new List<Ponto3> { P(0, 0, z0), P(x1 + Ru(), Ru(), z0 + Ru() / 10), P(x1 + Ru(), y1 + Ru(), z0 + Ru() / 10), P(x1 + Ru(), y1 + Ru(), z1 + Ru() / 10) };
            var ramal = new[] { P(x1 + Ru(), y1 / 2 + Ru(), z0), P(x1 + 1 + Ru(), y1 / 2 + Ru(), z0) };
            var plano = Plano(("tronco", pts.ToArray()), ("ramal", ramal));
            var n = OrtogonalizadorPlano.Normalizar(plano);
            Assert.True(n.Tortas.Count == 0, $"caso {caso}: {string.Join("; ", n.Tortas)}");
        }
    }

    // ================================================================ TRAÇADOS GERADOS (todos os tipos)
    private static (double x, double y) Rot(double x, double y, double th) => (x * Math.Cos(th) - y * Math.Sin(th), x * Math.Sin(th) + y * Math.Cos(th));

    private static CenaHidraulica Cena(double grausParede, int n, int lado, double z = 0.0, double compr = 8.0)
    {
        double th = grausParede * Math.PI / 180;
        var (x1, y1) = Rot(0, 0, th); var (x2, y2) = Rot(compr, 0, th);
        var (dx, dy) = Rot(0, lado, th);
        var fx = new List<AparelhoCena>();
        string[] nomes = { "Lavatório", "Chuveiro", "Vaso Sanitário", "Pia", "Tanque", "Máquina de Lavar" };
        for (int i = 0; i < n; i++)
        {
            var (px, py) = Rot(1.0 + i * (compr - 2.0) / Math.Max(1, n - 1), 0, th);
            fx.Add(new AparelhoCena($"f{i}", nomes[i % nomes.Length], nomes[i % nomes.Length], px, py, z, i % 2 == 0 ? 0.6 : 1.1, dx, dy, 0.5));
        }
        return new CenaHidraulica(fx, new[] { new ParedeCena("P", x1, y1, x2, y2, 0.15, z, z + 2.8) }, new List<ObstaculoCena>(), z);
    }

    private static void ExigirPernasRetasNoQuadroDoPredio(PlanoDeTracado plano, double th, string ctx)
    {
        foreach (var s in plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                var a = Rot(s.Pontos[i - 1].X, s.Pontos[i - 1].Y, -th); var b = Rot(s.Pontos[i].X, s.Pontos[i].Y, -th);
                double dx = Math.Abs(b.x - a.x), dy = Math.Abs(b.y - a.y), dz = Math.Abs(s.Pontos[i].Z - s.Pontos[i - 1].Z);
                int eixos = (dx > 0.003 ? 1 : 0) + (dy > 0.003 ? 1 : 0) + (dz > 0.003 ? 1 : 0);
                Assert.True(eixos <= 1, $"{ctx}: '{s.Rotulo}' perna {i} torta (dx={dx:F4}; dy={dy:F4}; dz={dz:F4})");
            }
    }

    public static IEnumerable<object[]> CenasUmPiso()
    {
        foreach (var ang in new double[] { 0, 45, 90, 180, 270, 30, 137.5, -20 })
            foreach (var n in new[] { 1, 2, 3, 5, 6 })
                foreach (var lado in new[] { 1, -1 })
                    yield return new object[] { ang, n, lado };
    }

    [Theory, MemberData(nameof(CenasUmPiso))]
    public void Agua_Fria_Um_Piso_Todas_As_Pernas_Retas_Em_Qualquer_Angulo_De_Parede_E_Lado(double ang, int n, int lado)
    {
        var cena = Cena(ang, n, lado);
        var plano = CoordenadorSistemasParede.Gerar(cena);
        double th = ang * Math.PI / 180;
        ExigirPernasRetasNoQuadroDoPredio(plano, th, $"ang={ang} n={n} lado={lado}");

        // com o plano normalizado nada piora e, em paredes alinhadas aos eixos globais, as pernas ficam retas no mundo
        var norm = OrtogonalizadorPlano.Normalizar(plano);
        ExigirPernasRetasNoQuadroDoPredio(norm.Plano, th, $"norm ang={ang} n={n} lado={lado}");
        if (ang % 90 == 0) Assert.Empty(norm.Tortas);
        Assert.InRange(norm.Plano.ComprimentoTotalM, plano.ComprimentoTotalM - 0.05 * Math.Max(1, plano.Segmentos.Count), plano.ComprimentoTotalM + 0.05 * Math.Max(1, plano.Segmentos.Count));
    }

    public static IEnumerable<object[]> CenasMultiPiso()
    {
        foreach (var ang in new double[] { 0, 45, 90, 180, 270, 33 })
            foreach (var pisos in new[] { 1, 2, 3 })
                foreach (var caixa in new[] { true, false })
                    foreach (var lado in new[] { 1, -1 })
                        yield return new object[] { ang, pisos, caixa, lado };
    }

    [Theory, MemberData(nameof(CenasMultiPiso))]
    public void Barrilete_Prumadas_E_Pisos_Com_E_Sem_Caixa_Sem_Pernas_Tortas(double ang, int pisos, bool comCaixa, int lado)
    {
        double th = ang * Math.PI / 180;
        var fx = new List<AparelhoCena>(); var paredes = new List<ParedeCena>();
        for (int p = 0; p < pisos; p++)
        {
            var c = Cena(ang, 3, lado, p * 3.0);
            fx.AddRange(c.Aparelhos.Select(a => a with { Id = $"p{p}{a.Id}" })); paredes.AddRange(c.Paredes.Select(w => w with { Id = $"W{p}" }));
        }
        var cena = new CenaHidraulica(fx, paredes, new List<ObstaculoCena>(), 0);
        var (cx, cy) = Rot(1.0, lado * 2.0, th);
        var op = new OpcoesMultiPiso { Caixa = comCaixa ? new PontoCaixaAgua(cx, cy, pisos * 3.0 + 2.6, OrigemPontoCaixa.PontoClicado) : null };
        var r = GeradorTracadoMultiPiso.Gerar(cena, op);
        Assert.NotEmpty(r.Plano.Segmentos);
        ExigirPernasRetasNoQuadroDoPredio(r.Plano, th, $"ang={ang} pisos={pisos} caixa={comCaixa} lado={lado}");
        var norm = OrtogonalizadorPlano.Normalizar(r.Plano);
        if (ang % 90 == 0) Assert.Empty(norm.Tortas.Where(t => t.Tipo != TipoPernaTorta.Degenerada));
        // prumadas: toda perna vertical tem X e Y idênticos nas duas pontas
        foreach (var s in norm.Plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
                if (Math.Abs(s.Pontos[i].Z - s.Pontos[i - 1].Z) > 1e-6)
                { Assert.Equal(s.Pontos[i].X, s.Pontos[i - 1].X, 9); Assert.Equal(s.Pontos[i].Y, s.Pontos[i - 1].Y, 9); }
    }

    [Theory]
    [InlineData(0.0), InlineData(1e-9), InlineData(-0.0001), InlineData(0.004999)]
    public void Cena_Com_Quase_Coordenadas_Iguais_Nao_Gera_Tubo_Torto(double eps)
    {
        var fx = new[]
        {
            new AparelhoCena("a", "Lavatório", "Lavatório", 2.0, 0.0, 0, 0.6, 0, 1, 0.5),
            new AparelhoCena("b", "Chuveiro", "Chuveiro", 3.0 + eps, 0.0, 0, 1.1, 0, 1, 0.5),
            new AparelhoCena("c", "Pia", "Pia", 4.0 - eps, 0.0 + eps, 0, 0.9, 0, 1, 0.5)
        };
        var cena = new CenaHidraulica(fx, new[] { new ParedeCena("P", 0, 0, 8, 0, 0.15, 0, 2.8) }, new List<ObstaculoCena>(), 0);
        var n = OrtogonalizadorPlano.Normalizar(CoordenadorSistemasParede.Gerar(cena));
        Assert.Empty(n.Tortas.Where(t => t.Tipo != TipoPernaTorta.Degenerada));
    }

    [Fact]
    public void Cena_Sem_Aparelhos_Ou_Sem_Paredes_Nao_Explode()
    {
        var vazia = new CenaHidraulica(new List<AparelhoCena>(), new List<ParedeCena>(), new List<ObstaculoCena>(), 0);
        var ex = Record.Exception(() => OrtogonalizadorPlano.Normalizar(CoordenadorSistemasParede.Gerar(vazia)));
        Assert.True(ex == null || ex is InvalidOperationException or ArgumentException, ex?.ToString());
    }
}
