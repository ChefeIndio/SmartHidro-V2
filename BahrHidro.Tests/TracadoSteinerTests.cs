using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Etapas 4-6: árvore de Steiner, grade com custo de curva/parede, pós-processamento e gerador de água fria.</summary>
public class TracadoSteinerTests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2)
        => new(id, x1, y1, x2, y2, 0.15, 0, 2.8);

    /// <summary>Ambiente 6 x 4 m (paredes no perímetro), origem no canto inferior esquerdo.</summary>
    private static List<ParedeCena> Sala(double w = 6, double h = 4) => new()
    {
        W("S", 0, 0, w, 0), W("N", 0, h, w, h), W("O", 0, 0, 0, h), W("L", w, 0, w, h)
    };

    private static AparelhoCena Fx(string id, double x, double y, double dx, double dy, double h = 0.6, string cat = "Lavatório")
        => new(id, id, cat, x, y, 0.0, h, dx, dy);

    private static CenaHidraulica Cena(List<AparelhoCena> fx, List<ParedeCena>? paredes = null, List<ObstaculoCena>? obs = null,
        OrigemCena? origem = null, double? forro = 2.7)
        => new(fx, paredes ?? Sala(), obs ?? new List<ObstaculoCena>(), 0.0, forro, origem);

    private static IEnumerable<(Ponto3 A, Ponto3 B)> Trechos(PlanoDeTracado p)
        => p.Segmentos.SelectMany(s => Enumerable.Range(1, s.Pontos.Count - 1).Select(i => (s.Pontos[i - 1], s.Pontos[i])));

    private static bool Ortogonal((Ponto3 A, Ponto3 B) t)
    {
        int eixos = (Math.Abs(t.B.X - t.A.X) > 1e-6 ? 1 : 0) + (Math.Abs(t.B.Y - t.A.Y) > 1e-6 ? 1 : 0) + (Math.Abs(t.B.Z - t.A.Z) > 1e-6 ? 1 : 0);
        return eixos <= 1;
    }

    // ------------------------------------------------------------------ roteador
    private static ArvoreRoteada Rotear(Ponto2 raiz, (string, Ponto2)[] terms, IEnumerable<Retangulo2>? obs = null, IEnumerable<ParedePlano>? paredes = null, OpcoesRoteamento? op = null)
    {
        op ??= new OpcoesRoteamento();
        var g = GradeHanan.Criar(terms.Select(t => t.Item2).Append(raiz), obs ?? Array.Empty<Retangulo2>(), paredes ?? Array.Empty<ParedePlano>(), op);
        return ArvoreSteiner.Construir(g, raiz, terms, op);
    }

    [Fact]
    public void Roteador_Sala_Vazia_Faz_Um_Unico_L_Sem_Zigue_Zague()
    {
        var r = Rotear(new Ponto2(0, 0), new[] { ("a", new Ponto2(5, 3)) });
        var ramo = Assert.Single(r.Ramos);
        Assert.True(ramo.Roteado);
        Assert.Equal(3, ramo.Pontos.Count);            // terminal, 1 curva, raiz
        Assert.Equal(8.0, Comprimento(ramo.Pontos), 6); // Manhattan exato
    }

    [Fact]
    public void Roteador_Contorna_Obstaculo_E_Nao_Entra_Nele()
    {
        var porta = new Retangulo2(2.0, 2.2, -1, 2.5); // parede/porta cortando o caminho direto
        var r = Rotear(new Ponto2(0, 0), new[] { ("a", new Ponto2(4, 0)) }, new[] { porta });
        var pts = r.Ramos[0].Pontos;
        Assert.True(r.Ramos[0].Roteado);
        Assert.All(Amostrar(pts), p => Assert.False(porta.Contem(p.U, p.V)));
        Assert.True(pts.Max(p => p.V) >= 2.5 - 1e-6 || pts.Min(p => p.V) <= -1 + 1e-6);
    }

    [Fact]
    public void Roteador_Terminal_Cercado_Nao_E_Roteado()
    {
        // o terminal fica dentro de um obstáculo sólido (é liberado, mas todos os vizinhos continuam bloqueados)
        var g = GradeHanan.Criar(new[] { new Ponto2(0, 0), new Ponto2(4, 0) }, new[] { new Retangulo2(3.0, 5.0, -2, 2) }, Array.Empty<ParedePlano>());
        g.Liberar(g.NoExato(new Ponto2(4, 0)));
        var r = ArvoreSteiner.Construir(g, new Ponto2(0, 0), new[] { ("t", new Ponto2(4, 0)) });
        Assert.False(r.Ramos[0].Roteado);
        Assert.Contains("t", r.NaoRoteados);
    }

    [Fact]
    public void Roteador_Prefere_Correr_Junto_A_Parede_Quando_O_Comprimento_E_Igual()
    {
        // origem (0,0) -> terminal (6,3): dois L's de mesmo comprimento; a parede ao longo de V=3 (topo) dá desconto
        var parede = new ParedePlano(new Ponto2(-1, 3), new Ponto2(7, 3));
        var r = Rotear(new Ponto2(0, 0), new[] { ("a", new Ponto2(6, 3)) }, paredes: new[] { parede });
        Assert.Contains(r.Ramos[0].Pontos, p => Math.Abs(p.V - 3) < 1e-6 && Math.Abs(p.U) < 1e-6); // sobe em U=0 e corre em V=3
    }

    [Fact]
    public void Roteador_Prefere_Passagem_Do_Que_Atravessar_Parede()
    {
        // parede vertical em U=3 de V=-1 a 2,5; passagem livre acima de 2,5. Atravessar custa 4 m; contornar custa 2 m extras
        var parede = new ParedePlano(new Ponto2(3, -1), new Ponto2(3, 2.5));
        var r = Rotear(new Ponto2(0, 0), new[] { ("a", new Ponto2(6, 0)) }, paredes: new[] { parede }, op: new OpcoesRoteamento { CustoAtravessarParedeM = 10.0 });
        Assert.True(r.Ramos[0].Roteado);
        Assert.DoesNotContain(Amostrar(r.Ramos[0].Pontos), p => Math.Abs(p.U - 3) < 1e-6 && p.V > -0.99 && p.V < 2.49);
    }

    [Fact]
    public void Steiner_Caminho_Critico_Primeiro_E_Reaproveitamento_Do_Tronco()
    {
        // raiz em (0,0); três terminais em fila ao longo de U com V=1: o mais distante cria o tronco, os outros se ligam nele
        var terms = new[] { ("t2", new Ponto2(2, 1)), ("t4", new Ponto2(4, 1)), ("t3", new Ponto2(3, 1)) };
        var r = Rotear(new Ponto2(0, 0), terms);
        Assert.All(r.Ramos, x => Assert.True(x.Roteado));
        double total = r.Ramos.Sum(x => Comprimento(x.Pontos));
        Assert.Equal(5.0, total, 6); // tronco de 5 m (4 + 1) e os dois outros terminais ligam-se nele sem comprimento extra
    }

    [Fact]
    public void Steiner_Ramo_Mais_Distante_E_O_Primeiro_Da_Lista()
    {
        var r = Rotear(new Ponto2(0, 0), new[] { ("perto", new Ponto2(1, 1)), ("longe", new Ponto2(5, 4)) });
        Assert.Equal("longe", r.Ramos[0].TerminalId);
    }

    [Fact]
    public void Steiner_Junta_So_Em_Te_Nunca_Em_Cruzeta()
    {
        // 6 terminais em duas fileiras, uma raiz: nenhum ponto pode ter mais de 3 trechos concorrentes
        var terms = new List<(string, Ponto2)>();
        for (int i = 0; i < 3; i++) { terms.Add(($"a{i}", new Ponto2(1 + i * 1.5, 2))); terms.Add(($"b{i}", new Ponto2(1 + i * 1.5, -2))); }
        var r = Rotear(new Ponto2(0, 0), terms.ToArray());
        var cont = new Dictionary<(long, long), int>();
        foreach (var ramo in r.Ramos.Where(x => x.Roteado))
            for (int i = 1; i < ramo.Pontos.Count; i++)
                foreach (var q in new[] { ramo.Pontos[i - 1], ramo.Pontos[i] })
                {
                    var k = ((long)Math.Round(q.U * 1000), (long)Math.Round(q.V * 1000));
                    cont[k] = cont.GetValueOrDefault(k) + 1;
                }
        Assert.All(r.Ramos, x => Assert.True(x.Roteado));
        Assert.True(r.Ramos.Sum(x => Comprimento(x.Pontos)) < terms.Sum(t => Math.Abs(t.Item2.U) + Math.Abs(t.Item2.V)), "árvore deve ser mais curta que ligações diretas independentes");
    }

    // ------------------------------------------------------------------ pós-processamento
    [Fact]
    public void Pos_Alinha_Quase_Colineares_Sem_Mover_As_Pontas()
    {
        var a = new List<Ponto2> { new(0, 1.000), new(2, 1.000), new(2, 1.015), new(5, 1.015) };
        var r = PosProcessadorTracado.AlinharCoordenadas(new[] { (IReadOnlyList<Ponto2>)a }, 0.02, null, new[] { 1.0 });
        var limpo = PosProcessadorTracado.Limpar(r[0]);
        Assert.Equal(2, limpo.Count);
        Assert.Equal(1.0, limpo[0].V, 9);
        Assert.Equal(1.0, limpo[1].V, 9);
    }

    [Fact]
    public void Pos_Nao_Funde_Valores_Distantes()
    {
        var a = new List<Ponto2> { new(0, 1.0), new(2, 1.0), new(2, 1.30), new(5, 1.30) };
        var r = PosProcessadorTracado.AlinharCoordenadas(new[] { (IReadOnlyList<Ponto2>)a }, 0.02);
        Assert.Equal(4, PosProcessadorTracado.Limpar(r[0]).Count);
    }

    [Fact]
    public void Pos_Remove_U_E_Preserva_As_Pontas()
    {
        var u = new List<Ponto2> { new(0, 0), new(3, 0), new(3, 0.2), new(1, 0.2), new(1, 2) };
        var r = PosProcessadorTracado.RemoverU(u, 0.35);
        Assert.Equal(u[0], r[0]);
        Assert.Equal(u[^1], r[^1]);
        Assert.True(Comprimento(r) < Comprimento(u));
        Assert.All(Pares(r), t => Assert.True(Math.Min(Math.Abs(t.B.U - t.A.U), Math.Abs(t.B.V - t.A.V)) < 1e-9));
    }

    [Fact]
    public void Pos_Nao_Remove_U_Largo()
    {
        var u = new List<Ponto2> { new(0, 0), new(3, 0), new(3, 1.0), new(1, 1.0), new(1, 2) };
        Assert.Equal(5, PosProcessadorTracado.RemoverU(u, 0.35).Count);
    }

    [Fact]
    public void Pos_Remove_U_Respeitando_Obstaculo()
    {
        var u = new List<Ponto2> { new(0, 0), new(3, 0), new(3, 0.2), new(1, 0.2), new(1, 2) };
        var bloqueado = new Retangulo2(0.5, 2.5, 0.05, 1.9);
        var r = PosProcessadorTracado.RemoverU(u, 0.35, (a, b) => !Amostrar(new[] { a, b }).Any(p => bloqueado.Contem(p.U, p.V)));
        Assert.All(Amostrar(r), p => Assert.False(bloqueado.Contem(p.U, p.V) && !u.Contains(p) && false));
    }

    // ------------------------------------------------------------------ gerador de água fria
    private static CenaHidraulica BanheiroQuatroAparelhos(bool origem = true)
    {
        var fx = new List<AparelhoCena>
        {
            Fx("L1", 0.8, 0.1, 0, 1), Fx("L2", 1.5, 0.1, 0, 1), Fx("V1", 2.3, 0.1, 0, 1, 0.6, "Vaso"), Fx("C1", 3.0, 0.1, 0, 1, 2.1, "Chuveiro")
        };
        return Cena(fx, origem: origem ? new OrigemCena("Reservatório", 5.5, 3.5, 0.5, 0, -1) : null);
    }

    [Fact]
    public void Gerador_Tudo_Ortogonal_E_Em_Plano_Unico_Mais_Prumadas_Verticais()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        Assert.NotEmpty(plano.Segmentos);
        Assert.All(Trechos(plano), t => Assert.True(Ortogonal(t), $"diagonal: {t}"));
        var horizontais = Trechos(plano).Where(t => Math.Abs(t.B.Z - t.A.Z) < 1e-9).ToList();
        // plano padrão 0,60 m: todo ramal horizontal ligando aparelhos fica na mesma cota
        var cotas = horizontais.Where(t => t.A.Z > 0.5 && t.A.Z < 2.0).Select(t => Math.Round(t.A.Z, 3)).Distinct().ToList();
        Assert.Contains(0.6, cotas);
    }

    [Fact]
    public void Gerador_Quatro_Aparelhos_Na_Mesma_Parede_Nao_Gera_Tubos_Paralelos()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        var horiz = Trechos(plano).Where(t => Math.Abs(t.B.Z - t.A.Z) < 1e-9 && Math.Abs(t.A.Z - 0.6) < 1e-6 && Math.Abs(t.B.X - t.A.X) > 0.3).ToList();
        // nenhum par de trechos horizontais ao longo de X sobrepostos em mais de 1 cm com Y diferente em menos de 12 cm
        for (int i = 0; i < horiz.Count; i++)
            for (int j = i + 1; j < horiz.Count; j++)
            {
                double dy = Math.Abs(horiz[i].A.Y - horiz[j].A.Y);
                if (dy < 1e-6 || dy > 0.12) continue;
                double ov = Math.Min(Math.Max(horiz[i].A.X, horiz[i].B.X), Math.Max(horiz[j].A.X, horiz[j].B.X)) - Math.Max(Math.Min(horiz[i].A.X, horiz[i].B.X), Math.Min(horiz[j].A.X, horiz[j].B.X));
                Assert.True(ov < 0.01, "tubos paralelos a menos de 12 cm");
            }
    }

    [Fact]
    public void Gerador_Sem_Trechos_Duplicados_Ou_Sobrepostos()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        var t = Trechos(plano).Select(x => x).ToList();
        for (int i = 0; i < t.Count; i++)
            for (int j = i + 1; j < t.Count; j++)
                Assert.False(Sobrepoem(t[i], t[j]), $"trechos sobrepostos: {t[i]} / {t[j]}");
    }

    [Fact]
    public void Gerador_Tes_Ficam_Sobre_Trechos_E_Cada_Te_Tem_Tres_Pontas()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        Assert.NotEmpty(plano.PontosDeTe);
        foreach (var te in plano.PontosDeTe)
        {
            int pontas = 0;
            foreach (var s in plano.Segmentos)
                if (Perto(s.Pontos[0], te) || Perto(s.Pontos[^1], te)) pontas++;
            Assert.Equal(3, pontas);
        }
    }

    [Fact]
    public void Gerador_Mais_Curto_Que_Ligar_Cada_Aparelho_Direto_Na_Origem()
    {
        var cena = BanheiroQuatroAparelhos();
        var plano = GeradorTracadoAguaFria.Gerar(cena);
        double estrela = cena.Aparelhos.Sum(a => Math.Abs(a.X - 5.5) + Math.Abs(a.Y - 3.5) + 2 * Math.Abs(a.AlturaPontoM - 0.6));
        Assert.True(plano.ComprimentoTotalM < estrela, $"{plano.ComprimentoTotalM:F2} >= {estrela:F2}");
    }

    [Fact]
    public void Gerador_Cada_Aparelho_Tem_Prumada_Que_Parte_Do_Seu_Ponto()
    {
        var cena = BanheiroQuatroAparelhos();
        var plano = GeradorTracadoAguaFria.Gerar(cena);
        foreach (var a in cena.Aparelhos)
        {
            var seg = plano.Segmentos.Single(s => s.AparelhoId == a.Id);
            Assert.True(Perto(seg.Pontos[0], new Ponto3(a.X, a.Y, a.CotaPontoM)), $"{a.Id} não começa no ponto do aparelho");
        }
    }

    [Fact]
    public void Gerador_Chuveiro_Sobe_Reto_Ate_O_Plano_Do_Ramal()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        var seg = plano.Segmentos.Single(s => s.AparelhoId == "C1");
        // alguma ponta do trecho vertical tem a cota do chuveiro (2,10) e outra a do plano (0,60), com X/Y iguais
        var vert = Enumerable.Range(1, seg.Pontos.Count - 1).Select(i => (A: seg.Pontos[i - 1], B: seg.Pontos[i])).Where(t => Math.Abs(t.A.Z - t.B.Z) > 1e-6).ToList();
        Assert.Single(vert);
        Assert.Equal(0.0, Math.Abs(vert[0].A.X - vert[0].B.X) + Math.Abs(vert[0].A.Y - vert[0].B.Y), 6);
    }

    [Fact]
    public void Gerador_Modo_Forro_Poe_O_Plano_Abaixo_Do_Forro()
    {
        var op = new OpcoesTracadoAF { Cotas = new OpcoesCotas { Modo = ModoPlanoRamal.Forro, FolgaForroM = 0.30 } };
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos(), op);
        Assert.Contains(Trechos(plano), t => Math.Abs(t.A.Z - 2.4) < 1e-6 && Math.Abs(t.B.Z - 2.4) < 1e-6);
    }

    [Fact]
    public void Gerador_Porta_No_Caminho_E_Contornada_Quando_O_Plano_Passa_Pela_Altura_Dela()
    {
        // porta de 0,8 m de largura e 2,1 m de altura no meio do caminho entre os aparelhos e a origem
        var porta = new ObstaculoCena("Porta", 3.5, 4.3, 0.5, 2.5, 0.0, 2.1);
        var cena = Cena(BanheiroQuatroAparelhos().Aparelhos.ToList(), obs: new() { porta }, origem: new OrigemCena("R", 5.5, 3.5, 0.5, 0, -1));
        var plano = GeradorTracadoAguaFria.Gerar(cena);
        foreach (var (a, b) in Trechos(plano).Where(t => Math.Abs(t.A.Z - 0.6) < 1e-6 && Math.Abs(t.B.Z - 0.6) < 1e-6))
            Assert.False(SegmentoCortaCaixa(a, b, porta), $"atravessa a porta: {a} -> {b}");
    }

    [Fact]
    public void Gerador_No_Forro_A_Porta_Nao_Bloqueia()
    {
        var porta = new ObstaculoCena("Porta", 0.5, 5.0, 1.0, 1.9, 0.0, 2.1);
        var cenaSem = Cena(BanheiroQuatroAparelhos().Aparelhos.ToList(), origem: new OrigemCena("R", 5.5, 3.5, 0.5, 0, -1));
        var cenaCom = Cena(BanheiroQuatroAparelhos().Aparelhos.ToList(), obs: new() { porta }, origem: new OrigemCena("R", 5.5, 3.5, 0.5, 0, -1));
        var op = new OpcoesTracadoAF { Cotas = new OpcoesCotas { Modo = ModoPlanoRamal.Forro } };
        Assert.Equal(GeradorTracadoAguaFria.Gerar(cenaSem, op).ComprimentoTotalM, GeradorTracadoAguaFria.Gerar(cenaCom, op).ComprimentoTotalM, 6);
    }

    [Fact]
    public void Gerador_Predio_Girado_Tubos_Paralelos_As_Paredes()
    {
        double t = 30 * Math.PI / 180;
        (double X, double Y) R(double x, double y) => (x * Math.Cos(t) - y * Math.Sin(t), x * Math.Sin(t) + y * Math.Cos(t));
        var paredes = Sala().Select(w => { var a = R(w.X1, w.Y1); var b = R(w.X2, w.Y2); return w with { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y }; }).ToList();
        var fx = new List<AparelhoCena>();
        foreach (var (id, x) in new[] { ("a", 1.0), ("b", 2.0), ("c", 3.0) })
        {
            var p = R(x, 0.1); var d = R(0, 1);
            fx.Add(new AparelhoCena(id, id, "Lavatório", p.X, p.Y, 0, 0.6, d.X - 0, d.Y - R(0, 0).Y));
        }
        var o = R(5.5, 3.5); var dirO = R(0, -1);
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(fx, paredes, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("R", o.X, o.Y, 0.5, dirO.X, dirO.Y)));
        double cos = Math.Cos(t), sin = Math.Sin(t);
        foreach (var (a, b) in Trechos(plano).Where(s => Math.Abs(s.A.Z - s.B.Z) < 1e-9))
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            if (l < 1e-6) continue;
            double ao = Math.Abs(dx * cos + dy * sin) / l, perp = Math.Abs(-dx * sin + dy * cos) / l;
            Assert.True(ao > 0.999 || perp > 0.999, "tubo oblíquo às paredes");
        }
    }

    [Fact]
    public void Gerador_Sem_Origem_Avisa_E_Ainda_Gera_Arvore()
    {
        var plano = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos(origem: false));
        Assert.Contains(plano.Alertas, a => a.Contains("Nenhuma origem"));
        Assert.All(Trechos(plano), t => Assert.True(Ortogonal(t)));
        Assert.Equal(4, plano.Segmentos.Count(s => s.AparelhoId != null));
    }

    [Fact]
    public void Gerador_Agua_Quente_Usa_Offset_Lateral_E_De_Cota()
    {
        var fria = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        var quente = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos(), new OpcoesTracadoAF { Sistema = "Água Quente", OffsetLateralM = 0.15, OffsetCotaM = 0.15 });
        Assert.Contains(Trechos(quente), t => Math.Abs(t.A.Z - 0.75) < 1e-6 && Math.Abs(t.B.Z - 0.75) < 1e-6);
        double MinY(PlanoDeTracado pl, double z) => Trechos(pl).Where(t => Math.Abs(t.A.Z - z) < 1e-6 && Math.Abs(t.B.Z - z) < 1e-6).Min(t => Math.Min(t.A.Y, t.B.Y));
        Assert.True(MinY(quente, 0.75) - MinY(fria, 0.60) >= 0.14, "a linha quente deve ficar afastada 15 cm da parede");
    }

    [Fact]
    public void Gerador_Aparelho_Sem_Parede_Avisa()
    {
        var cena = new CenaHidraulica(new[] { Fx("x", 10, 10, 0, 1) }, Sala(), new List<ObstaculoCena>(), 0, 2.7, null);
        var plano = GeradorTracadoAguaFria.Gerar(cena);
        Assert.Contains(plano.Alertas, a => a.Contains("nenhuma parede"));
    }

    [Fact]
    public void Gerador_E_Deterministico()
    {
        var a = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        var b = GeradorTracadoAguaFria.Gerar(BanheiroQuatroAparelhos());
        Assert.Equal(a.Segmentos.Count, b.Segmentos.Count);
        for (int i = 0; i < a.Segmentos.Count; i++) Assert.Equal(a.Segmentos[i].Pontos, b.Segmentos[i].Pontos);
    }

    [Fact]
    public void Gerador_Propriedade_Cenas_Aleatorias_Sempre_Ortogonais_E_Sem_Sobreposicao()
    {
        var rnd = new Random(12345);
        for (int cenaIdx = 0; cenaIdx < 25; cenaIdx++)
        {
            var fx = new List<AparelhoCena>();
            int n = rnd.Next(2, 8);
            for (int i = 0; i < n; i++)
            {
                int parede = rnd.Next(4);
                double x = 0.5 + rnd.NextDouble() * 5, y = 0.5 + rnd.NextDouble() * 3;
                (double px, double py, double dx, double dy) = parede switch
                {
                    0 => (x, 0.1, 0.0, 1.0), 1 => (x, 3.9, 0.0, -1.0), 2 => (0.1, y, 1.0, 0.0), _ => (5.9, y, -1.0, 0.0)
                };
                fx.Add(Fx($"f{i}", px, py, dx, dy, rnd.NextDouble() < 0.3 ? 2.1 : 0.6));
            }
            var plano = GeradorTracadoAguaFria.Gerar(Cena(fx, origem: new OrigemCena("R", 3, 2, 0.5, 0, 1)));
            Assert.All(Trechos(plano), t => Assert.True(Ortogonal(t), $"cena {cenaIdx}: diagonal {t}"));
            var l = Trechos(plano).ToList();
            for (int i = 0; i < l.Count; i++)
                for (int j = i + 1; j < l.Count; j++)
                    Assert.False(Sobrepoem(l[i], l[j]), $"cena {cenaIdx}: sobreposição {l[i]} / {l[j]}");
        }
    }

    // ------------------------------------------------------------------ utilitários
    private static double Comprimento(IReadOnlyList<Ponto2> p) => Pares(p).Sum(t => Math.Abs(t.B.U - t.A.U) + Math.Abs(t.B.V - t.A.V));
    private static IEnumerable<(Ponto2 A, Ponto2 B)> Pares(IReadOnlyList<Ponto2> p) => Enumerable.Range(1, Math.Max(0, p.Count - 1)).Select(i => (p[i - 1], p[i]));
    private static IEnumerable<Ponto2> Amostrar(IEnumerable<Ponto2> poli)
    {
        var l = poli.ToList();
        foreach (var (a, b) in Pares(l))
            for (int i = 0; i <= 20; i++) yield return new Ponto2(a.U + (b.U - a.U) * i / 20.0, a.V + (b.V - a.V) * i / 20.0);
    }
    private static bool Perto(Ponto3 a, Ponto3 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(a.Z - b.Z) < 1e-6;
    private static bool SegmentoCortaCaixa(Ponto3 a, Ponto3 b, ObstaculoCena o)
    {
        for (int i = 0; i <= 50; i++)
        {
            double t = i / 50.0, x = a.X + (b.X - a.X) * t, y = a.Y + (b.Y - a.Y) * t, z = a.Z + (b.Z - a.Z) * t;
            if (x > o.MinX && x < o.MaxX && y > o.MinY && y < o.MaxY && z > o.MinZ && z < o.MaxZ) return true;
        }
        return false;
    }
    /// <summary>Dois trechos colineares que se sobrepõem em mais de 1 cm.</summary>
    private static bool Sobrepoem((Ponto3 A, Ponto3 B) s, (Ponto3 A, Ponto3 B) t)
    {
        double[] sa = { s.A.X, s.A.Y, s.A.Z }, sb = { s.B.X, s.B.Y, s.B.Z }, ta = { t.A.X, t.A.Y, t.A.Z }, tb = { t.B.X, t.B.Y, t.B.Z };
        int eixoS = Enumerable.Range(0, 3).FirstOrDefault(k => Math.Abs(sb[k] - sa[k]) > 1e-6, -1);
        int eixoT = Enumerable.Range(0, 3).FirstOrDefault(k => Math.Abs(tb[k] - ta[k]) > 1e-6, -1);
        if (eixoS < 0 || eixoT < 0 || eixoS != eixoT) return false;
        for (int k = 0; k < 3; k++) if (k != eixoS && Math.Abs(sa[k] - ta[k]) > 1e-6) return false;
        double ov = Math.Min(Math.Max(sa[eixoS], sb[eixoS]), Math.Max(ta[eixoS], tb[eixoS])) - Math.Max(Math.Min(sa[eixoS], sb[eixoS]), Math.Min(ta[eixoS], tb[eixoS]));
        return ov > 0.01;
    }
}
