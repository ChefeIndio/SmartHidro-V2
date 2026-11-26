using BahrHidro.Core.Hydraulic.SewageTreatment;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// NBR 17076:2024 — parâmetros cadastrados e exemplo resolvido publicado por integrante da comissão
/// de revisão (residência padrão alto, 6 pessoas, 10–20 °C, limpeza anual).
/// </summary>
public class Nbr17076Tests
{
    private static SewageTreatmentInput Entrada(int ocupantes = 6, string tipologia = "Residência padrão alto",
        double temp = 18.0, double? percolacao = 400, double lencol = 6.0, int tanques = 1,
        ConfiguracaoAlternancia alternancia = ConfiguracaoAlternancia.DuasUnidadesDe100Porcento,
        double? consumoMedido = null, double diametroSumidouro = 1.40) => new(
        Typology: SewageBuildingTypology.ResidenciaPadraoAlto,
        OccupantsCount: ocupantes,
        KitchenSinksCount: 1,
        TemperatureBand: ColdMonthTemperatureBand.Entre10e20C,
        CleaningIntervalYears: 1,
        SoilProfile: SoilPercolationProfile.SilteArgiloso,
        WaterTableDepthMeters: lencol,
        PreferredSumidouroDiameterMeters: diametroSumidouro,
        ColdMonthTemperatureC: temp,
        PercolationRateMinPerMeter: percolacao,
        Norma: NormaTratamentoIndividual.Nbr17076de2024,
        TipologiaNbr17076: tipologia,
        ConsumoMedidoLitrosPorUnidadeDia: consumoMedido,
        NumeroTanquesSepticos: tanques,
        Alternancia: alternancia);

    [Fact]
    public void Tabela1_Tem24TipologiasIncluindoAsNovas()
    {
        Assert.Equal(24, Nbr17076Parametros.Tabela1.Count);
        Assert.Equal(360, Nbr17076Parametros.ObterContribuicao("Hotel com cozinha, lavanderia e banheira").QLitrosPorUnidadeDia);
        Assert.Equal(240, Nbr17076Parametros.ObterContribuicao("Presídio").QLitrosPorUnidadeDia);
        Assert.Equal(0.30, Nbr17076Parametros.ObterContribuicao("Escola de período integral").LfLitrosPorUnidadeDia);
        Assert.Equal(4, Nbr17076Parametros.ObterContribuicao("Sanitário público").LfLitrosPorUnidadeDia);
    }

    [Fact]
    public void ExemploResolvido_TanqueDe2350Litros()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Equal(960.0, r.DailySewageFlowLiters);
        Assert.Equal(1.00, r.DetentionTimeDays);
        Assert.Equal(65, r.SludgeAccumulationFactorK);
        Assert.Equal(2350.0, r.SepticTankUsefulVolumeLiters); // 1000 + 6 × (160 × 1 + 65 × 1)
        Assert.Equal(NormaTratamentoIndividual.Nbr17076de2024, r.NormaAplicada);
    }

    [Fact]
    public void ExemploResolvido_FiltroDe1536Litros()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Equal(1536.0, r.AnaerobicFilterUsefulVolumeLiters); // 1,6 × 6 × 160 × 1,00
    }

    [Fact]
    public void DoisTanques_Acrescentam1000LitrosPorTanqueAdicional()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(tanques: 2));
        Assert.Equal(3350.0, r.SepticTankUsefulVolumeLiters); // 2.350 + 1.000 → 2 × 1.675 L
        Assert.Equal(2, r.NumeroTanquesSepticos);
        Assert.Contains(r.NormativeAlerts, a => a.Contains("1.675"));
    }

    [Fact]
    public void ConsumoMedido_Usa80Porcento()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(consumoMedido: 150));
        Assert.Equal(6 * 120.0, r.DailySewageFlowLiters); // q = 0,80 × 150
    }

    [Fact]
    public void VazaoAcimaDe12000_ForaDoEscopo() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(ocupantes: 80))); // 80 × 160 = 12.800 L/d

    [Fact]
    public void Sumidouro_AreaPeloDiametroExterno_AlternanciaDuasDe100()
    {
        // Percolação 400 min/m → 0,065 m³/m².d → A = 960 / 65 = 14,77 m² por conjunto.
        // Ø int 1,40 + paredes 0,05 → Ø ext 1,50. Profundidade útil máx. = 3,50 − 0,60 − 0,30 = 2,60 m.
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Equal(14.77, r.RequiredInfiltrationAreaM2, 2);
        Assert.Equal(4, r.SumidouroUnitsCount);               // 2 conjuntos × 2 sumidouros
        Assert.Equal(1.20, r.SumidouroUsefulDepthMeters, 2);

        double dExt = 1.50;
        double areaUnidade = Math.PI * dExt * dExt / 4 + Math.PI * dExt * r.SumidouroUsefulDepthMeters;
        Assert.True(areaUnidade * 2 >= r.RequiredInfiltrationAreaM2 - 1e-6, "cada conjunto deve ter 100% da área");
        Assert.Contains(r.NormativeAlerts, a => a.Contains("alternância obrigatória"));
    }

    [Fact]
    public void Sumidouro_TresDe50Porcento()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(alternancia: ConfiguracaoAlternancia.TresUnidadesDe50Porcento));
        Assert.Equal(3, r.SumidouroUnitsCount);               // 3 × 7,39 m² cabem em 1 unidade cada
    }

    [Fact]
    public void Sumidouro_ProfundidadeMaxima350m_LimitaMesmoComLencolProfundo()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(lencol: 20.0));
        double fundo = 0.60 + r.SumidouroUsefulDepthMeters + SewageTreatmentAndGreaseTrapCalculator.CamadaBritaFundoMetros;
        Assert.True(fundo <= Nbr17076Parametros.ProfundidadeMaximaSumidouroM + 1e-9);
    }

    [Fact]
    public void Sumidouro_LencolRaso_Inviavel()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(lencol: 3.0)); // 3,0 − 1,5 − 0,6 − 0,3 = 0,6 m
        Assert.False(r.SumidouroViavel);
        Assert.Equal(0, r.SumidouroUnitsCount);
    }

    [Fact]
    public void DiametroInternoMinimoDoSumidouro_1m()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(diametroSumidouro: 0.60));
        Assert.Equal(1.00, r.SumidouroDiameterMeters);
    }

    [Fact]
    public void Memorial_CitaNbr17076()
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada());
        Assert.Contains("NBR 17076:2024 — Anexo A", r.TechnicalMemorialText);
        Assert.Contains("Iv·N·q·T", r.TechnicalMemorialText);
        Assert.DoesNotContain(r.NormativeAlerts, a => a.Contains("substituiu"));
        Assert.Contains(r.NormativeAlerts, a => a.Contains("afastamentos do sumidouro"));
    }
}
