using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// v6.2 — defeitos vistos no Revit (banheiros geminados): vasos dos dois lados da mesma parede com a prumada no MESMO ponto (tubos
/// sobrepostos, "5 pontas em vez de 3"), aparelho do outro lado da coluna sem rede (o pé da coluna aceitava um só ramal), coluna de
/// válvula de descarga do lado errado da parede, barrilete em cadeia com voltas em "U" que se cruzavam, ponta de tubo solta.
/// </summary>
public class TracadoV62Tests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.12, 0, 2.7);

    /// <summary>Planta do usuário: dois BWC de 1,18 m com parede comum em x = 0; caixa d'água no alçapão, fora dos banheiros.</summary>
    private static CenaHidraulica BanheirosGeminados(bool valvula)
    {
        string catVaso = valvula ? "Bacia com válvula de descarga" : "Bacia sanitária com caixa acoplada";
        var ap = new List<AparelhoCena>
        {
            new("chu1", "Chuveiro 01", "Chuveiro", 0.20, 2.40, 0, 2.10, 1, 0, 0.4),
            new("vs1", "Vaso Sanitário 01", catVaso, -0.20, 1.55, 0, 0.30, -1, 0, 0.3),
            new("vs2", "Vaso Sanitário 02", catVaso, 0.20, 1.55, 0, 0.30, 1, 0, 0.3),
            new("lav1", "Lavatório 01", "Lavatório", 0.20, 0.45, 0, 0.60, 1, 0, 0.3),
        };
        var paredes = new List<ParedeCena> { W("comum", 0, 0, 0, 2.86), W("sul", -1.31, 0, 1.31, 0), W("norte", -1.31, 2.86, 1.31, 2.86), W("leste", 1.31, 0, 1.31, 2.86), W("oeste", -1.31, 0, -1.31, 2.86) };
        return new CenaHidraulica(ap, paredes, new List<ObstaculoCena>(), 0, 2.70);
    }

    private static readonly PontoCaixaAgua CaixaNoAlcapao = new(1.50, -0.70, 3.20, OrigemPontoCaixa.PontoClicado);

    [Fact]
    public void Banheiros_Geminados_Plano_Integro_Todos_Ligados()
    {
        var r = GeradorTracadoMultiPiso.Gerar(BanheirosGeminados(false), new OpcoesMultiPiso { Caixa = CaixaNoAlcapao });
        var falhas = AuditorPlanoTracado.Auditar(r.Plano);
        Assert.True(falhas.Count == 0, string.Join("\n", falhas.Select(f => f.Mensagem)));
        Assert.DoesNotContain(r.Plano.Alertas, a => a.Contains("sem caminho livre"));
        foreach (var id in new[] { "chu1", "vs1", "vs2", "lav1" })
            Assert.Contains(r.Plano.Segmentos, s => s.AparelhoId == id);
    }

    [Fact]
    public void Vasos_Geminados_No_Plano_Do_Ramal_Tem_Pontos_Simetricos_E_Retos()
    {
        // vasos na altura do ramal (0,30 m, padrão de banheiro): um tê para cada, simétricos em torno do ponto comum (±7,5 cm),
        // cada ponto sai reto da parede — nenhum tubo "desliza" à frente da parede nem se sobrepõe ao outro
        var r = GeradorTracadoMultiPiso.Gerar(BanheirosGeminados(false), new OpcoesMultiPiso { Caixa = CaixaNoAlcapao });
        var v1 = r.Plano.Segmentos.Single(s => s.AparelhoId == "vs1");
        var v2 = r.Plano.Segmentos.Single(s => s.AparelhoId == "vs2");
        Assert.Equal(2, v1.Pontos.Count);
        Assert.Equal(2, v2.Pontos.Count);
        Assert.Equal(0.0, v1.Pontos[^1].X, 6);
        Assert.Equal(0.0, v2.Pontos[^1].X, 6);
        Assert.InRange(Math.Abs(v1.Pontos[0].Y - 1.55), 0, 0.08);
        Assert.InRange(Math.Abs(v2.Pontos[0].Y - 1.55), 0, 0.08);
        Assert.True(Math.Abs(v1.Pontos[^1].Y - v2.Pontos[^1].Y) >= 0.15 - 1e-9);
        Assert.Empty(AuditorPlanoTracado.Auditar(r.Plano));
    }

    [Fact]
    public void Pe_Da_Coluna_Recebe_Ramais_Dos_Dois_Lados_Com_Te()
    {
        var r = GeradorTracadoMultiPiso.Gerar(BanheirosGeminados(false), new OpcoesMultiPiso { Caixa = CaixaNoAlcapao });
        var coluna = Assert.Single(r.Plano.Segmentos, s => s.Rotulo.StartsWith("Coluna AF", StringComparison.Ordinal));
        var pe = coluna.Pontos[^1];
        int chegam = r.Plano.Segmentos.Count(s => s.Rotulo.StartsWith("Piso 1 - ", StringComparison.Ordinal) &&
            (Igual(s.Pontos[0], pe) || Igual(s.Pontos[^1], pe)));
        Assert.InRange(chegam, 1, 2);                                              // ramal chega por um lado (cotovelo) ou pelos dois (tê)
        Assert.Contains(r.Plano.PontosDeTe, t => Igual(t, pe));
    }

    [Fact]
    public void Valvulas_De_Descarga_Geminadas_Cada_Coluna_Fica_Do_Seu_Lado_E_Nada_Se_Cruza()
    {
        var r = GeradorTracadoMultiPiso.Gerar(BanheirosGeminados(true), new OpcoesMultiPiso { Caixa = CaixaNoAlcapao });
        var falhas = AuditorPlanoTracado.Auditar(r.Plano);
        Assert.True(falhas.Count == 0, string.Join("\n", falhas.Select(f => f.Mensagem)));
        // a perna de cada vaso nunca atravessa para o banheiro vizinho (x do lado oposto ao do vaso)
        foreach (var (id, sinal) in new[] { ("vs1", -1), ("vs2", 1) })
            foreach (var s in r.Plano.Segmentos.Where(s => s.AparelhoId == id))
                Assert.All(s.Pontos, p => Assert.True(p.X * sinal >= -1e-6, $"'{s.Rotulo}' passa para o outro lado da parede em x = {p.X:F2}"));
        Assert.Equal(2, r.Plano.Segmentos.Count(s => s.Rotulo.StartsWith("Descarga exclusiva - coluna", StringComparison.Ordinal)));
    }

    [Fact]
    public void Barrilete_Em_Arvore_Com_Colunas_Alinhadas_Passa_Reto_Pelos_Tes()
    {
        var colunas = new[] { ("a", 0.0, 0.0), ("b", 1.0, 0.0), ("c", 2.0, 0.0) };
        var r = RoteadorBarrilete.Rotear(new Ponto3(-0.6, 0.0, 3.0), colunas, (-1.1, 0.0));
        Assert.Empty(r.NaoLigadas);
        Assert.Equal(2, r.Tes.Count);                                              // tê no topo de a e de b; c é a ponta (joelho)
        var plano = new PlanoDeTracado(r.Trechos.Select((t, i) => new SegmentoTracado($"B{i}", "Água Fria", 40, 0, t)).ToList(), Array.Empty<string>(), r.Tes);
        Assert.DoesNotContain(VerificadorColisoes.Verificar(plano.Segmentos), c => c.Tipo == TipoConflito.Sobreposicao);
    }

    [Fact]
    public void Barrilete_Nao_Raspa_No_Topo_De_Coluna_Por_Onde_Nao_Passa()
    {
        // coluna b a 3 cm da reta que liga a raiz à coluna c: antes o barrilete passava encostado nela
        var colunas = new[] { ("b", 1.0, 0.03), ("c", 2.0, 0.0) };
        var r = RoteadorBarrilete.Rotear(new Ponto3(0.0, 0.0, 3.0), colunas, (-0.5, 0.0));
        foreach (var t in r.Trechos)
            for (int i = 1; i < t.Count; i++)
            {
                bool termina = Igual2(t[i - 1], 1.0, 0.03) || Igual2(t[i], 1.0, 0.03);
                double d = VerificadorColisoes.DistanciaSegmentos(t[i - 1], t[i], new Ponto3(1.0, 0.03, 0), new Ponto3(1.0, 0.03, 3.0), out _);
                Assert.True(termina || d >= RoteadorBarrilete.FolgaColunaM - 1e-6, $"barrilete a {d:F3} m do topo da coluna b");
            }
    }

    [Fact]
    public void Barrilete_Nunca_Tem_Pedaco_Menor_Que_015_Entre_Conexoes()
    {
        // colunas quase alinhadas (8 cm): a árvore desvia em vez de criar um "jogo" de 8 cm entre dois joelhos
        var colunas = new[] { ("a", 1.0, 0.0), ("b", 1.08, 1.0) };
        var r = RoteadorBarrilete.Rotear(new Ponto3(0.0, 0.0, 3.0), colunas, (-0.5, 0.0));
        Assert.Empty(r.NaoLigadas);
        foreach (var t in r.Trechos)
            for (int i = 1; i < t.Count; i++)
                Assert.True(ComprimentoMinimoTrecho.Comprimento(t[i - 1], t[i]) >= ComprimentoMinimoTrecho.MinimoM - 1e-6);
    }

    [Fact]
    public void Simulacao_De_120_Casas_Quase_Sem_Defeito_Topologico()
    {
        // "rodar o Smart Hidro" em 120 plantas sorteadas (1–2 pavimentos, 1–3 ambientes, aparelhos em paredes ao acaso):
        // antes desta versão 39% dos planos tinham ponta solta, tê sem corrida reta, tubo sobreposto ou cruzado
        int defeituosos = 0, total = 120;
        for (int seed = 0; seed < total; seed++)
        {
            var (cena, caixa) = CasaSorteada(seed);
            var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = caixa });
            var graves = AuditorPlanoTracado.Auditar(r.Plano).Where(f => f.Tipo is TipoFalhaPlano.PontaSolta or TipoFalhaPlano.ExcessoDePontas
                or TipoFalhaPlano.Sobreposicao or TipoFalhaPlano.Cruzamento or TipoFalhaPlano.TeSemCorrida).ToList();
            if (graves.Count > 0) defeituosos++;
        }
        Assert.True(defeituosos <= total * 0.08, $"{defeituosos} de {total} planos com defeito topológico grave");
    }

    [Fact]
    public void Auditor_Acusa_Ponta_Solta_E_Quatro_Tubos_No_Mesmo_Ponto()
    {
        var o = new Ponto3(0, 0, 0);
        var segs = new List<SegmentoTracado>
        {
            new("A", "Água Fria", 25, 0, new[] { new Ponto3(-1, 0, 0), o }),
            new("B", "Água Fria", 25, 0, new[] { o, new Ponto3(1, 0, 0) }),
            new("C", "Água Fria", 25, 0, new[] { o, new Ponto3(0, 1, 0) }),
            new("D", "Água Fria", 25, 0, new[] { o, new Ponto3(0, -1, 0) }),
        };
        var f = AuditorPlanoTracado.Auditar(new PlanoDeTracado(segs, Array.Empty<string>(), new[] { o }));
        Assert.Contains(f, x => x.Tipo == TipoFalhaPlano.ExcessoDePontas);
        Assert.Contains(f, x => x.Tipo == TipoFalhaPlano.PontaSolta);
    }

    private static bool Igual(Ponto3 a, Ponto3 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(a.Z - b.Z) < 1e-6;
    private static bool Igual2(Ponto3 a, double x, double y) => Math.Abs(a.X - x) < 1e-6 && Math.Abs(a.Y - y) < 1e-6;

    internal static (CenaHidraulica Cena, PontoCaixaAgua Caixa) CasaSorteada(int seed)
    {
        var tipos = new (string Nome, string Cat, double H, double Peso)[] {
            ("Lavatório","Lavatório",0.60,0.3), ("Chuveiro","Chuveiro",2.10,0.4), ("Vaso Sanitário","Bacia sanitária com caixa acoplada",0.30,0.3),
            ("Bacia VD","Bacia com válvula de descarga",1.10,32), ("Bacia VD baixa","Bacia com válvula de descarga",0.30,32),
            ("Pia","Pia de cozinha",1.10,0.7), ("Tanque","Tanque",1.00,0.7), ("Máquina de lavar","Máquina de lavar roupa",0.90,1.0), ("Ducha higiênica","Ducha higiênica",0.50,0.4) };
        var rnd = new Random(seed);
        int pisos = rnd.NextDouble() < 0.35 ? 2 : 1;
        bool alinhado = rnd.NextDouble() < 0.6;
        var paredes = new List<ParedeCena>(); var ap = new List<AparelhoCena>();
        int idc = 0;
        for (int f = 0; f < pisos; f++)
        {
            double z = f * 3.0, ox = alinhado ? 0 : f * rnd.Next(2, 5);
            int salas = rnd.Next(1, 4); double x = ox, prof = 2.0 + rnd.NextDouble();
            paredes.Add(new($"S{f}", ox, 0, ox + 10, 0, 0.12, z, z + 2.7)); paredes.Add(new($"N{f}", ox, prof, ox + 10, prof, 0.12, z, z + 2.7));
            for (int s = 0; s < salas; s++)
            {
                double w = Math.Round(1.2 + rnd.NextDouble() * 1.8, 2);
                paredes.Add(new($"V{f}{s}", x, 0, x, prof, 0.12, z, z + 2.7));
                int nf = rnd.Next(1, 5);
                for (int k = 0; k < nf; k++)
                {
                    var t = tipos[rnd.Next(tipos.Length)];
                    int lado = rnd.Next(4); double px, py, dx, dy, off = 0.15 + rnd.NextDouble() * 0.15;
                    switch (lado)
                    {
                        case 0: px = x + off; py = 0.3 + rnd.NextDouble() * (prof - 0.6); dx = 1; dy = 0; break;
                        case 1: px = x + w - off; py = 0.3 + rnd.NextDouble() * (prof - 0.6); dx = -1; dy = 0; break;
                        case 2: px = x + 0.3 + rnd.NextDouble() * (w - 0.6); py = off; dx = 0; dy = 1; break;
                        default: px = x + 0.3 + rnd.NextDouble() * (w - 0.6); py = prof - off; dx = 0; dy = -1; break;
                    }
                    ap.Add(new($"a{idc++}", $"{t.Nome} {idc:00}", t.Cat, Math.Round(px, 2), Math.Round(py, 2), z, t.H, dx, dy, t.Peso));
                }
                x += w;
            }
            paredes.Add(new($"V{f}fim", x, 0, x, prof, 0.12, z, z + 2.7));
        }
        var filtrados = new List<AparelhoCena>();
        foreach (var a in ap)
            if (!filtrados.Any(b => Math.Abs(b.CotaPisoM - a.CotaPisoM) < 0.5 && Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < 0.35)) filtrados.Add(a);
        var cena = new CenaHidraulica(filtrados, paredes, new List<ObstaculoCena>(), 0, 2.7);
        double cx = rnd.NextDouble() * 6 - 1, cy = rnd.NextDouble() * 4 - 1;
        return (cena, new PontoCaixaAgua(cx, cy, (pisos - 1) * 3.0 + 3.2, OrigemPontoCaixa.PontoClicado));
    }
}
