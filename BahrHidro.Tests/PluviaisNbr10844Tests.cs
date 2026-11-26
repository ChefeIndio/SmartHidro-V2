using BahrHidro.Core.Hydraulic.Rainwater;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Auditoria C1 — valores conferidos com a ABNT NBR 10844:1989 (Tabelas 1, 3, 4 e 5).</summary>
public class PluviaisNbr10844Tests
{
    private static RainwaterRegion Posto(string cidade) =>
        RainwaterRegionCatalog.GetRegions().Single(r => r.City == cidade);

    [Fact]
    public void Catalogo_TemAs98LocalidadesDaTabela5_MaisPersonalizado()
    {
        var regioes = RainwaterRegionCatalog.GetRegions();
        Assert.Equal(99, regioes.Count);
        Assert.Single(regioes, r => r.IsCustom);
    }

    [Theory]
    // REGRESSÃO: antes Curitiba 146, BH 162, Teresina 162, Porto Alegre 132, Florianópolis 144 (TR 5 anos)
    [InlineData("Curitiba", 132, 204, 228.0)]
    [InlineData("Belo Horizonte", 132, 227, 230.0)]
    [InlineData("Teresina", 154, 240, 262.0)]
    [InlineData("Porto Alegre", 118, 146, 167.0)]
    [InlineData("Florianópolis", 114, 120, 144.0)]
    [InlineData("Ponta Grossa", 120, 126, 148.0)]
    [InlineData("São Paulo (Mirante Santana)", 122, 172, 191.0)]
    public void Tabela5_TresPeriodosDeRetorno(string cidade, double i1, double i5, double i25)
    {
        var p = Posto(cidade);
        Assert.Equal(i1, p.ObterIntensidade(RainwaterReturnPeriod.OneYear));
        Assert.Equal(i5, p.ObterIntensidade(RainwaterReturnPeriod.FiveYears));
        Assert.Equal(i25, p.ObterIntensidade(RainwaterReturnPeriod.TwentyFiveYears));
    }

    [Fact]
    public void Tabela5_PeriodosObservadosEntreParenteses()
    {
        Assert.Equal(21, Posto("Porto Alegre").PeriodoObservado(RainwaterReturnPeriod.TwentyFiveYears));
        Assert.Equal(25, Posto("Curitiba").PeriodoObservado(RainwaterReturnPeriod.TwentyFiveYears));

        var rioBranco = Posto("Rio Branco"); // 126 139 (2) –
        Assert.Equal(2, rioBranco.PeriodoObservado(RainwaterReturnPeriod.FiveYears));
        Assert.Null(rioBranco.ObterIntensidade(RainwaterReturnPeriod.TwentyFiveYears)); // traço na norma
    }

    [Fact]
    public void ValorPadraoDaEntrada_EhOTr5DePontaGrossa()
    {
        Assert.Equal(126.0, new RainwaterInput().IntensityMmPerHour); // antes 148 (valor de TR 25)
    }

    [Theory]
    // Tabela 3 da NBR 10844: calhas semicirculares, n = 0,011, lâmina = meio diâmetro (L/min)
    [InlineData(100, 0.5, 130)]
    [InlineData(150, 1.0, 541)]
    [InlineData(200, 2.0, 1634)]
    public void CalhaSemicircular_ReproduzTabela3(double diametro, double declividade, double esperado)
    {
        var r = RainwaterCalculator.Calculate(new RainwaterInput
        {
            Shape = GutterShape.Semicircular,
            ManualWidthMm = diametro,
            GutterSlopePercent = declividade,
            IntensityMmPerHour = 150,
            RoofWidthMeters = 1,
            RoofProjectionMeters = 1
        });
        Assert.InRange(r.GutterMaxCapacityLitersPerMinute, esperado * 0.98, esperado * 1.02);
    }

    [Theory]
    // Tabela 4 da NBR 10844: condutores horizontais, lâmina 2/3 D (L/min)
    [InlineData(50, 0.011, 0.5, 32)]
    [InlineData(100, 0.011, 1.0, 287)]
    [InlineData(150, 0.012, 2.0, 1100)]
    [InlineData(200, 0.013, 4.0, 3040)]
    [InlineData(300, 0.011, 4.0, 10800)]
    public void CondutorHorizontal_ReproduzTabela4(double di, double n, double i, double esperado)
    {
        double cap = RainwaterCalculator.CapacidadeCondutorHorizontalLpm(di, n, i);
        Assert.InRange(cap, esperado * 0.97, esperado * 1.03);
    }

    [Fact]
    public void CondutorHorizontal_DeclividadeAbaixoDe05_Rejeitada()
    {
        Assert.Throws<ArgumentException>(() => RainwaterCalculator.DimensionarCondutorHorizontal(100, 0.011, 0.3));
    }

    [Fact]
    public void Tabela1_CurvaACantoRetoAMenosDe2m_Multiplica12()
    {
        var baseInput = new RainwaterInput { IntensityMmPerHour = 204, RoofWidthMeters = 10, RoofProjectionMeters = 6 };
        var sem = RainwaterCalculator.Calculate(baseInput);
        baseInput.OutletBend = GutterOutletBendCondition.CantoRetoAMenosDe2m;
        var com = RainwaterCalculator.Calculate(baseInput);

        Assert.Equal(1.2, com.GutterOutletBendFactor);
        Assert.Equal(sem.DesignFlowLitersPerMinute * 1.2, com.GutterDesignFlowLitersPerMinute, 6);
        Assert.Equal(sem.DesignFlowLitersPerMinute, com.DesignFlowLitersPerMinute, 6); // condutores usam a vazão sem coeficiente
    }
}
