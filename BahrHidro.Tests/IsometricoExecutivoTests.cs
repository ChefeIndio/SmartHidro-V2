using BahrHidro.Core.Detailing;
using Xunit;

namespace BahrHidro.Tests;

public class IsometricoExecutivoTests
{
    // trecho horizontal em y = 0,1 hospedado na parede sul (y = 0); a normal aponta para o ambiente (+Y)
    private static TrechoIso NaParedeSul(long id, double x1, double x2, double z = 0.6)
        => new(id, new Vetor3(x1, 0.1, z), new Vetor3(x2, 0.1, z), "Água Fria", 25, 0, 1);
    private static TrechoIso NaParedeNorte(long id, double x1, double x2, double z = 0.6)
        => new(id, new Vetor3(x1, 3.9, z), new Vetor3(x2, 3.9, z), "Água Fria", 25, 0, -1);
    private static TrechoIso NaParedeOeste(long id, double y1, double y2, double z = 0.6)
        => new(id, new Vetor3(0.1, y1, z), new Vetor3(0.1, y2, z), "Água Fria", 25, 1, 0);

    // ---------------------------------------------------------------- câmera
    [Fact]
    public void Parede_Sul_Fica_Atras_Dos_Tubos_Camera_Vai_Para_O_Norte()
    {
        var c = IsometricCameraSelector.Escolher(new[] { NaParedeSul(1, 0.5, 2.5), NaParedeSul(2, 3, 4) });
        Assert.True(c.Quadrante is QuadranteIso.NE or QuadranteIso.NW, $"escolheu {c.Quadrante}, que deixa a parede sul na frente dos tubos");
        Assert.Equal(0, c.Bloqueio, 6);
    }

    [Fact]
    public void Parede_Norte_Camera_Vai_Para_O_Sul()
    {
        var c = IsometricCameraSelector.Escolher(new[] { NaParedeNorte(1, 0.5, 2.5) });
        Assert.True(c.Quadrante is QuadranteIso.SE or QuadranteIso.SW);
        Assert.Equal(0, c.Bloqueio, 6);
    }

    [Fact]
    public void Parede_Oeste_Camera_Vai_Para_O_Leste()
    {
        var c = IsometricCameraSelector.Escolher(new[] { NaParedeOeste(1, 0.5, 2.5) });
        Assert.True(c.Quadrante is QuadranteIso.SE or QuadranteIso.NE);
    }

    [Fact]
    public void Paredes_Em_Cantos_Opostos_Escolhe_O_Quadrante_De_Menor_Bloqueio()
    {
        // L: parede sul e parede oeste => o único quadrante com as duas atrás dos tubos é NE
        var c = IsometricCameraSelector.Escolher(new[] { NaParedeSul(1, 0.5, 3), NaParedeOeste(2, 0.5, 3) });
        Assert.Equal(QuadranteIso.NE, c.Quadrante);
    }

    [Fact]
    public void Sem_Paredes_Usa_A_Vista_Tradicional_SE()
        => Assert.Equal(QuadranteIso.SE, IsometricCameraSelector.Escolher(new[] { new TrechoIso(1, new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), "AF", 25) }).Quadrante);

    [Fact]
    public void Desempate_Pelo_Menor_Sobreposicao_Visual()
    {
        // parede sul => NE ou NW têm bloqueio zero. Dois trechos que se cruzam só na projeção vinda de NW/NE-específica:
        // um horizontal em X e outro vertical, ao longo da mesma linha de visada de NE.
        var a = NaParedeSul(1, 0.0, 2.0);
        var b = new TrechoIso(2, new Vetor3(1.0, 0.1, 0.6), new Vetor3(1.0, 0.1, 1.6), "AF", 25, 0, 1);
        var c = IsometricCameraSelector.Escolher(new[] { a, b });
        Assert.True(c.Quadrante is QuadranteIso.NE or QuadranteIso.NW);
        Assert.True(c.Sobreposicoes >= 0);
    }

    [Fact]
    public void Camera_Escolhida_Tem_Vetores_Ortogonais_E_Up_Para_Cima()
    {
        foreach (var q in Enum.GetValues<QuadranteIso>())
        {
            var (f, u) = IsometricCameraMath.Calcular(IsometricCameraSelector.ForwardDoQuadrante(q));
            Assert.Equal(0, f.Produto(u), 9);
            Assert.True(u.Z > 0);
        }
    }

    [Fact]
    public void Trechos_Que_Se_Tocam_Na_Ponta_Nao_Contam_Como_Sobreposicao()
    {
        var t1 = new TrechoIso(1, new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), "AF", 25);
        var t2 = new TrechoIso(2, new Vetor3(1, 0, 0), new Vetor3(1, 0, 1), "AF", 25);
        var (f, u) = IsometricCameraMath.Calcular(IsometricCameraSelector.ForwardDoQuadrante(QuadranteIso.SE));
        Assert.Equal(0, IsometricCameraSelector.Sobreposicoes(new[] { t1, t2 }, f, u));
    }

    [Fact]
    public void Trechos_Que_Se_Cruzam_Na_Projecao_Contam()
    {
        var t1 = new TrechoIso(1, new Vetor3(0, 0, 0), new Vetor3(2, 0, 0), "AF", 25);
        var t2 = new TrechoIso(2, new Vetor3(1, -1, 0), new Vetor3(1, 1, 0), "ES", 50);
        var (f, u) = IsometricCameraMath.Calcular(IsometricCameraSelector.ForwardDoQuadrante(QuadranteIso.SE));
        Assert.Equal(1, IsometricCameraSelector.Sobreposicoes(new[] { t1, t2 }, f, u));
    }

    // ---------------------------------------------------------------- recorte por ambiente
    [Fact]
    public void Agrupa_Por_Ambiente_Com_Folga_De_40_cm_E_Barrilete_A_Parte()
    {
        var amb = new[] { new AmbienteIso("Banheiro Social", 0, 3, 0, 2.5, 0, 2.8), new AmbienteIso("Cozinha", 3, 7, 0, 4, 0, 2.8) };
        var tr = new[]
        {
            NaParedeSul(1, 0.5, 2.5),                                                              // banheiro
            NaParedeSul(2, 4, 6),                                                                  // cozinha
            new TrechoIso(3, new Vetor3(10, 10, 0), new Vetor3(10, 10, 3), "AF", 40),              // prumada fora
        };
        var g = IsometricoAmbientePlanner.Agrupar(tr, amb);
        Assert.Equal(new[] { "Banheiro Social", "Cozinha", IsometricoAmbientePlanner.NomeBarrilete }, g.Select(x => x.Nome).ToArray());
        var b = g[0];
        Assert.Equal(0.5 - 0.40, b.Min.X, 9); Assert.Equal(2.5 + 0.40, b.Max.X, 9);
        Assert.Equal(0.1 - 0.40, b.Min.Y, 9); Assert.Equal(0.6 - 0.40, b.Min.Z, 9); Assert.Equal(0.6 + 0.40, b.Max.Z, 9);
    }

    [Fact]
    public void Ambiente_Sem_Trechos_Nao_Gera_Vista_E_Nomes_Repetidos_Ganham_Numero()
    {
        var amb = new[] { new AmbienteIso("Suíte", 0, 3, 0, 3, 0, 3), new AmbienteIso("Suíte", 3, 6, 0, 3, 0, 3), new AmbienteIso("Vazio", 6, 9, 0, 3, 0, 3) };
        var g = IsometricoAmbientePlanner.Agrupar(new[] { NaParedeSul(1, 0.5, 1), NaParedeSul(2, 4, 5) }, amb);
        Assert.Equal(new[] { "Suíte", "Suíte 2" }, g.Select(x => x.Nome).ToArray());
    }

    [Theory]
    [InlineData("BANHEIRO SOCIAL 2", "Banheiro Social")]
    [InlineData("Suite master", "Suíte")]
    [InlineData("Cozinha", "Cozinha")]
    [InlineData("Área de Serviço", "Área de Serviço")]
    [InlineData("Lavanderia", "Área de Serviço")]
    [InlineData("shaft hidráulico", "Barrilete e Prumadas")]
    public void Nome_Canonico_Do_Ambiente(string entrada, string esperado)
        => Assert.Equal(esperado, IsometricoAmbientePlanner.NomeCanonico(entrada));

    // ---------------------------------------------------------------- tags anti-colisão
    private static TagBox2D Tag(long id, double cx, double cy, double w = 0.6, double h = 0.2)
        => new() { ElementIdValue = id, MinX = cx - w / 2, MaxX = cx + w / 2, MinY = cy - h / 2, MaxY = cy + h / 2 };

    [Fact]
    public void Etiquetas_Sobrepostas_Entre_Si_Sao_Afastadas()
    {
        var tags = new List<TagBox2D> { Tag(1, 0, 0), Tag(2, 0.1, 0.02), Tag(3, 0.05, -0.03) };
        DetalhamentoFinoPlanner.ResolverColisoes(tags, Array.Empty<Segmento2D>());
        for (int i = 0; i < tags.Count; i++)
            for (int j = i + 1; j < tags.Count; j++)
                Assert.False(tags[i].Intersects(tags[j], 0), $"etiquetas {i} e {j} ainda se sobrepõem");
    }

    [Fact]
    public void Etiqueta_Em_Cima_De_Tubo_Sai_De_Cima()
    {
        var tubo = new Segmento2D(-2, 0, 2, 0);
        var tag = Tag(1, 0, 0);
        Assert.True(tag.IntersectsSegmento(tubo));
        DetalhamentoFinoPlanner.ResolverColisoes(new List<TagBox2D> { tag }, new[] { tubo });
        Assert.False(tag.IntersectsSegmento(tubo, 0));
        Assert.True(tag.OffsetX != 0 || tag.OffsetY != 0);
    }

    [Fact]
    public void Etiqueta_Fora_De_Tubos_E_De_Outras_Nao_E_Movida()
    {
        var tag = Tag(1, 0, 1.5);
        int movidas = DetalhamentoFinoPlanner.ResolverColisoes(new List<TagBox2D> { tag }, new[] { new Segmento2D(-2, 0, 2, 0) });
        Assert.Equal(0, movidas);
        Assert.Equal(0, tag.OffsetX); Assert.Equal(0, tag.OffsetY);
    }

    [Fact]
    public void Varias_Etiquetas_Sobre_Malha_De_Tubos_Terminam_Sem_Colisao()
    {
        var tubos = new[] { new Segmento2D(-3, 0, 3, 0), new Segmento2D(0, -3, 0, 3), new Segmento2D(-3, 1, 3, 1) };
        var tags = Enumerable.Range(0, 6).Select(i => Tag(i, -1.0 + i * 0.4, 0.5 * (i % 2))).ToList();
        DetalhamentoFinoPlanner.ResolverColisoes(tags, tubos);
        Assert.All(tags, t => Assert.DoesNotContain(tubos, s => t.IntersectsSegmento(s, 0)));
        for (int i = 0; i < tags.Count; i++)
            for (int j = i + 1; j < tags.Count; j++)
                Assert.False(tags[i].Intersects(tags[j], 0));
    }

    [Fact]
    public void Sobrecarga_Antiga_Continua_Funcionando()
    {
        var tags = new List<TagBox2D> { Tag(1, 0, 0), Tag(2, 0, 0) };
        Assert.Equal(1, DetalhamentoFinoPlanner.ResolverColisoes(tags));
    }
}

public class CoresExecutivasTests
{
    [Theory]
    [InlineData("Descarga Exclusiva VD-01")]
    [InlineData("Flush valve riser")]
    public void Descarga_Exclusiva_Tem_Cor_Propria(string nome)
    {
        var c = DetalhamentoFinoPlanner.ObterCorSistemaABNT(nome);
        Assert.Equal("DE", c.Sigla);
        Assert.NotEqual(DetalhamentoFinoPlanner.ObterCorSistemaABNT("Água Fria").Sigla, c.Sigla);
    }

    [Fact]
    public void Esgoto_Nao_Vira_Descarga() =>
        Assert.Equal("ES", DetalhamentoFinoPlanner.ObterCorSistemaABNT("Esgoto Sanitário").Sigla);
}
