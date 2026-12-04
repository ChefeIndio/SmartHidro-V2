using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Traçado e ambientes (Rooms): lado da parede (sinal da normal/offset), rejeição de trechos em área externa ou fora de ambiente,
/// tês só com 3 pontas. Cena: Lavanderia (interna) em y∈[0,3] e "Projeção Cobertura" (externa) em y∈[-3,0], separadas pela parede y = 0.
/// </summary>
public class TracadoAmbientesTests
{
    private static readonly (double, double)[] ContornoLavanderia = { (0, 0.1), (3, 0.1), (3, 3), (0, 3) };
    private static readonly (double, double)[] ContornoProjecao = { (0, -3), (3, -3), (3, -0.1), (0, -0.1) };

    private static List<AmbienteCena> Ambientes() => new()
    {
        new("Lavanderia", ContornoLavanderia.Select(p => (p.Item1, p.Item2)).ToList(), false, 0, 2.8),
        new("Projeção Cobertura", ContornoProjecao.Select(p => (p.Item1, p.Item2)).ToList(), NomeExterno("Projeção Cobertura"), 0, 2.8),
    };
    private static bool NomeExterno(string n) => GeometriaAmbiente.NomeIndicaExterno(n);

    private static ParedeCena ParedeDivisoria(bool invertida = false) =>
        invertida ? new("div", 3, 0, 0, 0, 0.20, 0, 2.8) : new("div", 0, 0, 3, 0, 0.20, 0, 2.8);

    // ---------- nome do ambiente
    [Theory]
    [InlineData("Projeção Cobertura", true)]
    [InlineData("Jardim", true)]
    [InlineData("Área Externa", true)]
    [InlineData("Lavanderia", false)]
    [InlineData("Cozinha", false)]
    [InlineData("Lavabo", false)]
    [InlineData("", false)]
    public void Nome_Indica_Externo(string nome, bool esperado) => Assert.Equal(esperado, GeometriaAmbiente.NomeIndicaExterno(nome));

    // ---------- geometria
    [Fact]
    public void Poligono_Contem_Borda_Dentro_E_Fora()
    {
        var q = ContornoLavanderia.Select(p => (p.Item1, p.Item2)).ToList();
        Assert.True(GeometriaAmbiente.Contem(q, 1.5, 1.5));
        Assert.True(GeometriaAmbiente.Contem(q, 1.5, 0.1));    // na borda
        Assert.False(GeometriaAmbiente.Contem(q, 1.5, -0.5));
        Assert.False(GeometriaAmbiente.Contem(new List<(double, double)> { (0, 0), (1, 0) }, 0.5, 0));   // polígono degenerado
    }

    // ---------- sinal da normal / lado da parede
    [Fact]
    public void Sem_Ambientes_Mantem_O_Comportamento_Antigo()
    {
        var p = ProjetorParede.Projetar(1.5, -0.05, 1.0, new[] { ParedeDivisoria() }, direcaoPreferida: (0, -1));
        Assert.True(p!.NormalY < -0.99);
        Assert.True(p.LadoNoAmbiente);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ponto_Sobre_O_Eixo_Sem_Direcao_Escolhe_O_Lado_Do_Ambiente_Interno(bool paredeInvertida)
    {
        // antes: o sinal dependia do sentido em que a parede foi desenhada
        var p = ProjetorParede.Projetar(1.5, 0.0, 1.0, new[] { ParedeDivisoria(paredeInvertida) }, ambientes: Ambientes());
        Assert.True(p!.NormalY > 0.99);
        Assert.True(p.LadoNoAmbiente);
    }

    [Fact]
    public void Aparelho_Fora_De_Ambiente_Interno_Marca_Lado_Invalido()
    {
        // 40 cm dentro da área externa: nenhum lado da parede serve
        var p = ProjetorParede.Projetar(1.5, -0.40, 1.0, new[] { ParedeDivisoria() }, ambientes: Ambientes());
        Assert.NotNull(p);
        Assert.False(p!.LadoNoAmbiente);
    }

    [Fact]
    public void Cota_Sem_Ambiente_Nao_E_Julgada()
    {
        var p = ProjetorParede.Projetar(1.5, -0.40, 5.0, new[] { new ParedeCena("alta", 0, 0, 3, 0, 0.2, 0, 8) }, ambientes: Ambientes());
        Assert.True(p!.LadoNoAmbiente);
    }

    // ---------- traçado completo
    /// <summary>
    /// Parede fina (steel frame, 12 cm) com o conector na face do lado do ambiente. A perna mínima de 15 cm empurrava o pé da prumada
    /// para ALÉM da face oposta: o tubo corria na face externa da parede (Lavanderia / Projeção Cobertura).
    /// </summary>
    [Theory]
    [InlineData(0.07)]    // conector 1 cm à frente da face (face em y = 0,06)
    [InlineData(0.10)]
    [InlineData(0.20)]
    public void Gerar_Mantem_O_Pe_Da_Prumada_Dentro_Da_Espessura_Da_Parede(double yConector)
    {
        var parede = new ParedeCena("div", 0, 0, 3, 0, 0.12, 0, 2.8);
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", 1.5, yConector, 0, 0.90, 0, 1, 0.7) };
        var cena = new CenaHidraulica(ap, new[] { parede }, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Caixa", 0.5, 1.5, 0.5, 0, -1), Ambientes: Ambientes());
        var plano = GeradorTracadoAguaFria.Gerar(cena);
        var seg = plano.Segmentos.Where(s => s.AparelhoId == "t1").ToList();
        Assert.NotEmpty(seg);
        double faceExterna = -0.06;
        Assert.All(seg.SelectMany(s => s.Pontos), pt => Assert.True(pt.Y >= faceExterna - 1e-6, $"ponto ({pt.X:F2}; {pt.Y:F2}) passou da face externa da parede (y = {faceExterna})"));
        Assert.Empty(AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()).Where(f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente));
    }

    [Fact]
    public void Conector_Dentro_Da_Parede_Mantem_A_Prumada_Dentro_Da_Parede_Do_Lado_Do_Aparelho()
    {
        var parede = new ParedeCena("div", 0, 0, 3, 0, 0.12, 0, 2.8);
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", 1.5, 0.02, 0, 0.90, 0, 1, 0.7) };
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { parede }, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Caixa", 0.5, 1.5, 0.5, 0, -1), Ambientes: Ambientes()));
        // a prumada desce DENTRO da parede, na metade do lado do aparelho (y ≥ 0): nunca à frente dela nem na metade oposta
        Assert.DoesNotContain(plano.Alertas, a => a.Contains("para a frente da parede"));
        Assert.All(plano.Segmentos.Where(s => s.AparelhoId == "t1").SelectMany(s => s.Pontos), p => Assert.True(p.Y >= -1e-6, $"y = {p.Y:F3}"));
    }

    [Fact]
    public void Gerar_Sem_Ambientes_Tambem_Nao_Passa_Da_Face_Externa()
    {
        var parede = new ParedeCena("div", 0, 0, 3, 0, 0.12, 0, 2.8);
        var ap = new List<AparelhoCena> { new("t1", "Tanque 01", "Tanque", 1.5, 0.07, 0, 0.90, 0, 1, 0.7) };
        var plano = GeradorTracadoAguaFria.Gerar(new CenaHidraulica(ap, new[] { parede }, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Caixa", 0.5, 1.5, 0.5, 0, -1)));
        Assert.All(plano.Segmentos.Where(s => s.AparelhoId == "t1").SelectMany(s => s.Pontos), pt => Assert.True(pt.Y >= -0.06 - 1e-6, $"y = {pt.Y:F2}"));
    }

    // ---------- rejeição de trechos
    private static PlanoDeTracado Plano(string rotulo, params Ponto3[] pts)
        => new(new[] { new SegmentoTracado(rotulo, "Água Fria", 25, 0, pts) }, new List<string>());

    [Fact]
    public void Trecho_Em_Area_Externa_E_Rejeitado()
    {
        var plano = Plano("Tubo 01", new Ponto3(0.5, 1.0, 1.2), new Ponto3(0.5, -2.0, 1.2));   // atravessa a parede e corre na Projeção Cobertura
        var f = AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()).Where(x => x.Tipo == TipoFalhaPlano.ForaDoAmbiente).ToList();
        Assert.Single(f);
        Assert.Contains("área externa", f[0].Mensagem);
    }

    [Fact]
    public void Trecho_Fora_De_Todos_Os_Ambientes_E_Rejeitado()
    {
        var plano = Plano("Tubo 01", new Ponto3(1.0, 1.0, 1.2), new Ponto3(6.0, 1.0, 1.2));      // sai pela lateral, fora da planta
        Assert.Contains(AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()), f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente && f.Mensagem.Contains("fora de qualquer"));
    }

    [Fact]
    public void Trecho_No_Eixo_Da_Parede_E_Dentro_Do_Ambiente_Passa()
    {
        var plano = Plano("Tubo 01", new Ponto3(0.5, 0.0, 1.2), new Ponto3(2.5, 0.0, 1.2), new Ponto3(2.5, 2.0, 1.2));
        Assert.DoesNotContain(AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()), f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente);
    }

    [Fact]
    public void Barrilete_Acima_Dos_Ambientes_Nao_E_Julgado()
    {
        var plano = Plano("Barrilete", new Ponto3(0.0, 9.0, 3.5), new Ponto3(9.0, 9.0, 3.5));
        Assert.DoesNotContain(AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()), f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente);
    }

    [Fact]
    public void Alimentacao_Que_Sai_Do_Reservatorio_Externo_Nao_E_Julgada()
    {
        var plano = Plano("Tubo 01 - alimentação", new Ponto3(1.0, -2.0, 1.2), new Ponto3(1.0, 1.0, 1.2));
        Assert.DoesNotContain(AuditorPlanoTracado.Auditar(plano, ambientes: Ambientes()), f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente);
    }

    [Fact]
    public void Sem_Ambientes_A_Auditoria_Nao_Muda()
    {
        var plano = Plano("Tubo 01", new Ponto3(0.5, 1.0, 1.2), new Ponto3(0.5, -2.0, 1.2));
        Assert.DoesNotContain(AuditorPlanoTracado.Auditar(plano), f => f.Tipo == TipoFalhaPlano.ForaDoAmbiente);
    }

    // ---------- tês
    [Fact]
    public void Te_Previsto_Sem_Derivacao_Nao_E_Criado_E_Te_Real_Permanece()
    {
        var corrida = new SegmentoTracado("Tubo 01", "Água Fria", 25, 0, new[] { new Ponto3(0, 0, 1), new Ponto3(2, 0, 1) });
        var deriv = new SegmentoTracado("Tubo 02", "Água Fria", 20, 0, new[] { new Ponto3(1, 0, 1), new Ponto3(1, 1, 1) });
        var tes = new[] { new Ponto3(1, 0, 1), new Ponto3(0, 0, 1) };   // o 2º é só a ponta da corrida: 1 ponta, sem derivação
        var plano = new PlanoDeTracado(new[] { corrida, deriv }, new List<string>(), tes);
        var uteis = AuditorPlanoTracado.TesComTresPontas(plano);
        Assert.Single(uteis);
        Assert.Equal(1.0, uteis[0].X, 6);
    }
}
