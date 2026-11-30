using System.Xml.Linq;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Onda 3: colisão entre sistemas e sobreposição, quantitativo e esquema vertical.</summary>
public class Onda3RoteamentoTests
{
    private static SegmentoTracado Seg(string rotulo, string sistema, double dn, params (double x, double y, double z)[] p)
        => new(rotulo, sistema, dn, 0, p.Select(t => new Ponto3(t.x, t.y, t.z)).ToList());

    [Fact]
    public void Sistemas_Diferentes_Paralelos_Muito_Proximos_Colidem()
    {
        var af = Seg("AF", "Água Fria", 25, (0, 0, 1.0), (3, 0, 1.0));
        var aq = Seg("AQ", "Água Quente", 25, (0, 0, 1.02), (3, 0, 1.02));      // eixos a 2 cm: tubos de 25 mm interpenetram
        var c = VerificadorColisoes.Verificar(new[] { af, aq });
        Assert.Single(c);
        Assert.Equal(TipoConflito.SistemasDiferentes, c[0].Tipo);
        Assert.True(c[0].DistanciaLivreM < 0);
    }

    [Fact]
    public void Sistemas_Diferentes_Com_Folga_Nao_Colidem()
    {
        var af = Seg("AF", "Água Fria", 25, (0, 0, 1.0), (3, 0, 1.0));
        var aq = Seg("AQ", "Água Quente", 25, (0, 0, 1.10), (3, 0, 1.10));
        Assert.Empty(VerificadorColisoes.Verificar(new[] { af, aq }));
    }

    [Fact]
    public void Tubo_Que_Volta_Sobre_Outro_Do_Mesmo_Sistema_E_Sobreposicao()
    {
        var a = Seg("A", "Água Fria", 25, (0, 0, 1), (2, 0, 1));
        var b = Seg("B", "Água Fria", 25, (2, 0, 1), (1, 0, 1));                 // sai da ponta de A e volta sobre ela
        var c = VerificadorColisoes.Verificar(new[] { a, b });
        Assert.Contains(c, x => x.Tipo == TipoConflito.Sobreposicao);
    }

    [Fact]
    public void Continuacao_Reta_E_Te_Nao_Sao_Conflito()
    {
        var a = Seg("A", "Água Fria", 25, (0, 0, 1), (2, 0, 1));
        var b = Seg("B", "Água Fria", 25, (2, 0, 1), (4, 0, 1));                 // continua
        var t = Seg("T", "Água Fria", 25, (1, 1, 1), (1, 0, 1));                 // derivação que encosta no meio de A
        Assert.Empty(VerificadorColisoes.Verificar(new[] { a, b, t }));
    }

    [Fact]
    public void Distancia_Entre_Segmentos_Reversos_E_Perpendiculares()
    {
        Assert.Equal(1.0, VerificadorColisoes.DistanciaSegmentos(new(0, 0, 0), new(2, 0, 0), new(1, 0, 1), new(1, 5, 1), out _), 9);
        Assert.Equal(0.0, VerificadorColisoes.DistanciaSegmentos(new(0, 0, 0), new(2, 0, 0), new(1, -1, 0), new(1, 1, 0), out _), 9);
    }

    [Fact]
    public void Quantitativo_Conta_Metros_Joelhos_Tes_E_Reducoes()
    {
        var s1 = Seg("A", "Água Fria", 32, (0, 0, 1), (2, 0, 1), (2, 2, 1));        // 4 m, 1 joelho 90
        var s2 = Seg("B", "Água Fria", 25, (2, 2, 1), (2, 2, 0.5));                  // 0,5 m, DN diferente no encontro (redução)
        var s3 = Seg("C", "Água Fria", 25, (0, 0, 1), (1, 1, 1));                    // sem vértice interno
        var plano = new PlanoDeTracado(new[] { s1, s2, s3 }, new List<string>(), new[] { new Ponto3(1, 0, 1) },
            null, new[] { new RegistroPlano("Registro de gaveta geral", "gaveta", new Ponto3(0.3, 0, 1)) });
        var q = QuantitativoRede.Calcular(plano);

        Assert.Equal(4.0, q.Tubos.Single(t => t.DiametroMm == 32).ComprimentoM, 6);
        Assert.Equal(0.5 + Math.Sqrt(2), q.Tubos.Single(t => t.DiametroMm == 25).ComprimentoM, 3);
        Assert.Equal(1, q.Conexoes.Single(c => c.Descricao == "Joelho 90°").Quantidade);
        Assert.Equal(1, q.Conexoes.Single(c => c.Descricao == "Tê").Quantidade);
        Assert.Equal(2, q.Conexoes.Single(c => c.Descricao == "Redução/luva de redução").Quantidade);   // (2,2,1) e (0,0,1): DN 32 encontra DN 25
        Assert.Equal(1, q.Conexoes.Single(c => c.Descricao == "Registro de gaveta").Quantidade);
        string csv = q.ParaCsv();
        Assert.Contains("Tubo;Água Fria;32;1;4,00", csv);
        Assert.Contains("Conexão;Joelho 90°;;;1", csv);
    }

    private static readonly PontoCaixaAgua CaixaClicada = new(1.0, 2.0, 5.6, OrigemPontoCaixa.PontoClicado);
    private static ParedeCena W(string id, double x1, double x2, double zPiso) => new(id, x1, 0, x2, 0, 0.15, zPiso, zPiso + 2.8);
    private static AparelhoCena Fx(string id, string nome, string cat, double x, double zPiso, double h) => new(id, nome, cat, x, 0.0, zPiso, h, 0, 1, 0.5);

    private static ResultadoMultiPiso Sobrado()
    {
        var fx = new[] { Fx("a", "Lavatório", "Lavatório", 2.0, 0, 0.6), Fx("b", "Chuveiro", "Chuveiro", 3.0, 0, 1.1),
                         Fx("c", "Lavatório", "Lavatório", 2.0, 3.0, 0.6), Fx("d", "Bacia com válvula de descarga", "Bacia sanitária", 4.0, 3.0, 0.3) };
        var cena = new CenaHidraulica(fx, new[] { W("P1", 0, 6, 0), W("P2", 0, 6, 3.0) }, new List<ObstaculoCena>(), 0.0);
        return GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = CaixaClicada });
    }

    [Fact]
    public void Sobrado_Gerado_Tem_Continuidade_Vertical()
    {
        var r = Sobrado();
        var msgs = EsquemaVertical.ValidarContinuidade(r);
        Assert.True(msgs.Count == 0, string.Join(" | ", msgs));
    }

    [Fact]
    public void Continuidade_Detecta_Coluna_Solta()
    {
        var r = Sobrado();
        var colunas = r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Coluna", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(colunas);
        var solta = colunas[0] with { Pontos = colunas[0].Pontos.Select(p => new Ponto3(p.X + 5.0, p.Y + 5.0, p.Z)).ToList() };
        var adulterado = r with { Plano = r.Plano with { Segmentos = r.Plano.Segmentos.Select(s => ReferenceEquals(s, colunas[0]) ? solta : s).ToList() } };
        Assert.NotEmpty(EsquemaVertical.ValidarContinuidade(adulterado));
    }

    [Fact]
    public void Esquema_Vertical_E_Svg_Valido_Com_Pavimentos_E_Colunas()
    {
        var svg = EsquemaVertical.GerarSvg(Sobrado());
        var doc = XDocument.Parse(svg);                                           // XML bem formado
        Assert.Equal("svg", doc.Root!.Name.LocalName);
        Assert.Contains("Piso 1", svg);
        Assert.Contains("Piso 2", svg);
        Assert.Contains("Barrilete", svg);
        Assert.Contains("Continuidade vertical: ok", svg);
        Assert.True(doc.Descendants().Count(e => e.Name.LocalName == "line") >= 6);
    }

    [Fact]
    public void Plano_Gerado_Pelo_Cerebro_Nao_Tem_Sobreposicao()
    {
        var r = Sobrado();
        var c = VerificadorColisoes.Verificar(r.Plano.Segmentos, folgaMinimaM: 0.0).Where(x => x.Tipo == TipoConflito.Sobreposicao).ToList();
        Assert.True(c.Count == 0, string.Join(" | ", c.Select(x => $"{x.RotuloA} x {x.RotuloB}")));
    }
}
