using BahrHidro.Core.Detailing;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Traçado automático limpo (sem API): ramais por parede, tronco alinhado a parede, ligações únicas no tronco,
/// quadro ortogonal do prédio e limpeza de polilinhas. Cada teste "REGRESSÃO" descreve um defeito do desenho antigo.
/// </summary>
public class PlanejadorRamaisAguaFriaTests
{
    // Parede ao longo de U (V constante), normal apontando para +V (sinal = +1) ou -V (sinal = -1)
    private static AlvoRamalAF AlvoParedeU(string id, double u, double v, int sinal = 1) => new(id, u, v, 0, sinal);
    // Parede ao longo de V (U constante), normal para +U (sinal = +1) ou -U
    private static AlvoRamalAF AlvoParedeV(string id, double u, double v, int sinal = 1) => new(id, u, v, sinal, 0);

    private static List<AlvoRamalAF> BanheiroECozinha() => new()
    {
        AlvoParedeU("B1", 0.3, 0.0), AlvoParedeU("B2", 0.8, 0.0), AlvoParedeU("B3", 1.4, 0.0), AlvoParedeU("B4", 1.9, 0.0),
        AlvoParedeU("K1", 0.5, 5.0, -1), AlvoParedeU("K2", 1.2, 5.0, -1)
    };

    // ------------------------------------------------------------------ quadro ortogonal
    [Fact]
    public void Angulo_PredioAlinhado_ENulo()
    {
        var dirs = new[] { (0.0, 1.0, 1.0), (0.0, -1.0, 1.0), (1.0, 0.0, 1.0), (-1.0, 0.0, 1.0) };
        Assert.Equal(0.0, QuadroOrtogonal.EstimarAngulo(dirs));
    }

    [Fact]
    public void Angulo_PredioGirado30Graus_E_Detectado()
    {
        double t = 30 * Math.PI / 180;
        var dirs = new[] { (-Math.Sin(t), Math.Cos(t), 1.0), (Math.Sin(t), -Math.Cos(t), 1.0), (Math.Cos(t), Math.Sin(t), 1.0) };
        Assert.Equal(t, QuadroOrtogonal.EstimarAngulo(dirs), 6);
    }

    [Fact]
    public void Angulo_DirecoesAmbiguas_ViramZero() =>
        Assert.Equal(0.0, QuadroOrtogonal.EstimarAngulo(new[] { (1.0, 0.0, 1.0), (Math.Cos(Math.PI / 4), Math.Sin(Math.PI / 4), 1.0) }));

    [Fact]
    public void LocalEMundo_SaoInversos()
    {
        double t = 0.4;
        var l = QuadroOrtogonal.ParaLocal(3.2, -1.7, t);
        var (x, y) = QuadroOrtogonal.ParaMundo(l.U, l.V, t);
        Assert.Equal(3.2, x, 9);
        Assert.Equal(-1.7, y, 9);
    }

    // ------------------------------------------------------------------ espaçamento
    [Fact]
    public void Espacamento_RespeitaMinimoMantemOrdemECentro()
    {
        var orig = new[] { 1.00, 1.04, 1.08 };
        var r = PlanejadorRamaisAguaFria.ResolverEspacamento(orig, 0.12);

        Assert.True(r[1] - r[0] >= 0.12 - 1e-9);
        Assert.True(r[2] - r[1] >= 0.12 - 1e-9);
        Assert.Equal(orig.Average(), r.Average(), 9);   // não desloca o conjunto
    }

    [Fact]
    public void Espacamento_PosicoesJaAfastadas_NaoMudam()
    {
        var orig = new[] { 0.3, 0.8, 1.4 };
        Assert.Equal(orig, PlanejadorRamaisAguaFria.ResolverEspacamento(orig, 0.12));
    }

    // ------------------------------------------------------------------ ramais por parede
    [Fact]
    public void AparelhosDaMesmaParede_FormamUmRamalSo()
    {
        // REGRESSÃO: antes, cada aparelho tinha o seu caminho até o tronco (pente de tubos paralelos)
        var plano = PlanejadorRamaisAguaFria.Planejar(BanheiroECozinha(), new Ponto2(-1, 2.5));

        Assert.Equal(2, plano.Ramais.Count);
        Assert.Equal(new[] { 4, 2 }, plano.Ramais.Select(r => r.Prumadas.Count).OrderByDescending(n => n).ToArray());
        Assert.All(plano.Ramais, r => Assert.True(r.ParedeAoLongoDeU));
    }

    [Fact]
    public void ParedesDistantes_NaoSaoAgrupadas()
    {
        var plano = PlanejadorRamaisAguaFria.Planejar(
            new[] { AlvoParedeU("a", 0.5, 0.0), AlvoParedeU("b", 0.5, 3.0) }, new Ponto2(-1, 1));
        Assert.Equal(2, plano.Ramais.Count);
    }

    [Fact]
    public void AparelhosMuitoDistantesNaMesmaParede_DividemRamal()
    {
        var plano = PlanejadorRamaisAguaFria.Planejar(
            new[] { AlvoParedeU("a", 0.5, 0.0), AlvoParedeU("b", 1.0, 0.0), AlvoParedeU("c", 8.0, 0.0) }, new Ponto2(-1, 1));
        Assert.Equal(2, plano.Ramais.Count);
    }

    [Fact]
    public void Prumadas_VizinhasGanhamEspacoParaAsConexoes()
    {
        // REGRESSÃO: aparelhos a menos de 8 cm geravam "jogos" de 10 cm no tronco (zigue-zague sem função)
        var plano = PlanejadorRamaisAguaFria.Planejar(
            new[] { AlvoParedeU("a", 1.00, 0.0), AlvoParedeU("b", 1.04, 0.0), AlvoParedeU("c", 1.08, 0.0) }, new Ponto2(-1, 1));

        var ramal = Assert.Single(plano.Ramais);
        var along = ramal.Prumadas.Select(p => p.AlongM).OrderBy(x => x).ToList();
        Assert.True(along[1] - along[0] >= 0.12 - 1e-9 && along[2] - along[1] >= 0.12 - 1e-9);
        Assert.Equal(new[] { "a", "b", "c" }, ramal.Prumadas.OrderBy(p => p.AlongM).Select(p => p.AlvoId).ToArray());
    }

    // ------------------------------------------------------------------ tronco
    [Fact]
    public void Tronco_NaoAtravessaRamalPerpendicular_EFicaEmCoordenadaDeParede()
    {
        var plano = PlanejadorRamaisAguaFria.Planejar(BanheiroECozinha(), new Ponto2(-1, 2.5));

        Assert.NotNull(plano.Tronco);
        Assert.False(plano.Tronco!.AoLongoDeU);                       // 5 m em V contra 2,9 m em U
        Assert.All(plano.Ramais, r => Assert.Equal(LigacaoRamal.ProlongamentoAteTronco, r.Ligacao));

        double k = plano.Tronco.CoordM;
        foreach (var r in plano.Ramais)
        {
            double min = r.Prumadas.Min(p => p.AlongM), max = r.Prumadas.Max(p => p.AlongM);
            Assert.False(k > min + 0.05 && k < max - 0.05, $"tronco em {k} cruza o ramal [{min}, {max}] (cruzamento de 4 vias)");
            Assert.Equal(k, r.AlongLigacaoM, 9);
        }
    }

    [Fact]
    public void Tronco_AlinhaAParedeQuandoHaRamalParaleloAEle()
    {
        // fiadas largas em U (3,5 m) e pouco afastamento em V (2 m): tronco ao longo de U
        var alvos = new List<AlvoRamalAF>
        {
            AlvoParedeU("a", 0.5, 0.0), AlvoParedeU("b", 2.5, 0.0), AlvoParedeU("c", 4.5, 0.0),
            AlvoParedeU("d", 1.0, 2.0, -1), AlvoParedeU("e", 3.0, 2.0, -1)
        };
        var plano = PlanejadorRamaisAguaFria.Planejar(alvos, new Ponto2(-1, 1));

        Assert.True(plano.Tronco!.AoLongoDeU);
        Assert.Contains(plano.Tronco.CoordM, new[] { 0.0, 2.0 });      // sobre uma parede, não na média
        Assert.Contains(plano.Ramais, r => r.Ligacao == LigacaoRamal.NoTronco);
        var derivado = plano.Ramais.Single(r => r.Ligacao == LigacaoRamal.DerivacaoPerpendicular);

        // a ligação prolonga a linha 0,15 m além da última prumada, no lado do tronco
        var along = derivado.Prumadas.Select(p => p.AlongM).ToList();
        double esperado = derivado.LadoLigacao > 0 ? along.Max() + 0.15 : along.Min() - 0.15;
        Assert.Equal(esperado, derivado.AlongLigacaoM, 6);
    }

    [Fact]
    public void LigacoesNoTronco_NuncaCoincidem()
    {
        // duas paredes paralelas ao tronco cujas ligações cairiam na mesma coordenada do tronco
        var alvos = new List<AlvoRamalAF>
        {
            AlvoParedeU("a", 1.0, 0.0), AlvoParedeU("b", 2.0, 0.0),
            AlvoParedeU("c", 1.0, 2.0, -1), AlvoParedeU("d", 2.0, 2.0, -1),
            AlvoParedeU("e", 1.0, 4.0), AlvoParedeU("f", 2.0, 4.0)
        };
        var plano = PlanejadorRamaisAguaFria.Planejar(alvos, new Ponto2(1.5, 1.0));

        var coords = new List<double> { 1.5 };
        foreach (var r in plano.Ramais)
        {
            if (r.Ligacao == LigacaoRamal.DerivacaoPerpendicular) coords.Add(r.AlongLigacaoM);
            if (r.Ligacao == LigacaoRamal.NoTronco) coords.AddRange(r.Prumadas.Select(p => p.AlongM));
        }
        for (int i = 0; i < coords.Count; i++)
            for (int j = i + 1; j < coords.Count; j++)
                Assert.True(Math.Abs(coords[i] - coords[j]) >= 0.12 - 1e-9, $"ligações em {coords[i]} e {coords[j]} coincidem");
    }

    [Fact]
    public void UmRamalSemOrigem_NaoTemTronco()
    {
        var plano = PlanejadorRamaisAguaFria.Planejar(new[] { AlvoParedeU("a", 0.5, 0.0), AlvoParedeU("b", 1.2, 0.0) });
        Assert.Null(plano.Tronco);
        Assert.Equal(LigacaoRamal.SemTronco, Assert.Single(plano.Ramais).Ligacao);
    }

    [Fact]
    public void ParedePerpendicularAoTronco_ProlongaALinhaAteEle()
    {
        var alvos = new List<AlvoRamalAF>
        {
            AlvoParedeU("a", 0.5, 0.0), AlvoParedeU("b", 2.5, 0.0), AlvoParedeU("c", 4.5, 0.0),   // ao longo de U
            AlvoParedeV("d", 0.0, 1.0), AlvoParedeV("e", 0.0, 1.8)                                  // ao longo de V
        };
        var plano = PlanejadorRamaisAguaFria.Planejar(alvos, new Ponto2(5.5, 1.0));
        Assert.NotNull(plano.Tronco);
        Assert.All(plano.Ramais, r => Assert.True(
            r.Ligacao is LigacaoRamal.NoTronco or LigacaoRamal.DerivacaoPerpendicular or LigacaoRamal.ProlongamentoAteTronco));
    }

    // ------------------------------------------------------------------ comparação com o desenho antigo
    /// <summary>Comprimento horizontal do desenho novo: linhas, ligações, tronco e ligação da origem.</summary>
    private static double ComprimentoNovo(PlanoRamaisAguaFria p, Ponto2 origem)
    {
        double total = 0;
        var coordsTronco = new List<double>();
        double k = p.Tronco!.CoordM;
        coordsTronco.Add(p.Tronco.AoLongoDeU ? origem.U : origem.V);
        total += Math.Abs(k - (p.Tronco.AoLongoDeU ? origem.V : origem.U));

        foreach (var r in p.Ramais)
        {
            var a = r.Prumadas.Select(x => x.AlongM).ToList();
            switch (r.Ligacao)
            {
                case LigacaoRamal.ProlongamentoAteTronco:
                    total += Math.Max(a.Max(), r.AlongLigacaoM) - Math.Min(a.Min(), r.AlongLigacaoM);
                    coordsTronco.Add(r.CoordLinhaM);
                    break;
                case LigacaoRamal.DerivacaoPerpendicular:
                    total += Math.Max(a.Max(), r.AlongLigacaoM) - Math.Min(a.Min(), r.AlongLigacaoM) + Math.Abs(r.CoordLinhaM - k);
                    coordsTronco.Add(r.AlongLigacaoM);
                    break;
                case LigacaoRamal.NoTronco:
                    coordsTronco.AddRange(a);
                    break;
            }
        }
        return total + (coordsTronco.Max() - coordsTronco.Min());
    }

    /// <summary>
    /// Estimativa do desenho antigo: tronco reto pelo eixo de maior extensão, na coordenada da origem, e um
    /// caminho independente por aparelho (perpendicular à parede até a coordenada do tronco).
    /// </summary>
    private static double ComprimentoAntigo(List<AlvoRamalAF> alvos, Ponto2 origem)
    {
        bool tronAlongX = (alvos.Max(a => a.U) - alvos.Min(a => a.U)) >= (alvos.Max(a => a.V) - alvos.Min(a => a.V));
        double constTronco = tronAlongX ? origem.V : origem.U;
        double ramais = alvos.Sum(a => Math.Abs((tronAlongX ? a.V : a.U) - constTronco));
        var coords = alvos.Select(a => tronAlongX ? a.U : a.V).ToList();
        return ramais + (coords.Max() - coords.Min());
    }

    [Fact]
    public void DesenhoNovo_UsaMenosTuboQueUmCaminhoPorAparelho()
    {
        var alvos = BanheiroECozinha();
        var origem = new Ponto2(-1, 2.5);
        var plano = PlanejadorRamaisAguaFria.Planejar(alvos, origem);

        double novo = ComprimentoNovo(plano, origem), antigo = ComprimentoAntigo(alvos, origem);
        Assert.True(novo < antigo, $"novo {novo:F2} m deveria ser menor que o antigo {antigo:F2} m");
        Assert.True(plano.Ramais.Count < alvos.Count);   // 2 ramais no lugar de 6 caminhos
    }

    // ------------------------------------------------------------------ água quente
    [Fact]
    public void AguaQuente_RamalAfastadoDaParedeParaODentroDoAmbiente()
    {
        var opc = new OpcoesPlanejamentoAF { OffsetLateralM = 0.15 };
        var plano = PlanejadorRamaisAguaFria.Planejar(BanheiroECozinha(), new Ponto2(-1, 2.5), opc);

        var banheiro = plano.Ramais.Single(r => r.Prumadas.Count == 4);   // parede V=0, normal +V
        var cozinha = plano.Ramais.Single(r => r.Prumadas.Count == 2);    // parede V=5, normal −V
        Assert.Equal(0.0, banheiro.CoordParedeM, 9);
        Assert.Equal(0.15, banheiro.CoordLinhaM, 9);
        Assert.Equal(5.0, cozinha.CoordParedeM, 9);
        Assert.Equal(4.85, cozinha.CoordLinhaM, 9);
    }

    [Fact]
    public void AguaFria_SemOffset_LinhaFicaNaParede()
    {
        var plano = PlanejadorRamaisAguaFria.Planejar(BanheiroECozinha(), new Ponto2(-1, 2.5));
        Assert.All(plano.Ramais, r => Assert.Equal(r.CoordParedeM, r.CoordLinhaM, 9));
    }

    // ------------------------------------------------------------------ prédio girado
    [Fact]
    public void PredioGirado_DaOMesmoPlanoQueOAlinhado()
    {
        double t = 30 * Math.PI / 180;
        var alvos = BanheiroECozinha();
        var origem = new Ponto2(-1, 2.5);
        var referencia = PlanejadorRamaisAguaFria.Planejar(alvos, origem);

        // gira o prédio inteiro para o mundo e volta para o quadro local estimado
        (double X, double Y) Gira(double u, double v) => QuadroOrtogonal.ParaMundo(u, v, t);
        var mundo = alvos.Select(a =>
        {
            var p = Gira(a.U, a.V);
            var d = Gira(a.DirU, a.DirV);
            return (Id: a.Id, PX: p.X, PY: p.Y, DX: d.X, DY: d.Y);
        }).ToList();

        // as direções (normais das paredes) definem o quadro; os pontos só são transformados
        double thetaEstimado = QuadroOrtogonal.EstimarAngulo(mundo.Select(m => (m.DX, m.DY, 1.0)));
        Assert.Equal(t, thetaEstimado, 6);

        var locais = mundo.Select(m =>
        {
            var p = QuadroOrtogonal.ParaLocal(m.PX, m.PY, thetaEstimado);
            var d = QuadroOrtogonal.ParaLocal(m.DX, m.DY, thetaEstimado);
            return new AlvoRamalAF(m.Id, p.U, p.V, d.U, d.V);
        }).ToList();
        var o = Gira(origem.U, origem.V);
        var plano = PlanejadorRamaisAguaFria.Planejar(locais, QuadroOrtogonal.ParaLocal(o.X, o.Y, thetaEstimado));

        Assert.Equal(referencia.Ramais.Count, plano.Ramais.Count);
        Assert.Equal(referencia.Tronco!.AoLongoDeU, plano.Tronco!.AoLongoDeU);
        Assert.Equal(referencia.Tronco.CoordM, plano.Tronco.CoordM, 6);
    }

    // ------------------------------------------------------------------ limpeza de polilinha
    [Fact]
    public void Polilinha_PontosColineares_ViramUmTuboSo()
    {
        // REGRESSÃO: cada ponto colinear virava um tubo, ligado por um "joelho" de 180° que falhava
        var r = GeometriaPolilinha.RemoverColineares(new[]
        {
            new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(2, 0, 0), new Vetor3(2, 1, 0), new Vetor3(2, 2, 0)
        });
        Assert.Equal(new[] { new Vetor3(0, 0, 0), new Vetor3(2, 0, 0), new Vetor3(2, 2, 0) }, r);
    }

    [Fact]
    public void Polilinha_DuplicadosSaoRemovidos_ERetornoDe180GrausPreservado()
    {
        Assert.Equal(2, GeometriaPolilinha.RemoverColineares(new[] { new Vetor3(0, 0, 0), new Vetor3(0, 0, 0), new Vetor3(1, 0, 0) }).Count);
        Assert.Equal(3, GeometriaPolilinha.RemoverColineares(new[] { new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(0, 0, 0) }).Count);
    }

    [Fact]
    public void Polilinha_RetornoSobreOProprioTrajeto_ViraODeslocamentoLiquido()
    {
        // REGRESSÃO: linha do ramal do lado do ambiente: o tubo ia até a parede e voltava (tubos sobrepostos)
        var ida = new[] { new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(0.6, 0, 0) };
        Assert.Equal(new[] { new Vetor3(0, 0, 0), new Vetor3(0.6, 0, 0) }, GeometriaPolilinha.RemoverColineares(ida, removerRetornos: true));

        // ultrapassando o ponto de partida, o líquido é o trecho do outro lado
        var passa = new[] { new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(-0.5, 0, 0) };
        Assert.Equal(new[] { new Vetor3(0, 0, 0), new Vetor3(-0.5, 0, 0) }, GeometriaPolilinha.RemoverColineares(passa, removerRetornos: true));

        // retornos em canto (não colineares) não são tocados
        var canto = new[] { new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(1, 1, 0) };
        Assert.Equal(3, GeometriaPolilinha.RemoverColineares(canto, removerRetornos: true).Count);
    }

    [Fact]
    public void Polilinha_RetornoTotal_NaoDeixaPontosDuplicados()
    {
        var r = GeometriaPolilinha.RemoverColineares(new[] { new Vetor3(0, 0, 0), new Vetor3(1, 0, 0), new Vetor3(0, 0, 0) }, removerRetornos: true);
        Assert.Single(r);
    }

    [Fact]
    public void Polilinha_Vertical_E_Horizontal_MantemOsCantos()
    {
        var r = GeometriaPolilinha.RemoverColineares(new[]
        {
            new Vetor3(0, 0, 0), new Vetor3(0, 0, 1), new Vetor3(0, 0, 2.6), new Vetor3(0, 1.5, 2.6)
        });
        Assert.Equal(3, r.Count);
        Assert.Equal(new Vetor3(0, 0, 2.6), r[1]);
    }
}
