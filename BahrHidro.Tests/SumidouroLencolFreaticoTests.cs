using BahrHidro.Core.Hydraulic.SewageTreatment;
using BahrHidro.Core.Sanitary;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Auditoria C2 — o fundo do sumidouro (incluindo a brita) deve ficar no mínimo 1,50 m acima
/// do nível máximo do lençol freático. Antes, Math.Max(2.0, lençol) e Clamp(…, 1.00, …)
/// geravam sumidouros com o fundo dentro do aquífero.
/// </summary>
public class SumidouroLencolFreaticoTests
{
    private static SewageTreatmentInput Entrada(double lencolM, int ocupantes = 5, double diametro = 1.50) => new(
        Typology: SewageBuildingTypology.ResidenciaPadraoMedio,
        OccupantsCount: ocupantes,
        KitchenSinksCount: 1,
        TemperatureBand: ColdMonthTemperatureBand.Entre10e20C,
        CleaningIntervalYears: 1,
        SoilProfile: SoilPercolationProfile.AreiaFinaSilteArenoso,
        WaterTableDepthMeters: lencolM,
        PreferredSumidouroDiameterMeters: diametro);

    [Theory]
    [InlineData(1.20)] // REGRESSÃO: virava 2,00 m e gerava sumidouro com 1,00 m útil
    [InlineData(2.00)] // REGRESSÃO: 2,00 − 1,50 − 0,60 − 0,30 < 0 e mesmo assim gerava sumidouro
    [InlineData(3.30)] // 3,30 − 2,40 = 0,90 m < 1,00 m mínimo
    public void LencolRaso_SumidouroInviavel_SemUnidades(double lencol)
    {
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(lencol));

        Assert.False(r.SumidouroViavel);
        Assert.Equal(0, r.SumidouroUnitsCount);
        Assert.Equal(0.0, r.SumidouroUsefulDepthMeters);
        Assert.Contains(r.NormativeAlerts, a => a.Contains("INVIÁVEL"));
        Assert.Contains("INVIÁVEL", r.TechnicalMemorialText);
    }

    [Theory]
    [InlineData(3.40, 5)]
    [InlineData(3.60, 30)]  // força subdivisão em várias unidades
    [InlineData(4.50, 5)]
    [InlineData(4.50, 60)]
    [InlineData(8.00, 12)]
    public void LencolSuficiente_FundoSempreRespeitaFolgaEAreaAtendida(double lencol, int ocupantes)
    {
        var entrada = Entrada(lencol, ocupantes);
        var r = SewageTreatmentAndGreaseTrapCalculator.Calculate(entrada);

        Assert.True(r.SumidouroViavel);
        Assert.True(r.SumidouroUnitsCount >= 1);

        // Invariante 1: profundidade do fundo (entrada + útil + brita) + folga ≤ lençol
        double fundo = entrada.InletDepthMeters + r.SumidouroUsefulDepthMeters + SewageTreatmentAndGreaseTrapCalculator.CamadaBritaFundoMetros;
        Assert.True(fundo + SewageTreatmentAndGreaseTrapCalculator.FolgaMinimaLencolMetros <= lencol + 1e-9,
            $"Fundo a {fundo:F2} m invade a folga do lençol a {lencol:F2} m");

        // Invariante 2: a área de infiltração total oferecida nunca é menor que a exigida
        double d = r.SumidouroDiameterMeters;
        double areaPorUnidade = Math.PI * d * d / 4.0 + Math.PI * d * r.SumidouroUsefulDepthMeters;
        Assert.True(areaPorUnidade * r.SumidouroUnitsCount >= r.RequiredInfiltrationAreaM2 - 1e-6,
            $"Área oferecida {areaPorUnidade * r.SumidouroUnitsCount:F2} m² < exigida {r.RequiredInfiltrationAreaM2:F2} m²");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void LencolNaoInformado_LancaErroExplicito(double lencol)
    {
        Assert.Throws<ArgumentException>(() => SewageTreatmentAndGreaseTrapCalculator.Calculate(Entrada(lencol)));
    }

    [Fact]
    public void CalculadoraLegada_ComLencolRaso_DeclaraInviavel()
    {
        var r = TratamentoEsgotoCalculator.Calcular(new TratamentoEsgotoInput
        {
            NumeroContribuintes = 5,
            ProfundidadeLencolFreaticoM = 1.80
        });

        Assert.False(r.SumidouroViavel);
        Assert.Equal(0, r.QuantidadeSumidouros);
        Assert.Contains("INVIÁVEL", r.AlertaNormativo);
    }

    [Fact]
    public void CalculadoraLegada_SemLencol_AvisaQueNaoFoiVerificado()
    {
        var r = TratamentoEsgotoCalculator.Calcular(new TratamentoEsgotoInput { NumeroContribuintes = 5, CoeficienteInfiltracaoSolo = 60 });
        Assert.True(r.SumidouroViavel);
        Assert.Contains("NÃO informado", r.AlertaNormativo);
    }

    [Fact]
    public void CalculadoraLegada_LencolLimitante_SubdivideERespeitaFolga()
    {
        var entrada = new TratamentoEsgotoInput
        {
            NumeroContribuintes = 40,
            CoeficienteInfiltracaoSolo = 40,
            DiametroSumidouroM = 1.50,
            ProfundidadeLencolFreaticoM = 3.80 // h útil máx = 3,80 − 1,50 − 0,60 − 0,30 = 1,40 m
        };
        var r = TratamentoEsgotoCalculator.Calcular(entrada);

        Assert.True(r.SumidouroViavel);
        Assert.True(r.QuantidadeSumidouros >= 2);
        Assert.True(r.SumidouroAlturaUtilM <= 1.40 + 1e-9);

        double d = r.SumidouroDiametroAdotadoM;
        double area = (Math.PI * d * d / 4.0 + Math.PI * d * r.SumidouroAlturaUtilM) * r.QuantidadeSumidouros;
        Assert.True(area >= r.AreaInfiltracaoNecessariaM2 - 1e-6);
    }
}
