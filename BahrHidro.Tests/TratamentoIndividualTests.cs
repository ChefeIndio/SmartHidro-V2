using BahrHidro.Core.Hydraulic.SewageTreatment;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Auditoria C3 — conferido com NBR 13969:1997 (Tabela 4, Tabela A.1, 4.1.1.1, 5.3.1.5) e NBR 8160 (CGE).</summary>
public class TratamentoIndividualTests
{
    private static SewageTreatmentInput Entrada(int ocupantes = 5, int pias = 1, double? temp = null,
        double? percolacao = null, bool comercial = false, int? pessoasCozinha = null,
        NormaTratamentoIndividual norma = NormaTratamentoIndividual.Nbr7229e13969Legado) => new(
        Typology: SewageBuildingTypology.ResidenciaPadraoMedio,
        OccupantsCount: ocupantes,
        KitchenSinksCount: pias,
        TemperatureBand: ColdMonthTemperatureBand.Entre10e20C,
        CleaningIntervalYears: 1,
        SoilProfile: SoilPercolationProfile.AreiaFinaSilteArenoso,
        WaterTableDepthMeters: 6.0,
        PreferredSumidouroDiameterMeters: 1.50,
        ColdMonthTemperatureC: temp,
        PercolationRateMinPerMeter: percolacao,
        KitchenServedPeople: pessoasCozinha,
        CommercialKitchen: comercial,
        Norma: norma);

    [Theory] // NBR 13969, Tabela 4
    [InlineData(1400, 12.0, 1.17)]
    [InlineData(1400, 20.0, 1.00)]
    [InlineData(1400, 28.0, 0.92)]
    [InlineData(2000, 20.0, 0.92)]
    [InlineData(5000, 14.0, 0.92)]
    [InlineData(8000, 20.0, 0.58)]
    [InlineData(10000, 30.0, 0.50)]
    [InlineData(10000, 10.0, 0.75)]
    public void Tabela4_TempoDeDetencaoDoFiltro(double vazao, double temperatura, double esperado) =>
        Assert.Equal(esperado, SewageTreatmentAndGreaseTrapCalculator.TempoDetencaoFiltroAnaerobio(vazao, temperatura, ColdMonthTemperatureBand.Entre10e20C));

    [Fact]
    public void Filtro_UsaTabela4DaNbr13969_NaoOTdDaNbr7229()
    {
        // 5 pessoas × 130 L = 650 L/d. NBR 7229 Td = 1,00; NBR 13969 a 12 °C: T = 1,17
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(temp: 12.0));
        Assert.Equal(1217.0, r.AnaerobicFilterUsefulVolumeLiters); // 1,6 × 5 × 130 × 1,17 (antes: 1.040)
        Assert.Equal(1.00, r.DetentionTimeDays); // o tanque séptico continua com o Td da NBR 7229
    }

    [Fact]
    public void Filtro_AlturaDoLeitoIncluiFundoFalso()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(temp: 20.0));
        Assert.Equal(1.60, r.AnaerobicFilterTotalHeightMeters, 6); // 1,20 (leito c/ fundo falso) + 0,10 + 0,30
        Assert.Contains("incl. fundo falso", r.TechnicalMemorialText);
    }

    [Theory] // NBR 13969, Tabela A.1 (m³/m².d)
    [InlineData(30, 0.20)]
    [InlineData(40, 0.20)]
    [InlineData(100, 0.13)]
    [InlineData(400, 0.065)]
    [InlineData(2400, 0.024)]
    public void TabelaA1_Percolacao(double taxa, double esperado) =>
        Assert.Equal(esperado, SewageTreatmentAndGreaseTrapCalculator.TaxaAplicacaoPorPercolacao(taxa), 6);

    [Fact]
    public void EnsaioDePercolacao_DefineCi()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(percolacao: 600));
        Assert.Equal(53.0, r.SoilInfiltrationCoeffLpm2Day, 6);
        Assert.DoesNotContain(r.NormativeAlerts, a => a.Contains("ESTIMADO"));
    }

    [Fact]
    public void SemEnsaio_AvisaQueCiEhEstimado()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Contains(r.NormativeAlerts, a => a.Contains("ESTIMADO"));
    }

    [Fact]
    public void CozinhaComercial_ExigeCgeComParametrosDaNorma()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(pias: 1, comercial: true, pessoasCozinha: 100));
        Assert.StartsWith("CGE", r.GreaseTrapModelCode);
        Assert.Equal(220.0, r.GreaseTrapVolumeLiters);        // V = 2 × 100 + 20
        Assert.Contains("400 mm", r.GreaseTrapDescription);    // septo submerso 0,40 m (antes 350 mm)
        Assert.Contains("0,60", r.GreaseTrapDescription.Replace('.', ','));
        Assert.Equal(100, r.GreaseTrapOutletDnMm);
    }

    [Fact]
    public void VariosSumidouros_DistanciaDe150mEntreParedes()
    {
        var entrada = Entrada(ocupantes: 60) with { WaterTableDepthMeters = 3.60 };
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(entrada);
        Assert.True(r.SumidouroUnitsCount > 1);
        Assert.Contains(r.NormativeAlerts, a => a.Contains("1,50 m entre as PAREDES"));
    }

    [Fact]
    public void Memorial_AvisaQueNbr17076SubstituiuAsNormas()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Contains(r.NormativeAlerts, a => a.Contains("NBR 17076:2024"));
    }

}
