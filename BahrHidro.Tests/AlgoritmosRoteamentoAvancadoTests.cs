using BahrHidro.Core.Hydraulic.Sewer;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Algoritmos de roteamento automático: custo multicritério (vãos de porta/janela), coordenação 3D AF × AQ na mesma parede,
/// esgoto com caimento contínuo e junções exatas a 45° (inclusive prédio girado) e invariante de 0,15 m entre conexões.
/// </summary>
public class AlgoritmosRoteamentoAvancadoTests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.15, 0.0, 2.8);
    private static List<ParedeCena> Sala(double w = 6, double h = 4) => new() { W("S", 0, 0, w, 0), W("N", 0, h, w, h), W("O", 0, 0, 0, h), W("L", w, 0, w, h) };

    // ---------------------------------------------------------------- vãos (porta/janela)
    private static CenaHidraulica CenaComPorta()
    {
        // pia à esquerda e lavatório à direita da mesma parede sul; uma porta 0,9 × 2,1 m entre eles
        var fx = new List<AparelhoCena>
        {
            new("lav1", "Lavatório", "Lavatório", 1.0, 0.0, 0.0, 0.6, 0, 1),
            new("lav2", "Lavatório", "Lavatório", 4.5, 0.0, 0.0, 0.6, 0, 1),
        };
        var obs = new List<ObstaculoCena> { new("Porta", 2.4, 3.3, -0.1, 0.1, 0.0, 2.1) };
        return new CenaHidraulica(fx, Sala(), obs, 0.0, 2.7, new OrigemCena("Reservatório", 0.1, 0.5, 2.0, 1, 0));
    }

    [Fact]
    public void Tubo_Nao_Atravessa_O_Vao_Da_Porta_Pela_Altura_Do_Vao()
    {
        var plano = GeradorTracadoAguaFria.Gerar(CenaComPorta());
        foreach (var s in plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                // amostra o trecho: nenhum ponto dentro do retângulo do vão (x 2,4..3,3; y -0,1..0,1) com z entre 0 e 2,1 m
                for (int k = 0; k <= 40; k++)
                {
                    double t = k / 40.0, x = a.X + (b.X - a.X) * t, y = a.Y + (b.Y - a.Y) * t, z = a.Z + (b.Z - a.Z) * t;
                    bool dentro = x > 2.4 && x < 3.3 && y > -0.1 && y < 0.1 && z > 0.0 && z < 2.1;
                    Assert.False(dentro, $"'{s.Rotulo}' atravessa a porta em ({x:F2};{y:F2};{z:F2})");
                }
            }
    }

    [Fact]
    public void Aparelhos_Dos_Dois_Lados_Da_Porta_Ficam_Ligados()
    {
        var plano = GeradorTracadoAguaFria.Gerar(CenaComPorta());
        Assert.Contains(plano.Segmentos, s => s.AparelhoId == "lav1");
        Assert.Contains(plano.Segmentos, s => s.AparelhoId == "lav2");
        Assert.DoesNotContain(plano.Alertas, a => a.Contains("sem caminho", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- AF × AQ na mesma parede
    private static CenaHidraulica CenaMisturador()
    {
        var fx = new List<AparelhoCena>
        {
            new("chu", "Chuveiro", "Chuveiro", 2.0, 0.0, 0.0, 1.1, 0, 1),
            new("lav", "Lavatório", "Lavatório", 3.5, 0.0, 0.0, 0.6, 0, 1),
        };
        return new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Reservatório", 0.1, 0.5, 2.0, 1, 0));
    }

    private static CenaHidraulica CenaQuente(double dx)
    {
        // o conector quente do misturador fica 15 cm à esquerda (+X, vista de dentro) do frio
        var fx = new List<AparelhoCena>
        {
            new("chu", "Chuveiro", "Chuveiro", 2.0 + dx, 0.0, 0.0, 1.1, 0, 1),
            new("lav", "Lavatório", "Lavatório", 3.5 + dx, 0.0, 0.0, 0.6, 0, 1),
        };
        return new CenaHidraulica(fx, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Aquecedor", 0.1, 0.7, 2.0, 1, 0));
    }

    private static (PlanoDeTracado Af, PlanoDeTracado Aq) GerarAfAq()
    {
        var af = GeradorTracadoAguaFria.Gerar(CenaMisturador());
        var aq = CoordenadorSistemasParede.Gerar(CenaQuente(0.15) with { RedesExistentes = af.Segmentos },
            new OpcoesTracadoAF { Sistema = "Água Quente", DiametroMm = 22, OffsetLateralM = 0.03 });
        return (af, aq);
    }

    [Fact]
    public void Agua_Fria_E_Quente_Na_Mesma_Parede_Nao_Colidem()
    {
        var (af, aq) = GerarAfAq();
        double folga = CoordenadorSistemasParede.MenorFolgaM(af.Segmentos, aq.Segmentos);
        Assert.True(folga >= 0.02 - 1e-9, $"folga AF×AQ = {folga * 100:F1} cm");
    }

    [Fact]
    public void Agua_Quente_Fica_A_Esquerda_Da_Fria_Vista_Do_Ambiente()
    {
        // parede sul, normal (0,1) para dentro: quem olha a parede (voltado para −Y) tem a esquerda em +X
        var (af, aq) = GerarAfAq();
        foreach (var id in new[] { "chu", "lav" })
        {
            var f = af.Segmentos.First(x => x.AparelhoId == id).Pontos[0];
            var q = aq.Segmentos.First(x => x.AparelhoId == id).Pontos[0];
            Assert.True(q.X > f.X, $"{id}: AQ x={q.X:F3} deve estar à esquerda (maior X) da AF x={f.X:F3}");
        }
    }

    // ---------------------------------------------------------------- esgoto
    private static CenaHidraulica Banheiro(double theta = 0.0, double zOrigem = -0.2)
    {
        var fx = new List<AparelhoCena>
        {
            new("vaso", "Vaso sanitário", "Vaso sanitário", 4.5, 1.0, 0.0, 0.0, 0, 1),
            new("lav", "Lavatório", "Lavatório", 3.0, 0.6, 0.0, 0.0, 0, 1),
            new("chu", "Chuveiro", "Chuveiro", 2.0, 0.6, 0.0, 0.0, 0, 1),
        };
        var paredes = Sala(); var origem = new OrigemCena("Tubo de queda", 0.3, 3.0, zOrigem, 1, 0);
        if (Math.Abs(theta) < 1e-12) return new CenaHidraulica(fx, paredes, new List<ObstaculoCena>(), 0.0, 2.7, origem);
        (double X, double Y) R(double x, double y) => (x * Math.Cos(theta) - y * Math.Sin(theta), x * Math.Sin(theta) + y * Math.Cos(theta));
        var fxR = fx.Select(a => { var p = R(a.X, a.Y); var d = R(a.DirX, a.DirY); return a with { X = p.X, Y = p.Y, DirX = d.X, DirY = d.Y }; }).ToList();
        var parR = paredes.Select(w => { var a = R(w.X1, w.Y1); var b = R(w.X2, w.Y2); return w with { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y }; }).ToList();
        var po = R(origem.X, origem.Y); var dO = R(origem.DirX, origem.DirY);
        return new CenaHidraulica(fxR, parR, new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Tubo de queda", po.X, po.Y, zOrigem, dO.X, dO.Y));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.35)]
    [InlineData(-0.52)]
    public void Esgoto_Horizontal_So_Tem_Direcoes_0_45_90_Em_Relacao_A_Parede(double theta)
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro(theta));
        foreach (var s in plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                double dx = s.Pontos[i].X - s.Pontos[i - 1].X, dy = s.Pontos[i].Y - s.Pontos[i - 1].Y;
                if (Math.Sqrt(dx * dx + dy * dy) < 1e-6) continue;
                double ang = (Math.Atan2(dy, dx) - theta) * 180 / Math.PI;
                double m = ((ang % 45) + 45) % 45;
                Assert.True(m < 0.05 || m > 44.95, $"'{s.Rotulo}': ângulo {ang:F2}° em relação à parede");
            }
    }

    [Fact]
    public void Esgoto_Caimento_Continuo_Sem_Contracaimento()
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro());
        foreach (var s in plano.Segmentos.Where(s => s.AparelhoId == null && s.CaimentoPercent > 0))
        {
            double i = Nbr8160Tabelas.DeclividadeMinimaPercent((int)s.DiametroMm) / 100.0;
            for (int k = 1; k < s.Pontos.Count; k++)
            {
                var a = s.Pontos[k - 1]; var b = s.Pontos[k];
                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                if (len < 1e-6) continue;
                // montante (mais alto) está mais longe do tubo de queda: dz/L ≥ i em todo trecho horizontal
                Assert.True(Math.Abs(b.Z - a.Z) / len >= i - 1e-6, $"'{s.Rotulo}' trecho {k}: i = {Math.Abs(b.Z - a.Z) / len:P2} < {i:P2}");
            }
        }
    }

    [Fact]
    public void Esgoto_Declividade_Dois_Por_Cento_Ate_DN75_E_Um_Por_Cento_Acima()
    {
        Assert.Equal(2.0, Nbr8160Tabelas.DeclividadeMinimaPercent(50));
        Assert.Equal(2.0, Nbr8160Tabelas.DeclividadeMinimaPercent(75));
        Assert.Equal(1.0, Nbr8160Tabelas.DeclividadeMinimaPercent(100));
    }

    [Fact]
    public void Esgoto_Junções_Sao_Y_A_45_Graus_Ou_Juncao_Dupla_Nunca_Te_A_90()
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro());
        var bracos = new Dictionary<(long, long), List<(double X, double Y)>>();
        foreach (var s in plano.Segmentos)
            for (int i = 0; i < s.Pontos.Count; i++)
                foreach (int j in new[] { i - 1, i + 1 })
                {
                    if (j < 0 || j >= s.Pontos.Count) continue;
                    double dx = s.Pontos[j].X - s.Pontos[i].X, dy = s.Pontos[j].Y - s.Pontos[i].Y, h = Math.Sqrt(dx * dx + dy * dy);
                    if (h < 1e-6) continue;
                    var k = ((long)Math.Round(s.Pontos[i].X * 1000), (long)Math.Round(s.Pontos[i].Y * 1000));
                    if (!bracos.TryGetValue(k, out var l)) bracos[k] = l = new();
                    if (!l.Any(d => Math.Abs(d.X - dx / h) < 1e-6 && Math.Abs(d.Y - dy / h) < 1e-6)) l.Add((dx / h, dy / h));
                }
        var caixas = plano.CaixasSifonadas.Select(c => ((long)Math.Round(c.Entrada.X * 1000), (long)Math.Round(c.Entrada.Y * 1000))).ToHashSet();
        foreach (var (k, l) in bracos)
        {
            if (l.Count < 3 || caixas.Contains(k)) continue;
            bool colinear = false;
            for (int a = 0; a < l.Count; a++)
                for (int b = a + 1; b < l.Count; b++)
                    if (l[a].X * l[b].X + l[a].Y * l[b].Y < -0.999999) colinear = true;
            if (!colinear) continue;   // junção dupla: nenhum par colinear — braços entram a 135°
            // há tronco colinear: o terceiro braço tem de estar a 45° dele (Y), não a 90° (tê)
            foreach (var d in l)
            {
                bool perpendicular = l.Any(o => Math.Abs(d.X * o.X + d.Y * o.Y) < 1e-6);
                if (perpendicular) Assert.True(false, $"tê a 90° em ({k.Item1 / 1000.0:F2};{k.Item2 / 1000.0:F2}) — a NBR 8160 exige Y a 45°");
            }
        }
    }

    [Fact]
    public void Secundarios_Vao_A_Caixa_Sifonada_E_Vaso_Vai_Direto_Ao_Coletor()
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro());
        var cx = Assert.Single(plano.CaixasSifonadas);
        Assert.DoesNotContain("vaso", cx.AparelhoIds);
        Assert.Contains("lav", cx.AparelhoIds);
        Assert.Contains("chu", cx.AparelhoIds);
        Assert.True(plano.Segmentos.First(s => s.AparelhoId == "vaso").DiametroMm >= 100);
        Assert.Contains(plano.Segmentos, s => s.Rotulo.Contains("ligação ao tubo de queda"));
    }

    // ---------------------------------------------------------------- invariante de 0,15 m
    private static IEnumerable<(SegmentoTracado S, int I, double L)> Pernas(PlanoDeTracado p)
    {
        foreach (var s in p.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
                yield return (s, i, ComprimentoMinimoTrecho.Comprimento(s.Pontos[i - 1], s.Pontos[i]));
    }

    [Fact]
    public void Esgoto_Nenhuma_Perna_Horizontal_Entre_Conexoes_Menor_Que_15_Cm()
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro(0.0, -0.40));
        Assert.DoesNotContain(plano.Alertas, a => a.Contains("caimento exige", StringComparison.OrdinalIgnoreCase));
        foreach (var (s, i, l) in Pernas(plano))
        {
            bool descida = s.AparelhoId != null && i == 1;   // ponta do aparelho: ≥ 0,10 m
            Assert.True(l >= (descida ? ComprimentoMinimoTrecho.MinimoPontaAparelhoM : ComprimentoMinimoTrecho.MinimoM) - 1e-6, $"'{s.Rotulo}' perna {i} = {l:F3} m");
        }
    }

    [Fact]
    public void Esgoto_Sem_Folga_De_Caimento_Avisa_Em_Vez_De_Criar_Contracaimento()
    {
        var plano = GeradorTracadoEsgoto.Gerar(Banheiro(0.0, -0.05));   // tubo de queda raso demais para o comprimento do ramal
        Assert.Contains(plano.Alertas, a => a.Contains("caimento", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Agua_Fria_Nenhuma_Perna_Menor_Que_15_Cm_Exceto_Ponta_De_Aparelho()
    {
        foreach (var cena in new[] { CenaMisturador(), CenaComPorta() })
        {
            var plano = GeradorTracadoAguaFria.Gerar(cena);
            foreach (var (s, i, l) in Pernas(plano))
            {
                bool ponta = i == 1 && s.AparelhoId != null || i == s.Pontos.Count - 1 && s.AparelhoId != null;
                Assert.True(l >= (ponta ? ComprimentoMinimoTrecho.MinimoPontaAparelhoM : ComprimentoMinimoTrecho.MinimoM) - 1e-6, $"'{s.Rotulo}' perna {i} = {l:F3} m");
            }
        }
    }

    [Fact]
    public void Agua_Fria_Sem_Zigue_Zague_Redundante()
    {
        var plano = GeradorTracadoAguaFria.Gerar(CenaMisturador());
        foreach (var s in plano.Segmentos)
            for (int i = 2; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 2]; var b = s.Pontos[i - 1]; var c = s.Pontos[i];
                double d1x = b.X - a.X, d1y = b.Y - a.Y, d1z = b.Z - a.Z, d2x = c.X - b.X, d2y = c.Y - b.Y, d2z = c.Z - b.Z;
                double l1 = Math.Sqrt(d1x * d1x + d1y * d1y + d1z * d1z), l2 = Math.Sqrt(d2x * d2x + d2y * d2y + d2z * d2z);
                if (l1 < 1e-9 || l2 < 1e-9) continue;
                double cos = (d1x * d2x + d1y * d2y + d1z * d2z) / (l1 * l2);
                Assert.True(cos < 0.999999, $"'{s.Rotulo}': ponto {i - 1} colinear (vértice redundante)");
                Assert.False(cos < -0.999999, $"'{s.Rotulo}': retorno de 180° no ponto {i - 1}");
            }
    }
}
