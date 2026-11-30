using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>NBR 5626: válvula de descarga = coluna exclusiva; caixa acoplada pode dividir ramal.</summary>
public class RegraDescargaTests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.15, 0, 2.8);
    private static List<ParedeCena> Sala() => new() { W("S", 0, 0, 6, 0), W("N", 0, 4, 6, 4), W("O", 0, 0, 0, 4), W("L", 6, 0, 6, 4) };
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double h = 0.6) => new(id, nome, cat, x, 0.0, 0.0, h, 0, 1);
    private static AparelhoCena VD(string id, double x) => Fx(id, "Bacia com válvula de descarga", "Bacia sanitária", x, 0.3);
    private static AparelhoCena CA(string id, double x) => Fx(id, "Bacia com caixa acoplada", "Bacia sanitária", x, 0.2);
    private static CenaHidraulica Cena(params AparelhoCena[] fx)
        => new(fx.ToList(), Sala(), new List<ObstaculoCena>(), 0.0, 2.7, new OrigemCena("Barrilete", 0.3, 3.0, 0.6, 1, 0));

    private static double DistPontoSeg(Ponto3 p, Ponto3 a, Ponto3 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z, l2 = dx * dx + dy * dy + dz * dz;
        double t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2, 0, 1);
        return Math.Sqrt(Math.Pow(p.X - (a.X + t * dx), 2) + Math.Pow(p.Y - (a.Y + t * dy), 2) + Math.Pow(p.Z - (a.Z + t * dz), 2));
    }

    private static bool Toca(SegmentoTracado x, SegmentoTracado y)
        => x.Pontos.Any(p => Enumerable.Range(1, y.Pontos.Count - 1).Any(i => DistPontoSeg(p, y.Pontos[i - 1], y.Pontos[i]) < 0.02))
        || y.Pontos.Any(p => Enumerable.Range(1, x.Pontos.Count - 1).Any(i => DistPontoSeg(p, x.Pontos[i - 1], x.Pontos[i]) < 0.02));

    [Theory]
    [InlineData("Bacia com válvula de descarga", "Bacia sanitária", TipoDescarga.ValvulaDescarga)]
    [InlineData("Vaso sanitário flux", "Vaso", TipoDescarga.ValvulaDescarga)]
    [InlineData("Bacia com caixa acoplada", "Bacia sanitária", TipoDescarga.CaixaAcoplada)]
    [InlineData("Vaso Sanitário", "Louças", TipoDescarga.CaixaAcoplada)]
    [InlineData("Lavatório", "Lavatório", TipoDescarga.Nenhum)]
    [InlineData("Chuveiro", "Chuveiro", TipoDescarga.Nenhum)]
    public void Classifica_Descarga(string nome, string cat, TipoDescarga esperado)
        => Assert.Equal(esperado, RegraDescarga.Classificar(Fx("x", nome, cat, 1)));

    [Fact]
    public void Dois_Vasos_Com_Valvula_Nao_Dividem_Tubo_Nem_Com_Lavatorio_E_Chuveiro()
    {
        var p = GeradorTracadoAguaFria.Gerar(Cena(VD("v1", 1.5), VD("v2", 2.2), Fx("lav", "Lavatório", "Lavatório", 3.2), Fx("chu", "Chuveiro", "Chuveiro", 4.2, 1.1)));

        var colunas = p.Segmentos.Where(s => s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(colunas);
        var vd1 = colunas.Where(s => s.Pontos.Any(pt => Math.Abs(pt.X - 1.5) < 1e-6 && Math.Abs(pt.Y) < 1e-6 && Math.Abs(pt.Z - 0.3) < 1e-6)).ToList();
        var vd2 = colunas.Where(s => s.Pontos.Any(pt => Math.Abs(pt.X - 2.2) < 1e-6 && Math.Abs(pt.Y) < 1e-6 && Math.Abs(pt.Z - 0.3) < 1e-6)).ToList();
        var outros = p.Segmentos.Where(s => !s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(vd1); Assert.NotEmpty(vd2); Assert.NotEmpty(outros);

        foreach (var a in vd1) foreach (var b in vd2) Assert.False(Toca(a, b), "dois vasos com válvula dividem o mesmo tubo");
        foreach (var a in colunas) foreach (var b in outros) Assert.False(Toca(a, b), "válvula de descarga dividindo tubo com outro ponto");
        Assert.All(colunas, s => Assert.True(s.DiametroMm >= 40));
    }

    [Fact]
    public void Cada_Valvula_Recebe_Registro_De_Gaveta_Exclusivo()
    {
        var p = GeradorTracadoAguaFria.Gerar(Cena(VD("v1", 1.5), VD("v2", 2.2), Fx("lav", "Lavatório", "Lavatório", 3.2)));
        var gavetas = p.Registros.Where(r => r.Tipo == "gaveta").ToList();
        Assert.Equal(2, gavetas.Count);
        Assert.Contains(gavetas, r => r.AparelhoId == "v1");
        Assert.Contains(gavetas, r => r.AparelhoId == "v2");
        Assert.NotEqual(gavetas[0].Ponto, gavetas[1].Ponto);
    }

    [Fact]
    public void Colunas_Exclusivas_Nao_Compartilham_Nenhum_Ponto_Na_Saida_Da_Origem()
    {
        var p = GeradorTracadoAguaFria.Gerar(Cena(VD("v1", 1.5), VD("v2", 2.2)));
        var inicios = p.Segmentos.Where(s => s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal)).Select(s => s.Pontos[0]).Distinct().ToList();
        Assert.True(inicios.Count >= 2);
        Assert.Contains(p.Alertas, a => a.Contains("NBR 5626") && a.Contains("exclusiva"));
    }

    [Fact]
    public void Bacias_Com_Caixa_Acoplada_Podem_Dividir_Ramal_Com_Lavatorio()
    {
        var p = GeradorTracadoAguaFria.Gerar(Cena(CA("c1", 1.5), CA("c2", 2.2), Fx("lav", "Lavatório", "Lavatório", 3.2)));
        Assert.DoesNotContain(p.Segmentos, s => s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal));
        Assert.Empty(p.Registros);
        Assert.NotEmpty(p.PontosDeTe);                       // ramal compartilhado em árvore, com tê
        Assert.All(p.Segmentos, s => Assert.True(s.DiametroMm >= RegraDescarga.DnMinimoCaixaMm));
    }

    [Fact]
    public void Sem_Valvula_O_Resultado_E_O_Mesmo_De_Antes()
    {
        var cena = Cena(Fx("lav", "Lavatório", "Lavatório", 3.2), Fx("chu", "Chuveiro", "Chuveiro", 4.2, 1.1));
        var p = GeradorTracadoAguaFria.Gerar(cena);
        Assert.DoesNotContain(p.Segmentos, s => s.Rotulo.Contains("Descarga exclusiva"));
        Assert.Empty(p.Registros);
    }

    [Fact]
    public void Somente_Valvulas_Sem_Origem_Gera_Alerta_De_Ligacao()
    {
        var cena = new CenaHidraulica(new List<AparelhoCena> { VD("v1", 1.5) }, Sala(), new List<ObstaculoCena>(), 0.0, 2.7, null);
        var p = GeradorTracadoAguaFria.Gerar(cena);
        Assert.Contains(p.Alertas, a => a.Contains("barrilete"));
    }
}
