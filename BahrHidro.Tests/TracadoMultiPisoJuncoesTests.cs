using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Toda peça (tê/joelho) prevista pelo gerador multi-piso precisa ser construível no Revit: tê = 3 pontas com 2 colineares.</summary>
public class TracadoMultiPisoJuncoesTests
{
    private const double Tol = 0.01;
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2, double z) => new(id, x1, y1, x2, y2, 0.15, z, z + 2.8);
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double y, double z, double h) => new(id, nome, cat, x, y, z, h, 0, 1, 0.5);
    private static AparelhoCena Lav(string id, double x, double y, double z) => Fx(id, "Lavatório", "Lavatório", x, y, z, 0.6);
    private static AparelhoCena Chu(string id, double x, double y, double z) => Fx(id, "Chuveiro", "Chuveiro", x, y, z, 1.1);
    private static AparelhoCena VD(string id, double x, double y, double z) => Fx(id, "Bacia com válvula de descarga", "Bacia sanitária", x, y, z, 0.3);

    private static CenaHidraulica Cena(IEnumerable<AparelhoCena> fx, params ParedeCena[] p) => new(fx.ToList(), p.ToList(), new List<ObstaculoCena>(), 0.0);

    public static IEnumerable<object[]> Cenarios()
    {
        // dois banheiros do térreo com 2 vasos de descarga, lavatório e 2 chuveiros, em paredes distintas (como no projeto real)
        yield return new object[] { Cena(new[] { Lav("l", 2.0, 0.0, 0), Chu("c1", 3.0, 0.0, 0), Chu("c2", 3.6, 0.0, 0), VD("v1", 1.0, 1.5, 0), VD("v2", 4.5, 1.5, 0) },
            W("a", 0, 0, 6, 0, 0), W("b", 0, 1.8, 6, 1.8, 0)) };
        yield return new object[] { Cena(new[] { Lav("l", 2.0, 0.0, 0), VD("v1", 3.0, 0.0, 0), Lav("m", 2.0, 0.0, 3), VD("v2", 3.0, 0.0, 3) },
            W("a", 0, 0, 6, 0, 0), W("b", 0, 0, 6, 0, 3)) };
        yield return new object[] { Cena(new[] { Lav("l", 2.0, 0.0, 0), Chu("c", 5.0, 3.0, 0), VD("v1", 7.0, 1.0, 0), Lav("m", 9.0, 5.0, 3), VD("v2", 1.0, 6.0, 3) },
            W("a", 0, 0, 8, 0, 0), W("b", 5, 0, 5, 4, 0), W("c", 8, 5, 10, 5, 3), W("d", 0, 6, 0, 8, 3)) };
        yield return new object[] { Cena(new[] { Lav("l", 2.0, 0.0, 0), VD("v1", 2.2, 0.0, 0), VD("v2", 2.4, 0.0, 0), Chu("c", 2.9, 0.0, 0) }, W("a", 0, 0, 6, 0, 0)) };
    }

    private static List<(double X, double Y, double Z)> DirecoesNaPonta(PlanoDeTracado plano, Ponto3 t)
    {
        var dirs = new List<(double, double, double)>();
        foreach (var s in plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                double la = ComprimentoMinimoTrecho.Comprimento(a, t), lb = ComprimentoMinimoTrecho.Comprimento(b, t), l = ComprimentoMinimoTrecho.Comprimento(a, b);
                if (l < 1e-9) continue;
                if (la < Tol) dirs.Add(((b.X - a.X) / l, (b.Y - a.Y) / l, (b.Z - a.Z) / l));
                else if (lb < Tol) dirs.Add(((a.X - b.X) / l, (a.Y - b.Y) / l, (a.Z - b.Z) / l));
            }
        return dirs;
    }

    [Theory]
    [MemberData(nameof(Cenarios))]
    public void Todo_Te_Previsto_Tem_Tres_Pontas_Com_Duas_Colineares(CenaHidraulica cena)
    {
        foreach (var modo in new[] { ModoDistribuicaoVertical.Automatico, ModoDistribuicaoVertical.RamificacaoNoBarrilete, ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao })
        {
            var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado), Modo = modo });
            foreach (var t in r.Plano.PontosDeTe)
            {
                var d = DirecoesNaPonta(r.Plano, t);
                Assert.True(d.Count == 3, $"[{modo}] tê em ({t.X:F2};{t.Y:F2};{t.Z:F2}) com {d.Count} pontas");
                bool colinear = false;
                for (int i = 0; i < 3; i++) for (int j = i + 1; j < 3; j++)
                    if (d[i].X * d[j].X + d[i].Y * d[j].Y + d[i].Z * d[j].Z < -0.98) colinear = true;
                Assert.True(colinear, $"[{modo}] tê em ({t.X:F2};{t.Y:F2};{t.Z:F2}) sem duas pontas colineares");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cenarios))]
    public void Cantos_Do_Barrilete_Nunca_Ficam_Na_Mesma_Posicao_De_Uma_Coluna_Sem_Te(CenaHidraulica cena)
    {
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado) });
        // nenhum ponto tem 4 ou mais pontas de tubo
        var pontos = r.Plano.Segmentos.SelectMany(s => s.Pontos).ToList();
        foreach (var p in pontos)
            Assert.True(DirecoesNaPonta(r.Plano, p).Count <= 3, $"mais de 3 pontas em ({p.X:F2};{p.Y:F2};{p.Z:F2})");
    }
}

public class TracadoMultiPisoVasoPertoDaColunaTests
{
    [Theory]
    [InlineData(3.0, 0.00)] [InlineData(3.0, 0.05)] [InlineData(3.1, 0.10)] [InlineData(3.0, 0.20)] [InlineData(3.2, 0.25)]
    [InlineData(2.9, 0.35)] [InlineData(3.0, 0.50)] [InlineData(3.3, 0.00)] [InlineData(3.05, 0.12)] [InlineData(2.8, 0.18)]
    public void Vaso_Com_Valvula_Perto_Da_Coluna_Nunca_Gera_Perna_Menor_Que_015(double x, double y)
    {
        var fx = new[] { new AparelhoCena("l", "Lavatório", "Lavatório", 2.0, 0.0, 0.0, 0.6, 0, 1, 0.5),
                         new AparelhoCena("v", "Bacia com válvula de descarga", "Bacia sanitária", x, y, 0.0, 0.3, 0, 1, 0.5) };
        var cena = new CenaHidraulica(fx.ToList(), new List<ParedeCena> { new("w", 0, 0, 6, 0, 0.15, 0.0, 2.8) }, new List<ObstaculoCena>(), 0.0);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado) });
        foreach (var s in r.Plano.Segmentos.Where(s => s.AparelhoId == "v" || s.Rotulo.Contains("Descarga")))
            for (int i = 1; i < s.Pontos.Count; i++)
                Assert.True(ComprimentoMinimoTrecho.Comprimento(s.Pontos[i - 1], s.Pontos[i]) >= ComprimentoMinimoTrecho.MinimoM - 1e-9,
                    $"VD em ({x};{y}): '{s.Rotulo}' perna {i} = {ComprimentoMinimoTrecho.Comprimento(s.Pontos[i - 1], s.Pontos[i]):F3} m");
    }
}

