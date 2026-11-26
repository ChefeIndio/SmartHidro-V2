using BahrHidro.Core.Hydraulic.Sewer;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Auditoria C11 — caimento planejado pelo sentido do fluxo (a partir da saída), sem subir junções e
/// preservando o desnível dos verticais. Antes: a extremidade "b" de cada tubo era baixada isoladamente.
/// </summary>
public class CaimentoEsgotoTests
{
    [Fact]
    public void Cadeia_AcumulaDesnivelDeMontanteParaJusante()
    {
        // aparelho (fixo) —2 m— A —3 m— Saída, tudo a 0,00 m, i = 2%
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Ap", 0, Fixa: true), new JuncaoEsgoto("A", 0), new JuncaoEsgoto("S", 0) },
            new[] { new TrechoEsgoto("t1", "Ap", "A", 2.0, 2.0), new TrechoEsgoto("t2", "A", "S", 3.0, 2.0) },
            "S");

        Assert.Equal(0.0, plano.CotaAlvoPorJuncao["Ap"], 6);
        Assert.Equal(-0.04, plano.CotaAlvoPorJuncao["A"], 6);
        Assert.Equal(-0.10, plano.CotaAlvoPorJuncao["S"], 6);   // REGRESSÃO: antes cada tubo descia sozinho, gerando degraus
        Assert.All(plano.Trechos, t => Assert.True(t.DeclividadeResultantePercent >= 2.0 - 1e-6));
        Assert.Empty(plano.Alertas);
    }

    [Fact]
    public void SentidoDoFluxo_NaoDependeDaOrdemDasPontasDoTubo()
    {
        // Mesmo caso, com as pontas dos trechos invertidas: antes a ponta "b" era baixada mesmo sendo a de montante
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Ap", 0, Fixa: true), new JuncaoEsgoto("A", 0), new JuncaoEsgoto("S", 0) },
            new[] { new TrechoEsgoto("t1", "A", "Ap", 2.0, 2.0), new TrechoEsgoto("t2", "S", "A", 3.0, 2.0) },
            "S");

        var t1 = plano.Trechos.Single(t => t.Id == "t1");
        Assert.Equal("Ap", t1.JuncaoMontante);
        Assert.Equal("A", t1.JuncaoJusante);
        Assert.Equal(-0.10, plano.CotaAlvoPorJuncao["S"], 6);
    }

    [Fact]
    public void JuncaoJaMaisBaixa_NaoSobe()
    {
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Ap", 0, Fixa: true), new JuncaoEsgoto("S", -0.50) },
            new[] { new TrechoEsgoto("t", "Ap", "S", 2.0, 2.0) },
            "S");

        Assert.Equal(-0.50, plano.CotaAlvoPorJuncao["S"], 6);
        Assert.Equal(0.0, plano.DeslocamentoPorJuncao["S"], 6);
    }

    [Fact]
    public void Confluencia_UsaOMaisDesfavoravelDosMontantes()
    {
        // Dois ramais chegam em J: um de 1 m e outro de 4 m (i = 2%), saída a 1 m de J
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("R1", 0, true), new JuncaoEsgoto("R2", 0, true), new JuncaoEsgoto("J", 0), new JuncaoEsgoto("S", 0) },
            new[]
            {
                new TrechoEsgoto("a", "R1", "J", 1.0, 2.0),
                new TrechoEsgoto("b", "R2", "J", 4.0, 2.0),
                new TrechoEsgoto("c", "J", "S", 1.0, 1.0)
            },
            "S");

        Assert.Equal(-0.08, plano.CotaAlvoPorJuncao["J"], 6);   // governa o ramal de 4 m
        Assert.Equal(-0.09, plano.CotaAlvoPorJuncao["S"], 6);
    }

    [Fact]
    public void Vertical_PreservaODesnivelOriginal()
    {
        // Topo do tubo de queda a 3,00 m, base a 0,00 m; da base, 4 m horizontais a 1% até a saída
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Topo", 3.0, true), new JuncaoEsgoto("Base", 0.0), new JuncaoEsgoto("S", 0.0) },
            new[] { new TrechoEsgoto("tq", "Topo", "Base", 0.0, 0.0, Vertical: true), new TrechoEsgoto("sub", "Base", "S", 4.0, 1.0) },
            "S");

        Assert.Equal(0.0, plano.CotaAlvoPorJuncao["Base"], 6);
        Assert.Equal(-0.04, plano.CotaAlvoPorJuncao["S"], 6);
    }

    [Fact]
    public void SaidaFixa_NaoComportaCaimento_GeraAlerta()
    {
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Ap", 0, true), new JuncaoEsgoto("S", 0, Fixa: true) },
            new[] { new TrechoEsgoto("t", "Ap", "S", 2.0, 2.0) },
            "S");

        Assert.Equal(0.0, plano.CotaAlvoPorJuncao["S"], 6);
        Assert.Contains(plano.Alertas, a => a.Contains("Junção fixa 'S'"));
        Assert.Contains(plano.Alertas, a => a.Contains("ficou com 0,00%") || a.Contains("ficou com 0.00%"));
    }

    [Fact]
    public void AnelETrechoSolto_SaoRelatados()
    {
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("A", 0), new JuncaoEsgoto("B", 0), new JuncaoEsgoto("S", 0), new JuncaoEsgoto("X", 0), new JuncaoEsgoto("Y", 0) },
            new[]
            {
                new TrechoEsgoto("ab", "A", "B", 1, 2), new TrechoEsgoto("bs", "B", "S", 1, 2), new TrechoEsgoto("as", "A", "S", 1, 2),
                new TrechoEsgoto("xy", "X", "Y", 1, 2)
            },
            "S");

        Assert.Contains(plano.Alertas, a => a.Contains("anel"));
        Assert.Contains(plano.Alertas, a => a.Contains("'xy' não está ligado"));
        Assert.Equal(0.0, plano.DeslocamentoPorJuncao["X"], 6);
    }

    [Fact]
    public void RebaixamentoExcessivo_GeraAlerta()
    {
        var plano = SewerSlopePlanner.Planejar(
            new[] { new JuncaoEsgoto("Ap", 0, true), new JuncaoEsgoto("S", 0) },
            new[] { new TrechoEsgoto("t", "Ap", "S", 100.0, 2.0) },   // 2,00 m de desnível
            "S",
            rebaixamentoMaximoM: 1.50);

        Assert.Contains(plano.Alertas, a => a.Contains("rebaixada"));
    }
}
