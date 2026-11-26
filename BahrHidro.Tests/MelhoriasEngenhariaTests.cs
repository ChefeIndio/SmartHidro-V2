using BahrHidro.Core.Hydraulic;
using BahrHidro.Core.Hydraulic.HotWater;
using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Hydraulic.Pumping;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Auditoria E1 (água quente / NBR 15569), E2 (reservatórios e bombas) e E4 (catálogo de aparelhos e K).</summary>
public class MelhoriasEngenhariaTests
{
    // ---------------------------- E1 ----------------------------
    [Theory]
    [InlineData(0.83, 7.11, 3.20)]   // exemplo publicado: 4,901 × (0,83 − 0,0249 × 7,11) ≈ 3,2 kWh/m²
    [InlineData(0.71, 5.92, 2.76)]
    public void Pmdee_FormulaDaNbr15569(double frTa, double frUl, double esperado) =>
        Assert.Equal(esperado, SolarNbr15569.Pmdee(frTa, frUl), 2);

    [Fact]
    public void VolumeArmazenamento_Minimo75PorCentoDoConsumo()
    {
        // Exemplo publicado: V = 460 × (40 − 21) / (50 − 21) = 301 L < 0,75 × 460 = 345 L
        var r = SolarNbr15569.Dimensionar(new SolarNbr15569Entrada(460, 40, 50, 21, 4.5, 0.71, 5.92, -23));
        Assert.Equal(345.0, r.VolumeArmazenamentoLitros, 1);
        Assert.Contains(r.Alertas, a => a.Contains("75%"));
    }

    [Fact]
    public void AreaColetora_FormulaCompleta()
    {
        // 200 L a 40 °C, Tamb 20, Tarm 50 → Varmaz = 133 L → mínimo 150 L
        // Eútil = 150 × 4,18 × 30 / 3600 = 5,225 kWh; Eperdas = 0,784; FC = 1 (β ótimo, γ = 0)
        var r = SolarNbr15569.Dimensionar(new SolarNbr15569Entrada(200, 40, 50, 20, 4.5, 0.71, 5.92, -25));
        Assert.Equal(5.225, r.EnergiaUtilKwhDia, 3);
        Assert.Equal(0.784, r.EnergiaPerdasKwhDia, 3);
        Assert.Equal(1.0, r.FatorCorrecaoInstalacao, 6);
        double esperado = (5.225 + 0.78375) * 4.901 / (SolarNbr15569.Pmdee(0.71, 5.92) * 4.5);
        Assert.Equal(esperado, r.AreaColetoraM2, 2);
        Assert.Equal(2, r.NumeroColetores); // coletores de 2 m²
    }

    [Fact]
    public void FatorCorrecao_InclinacaoEOrientacaoForaDoOtimo_AumentaArea()
    {
        double fc = SolarNbr15569.FatorCorrecaoInstalacao(inclinacaoGraus: 15, inclinacaoOtimaGraus: 35, desvioNorteGraus: 30);
        // 1 / (1 − [1,2e-4 × 400 + 3,5e-5 × 900]) = 1 / (1 − 0,0795)
        Assert.Equal(1.0 / (1.0 - 0.0795), fc, 6);
    }

    [Theory]
    [InlineData(20, 1.004e-6)]
    [InlineData(60, 0.474e-6)]
    [InlineData(45, 0.6055e-6)]
    public void Viscosidade_DependeDaTemperatura(double t, double esperado) =>
        Assert.Equal(esperado, PropriedadesAgua.ViscosidadeCinematica(t), 9);

    [Fact]
    public void ConsumoPerCapita_TabelaUnicaParaAsDuasCalculadoras()
    {
        // REGRESSÃO: antes apartamento = 60 L numa calculadora e 50 L na outra; hotel 60 × 80
        var boiler = BoilerCalculator.Calculate(BuildingProfile.Apartamento, 4, 10);
        Assert.Equal(240.0, boiler.DailyConsumptionLiters, 1);

        var termico = HotWaterThermalSizingCalculator.Calculate(new HotWaterThermalInput(
            BuildingHotWaterTypology.ResidencialMultifamiliar, 4, 20, 60, 40, 1, 1, 1, 0,
            BrazilianSolarRegion.Sul, 70, false, 10));
        Assert.Equal(240.0, termico.DailyConsumption60CLiters, 1);
    }

    [Fact]
    public void Memorial_CitaNbr5626_2020_ENaoANbr7198Cancelada()
    {
        var r = HotWaterThermalSizingCalculator.Calculate(new HotWaterThermalInput(
            BuildingHotWaterTypology.ResidencialUnifamiliar, 4, 20, 60, 40, 1, 1, 1, 0,
            BrazilianSolarRegion.Sul, 70, false, 10));
        Assert.Contains("NBR 5626:2020", r.TechnicalMemorialText);
        Assert.DoesNotContain("NBR 7198", r.TechnicalMemorialText);
        Assert.Contains(r.NormativeAlerts, a => a.Contains("etiqueta INMETRO"));
    }

    // ---------------------------- E2 ----------------------------
    private static ReservoirPumpingInput Bomba(ReservoirBuildingTypology t = ReservoirBuildingTypology.ResidencialMultifamiliar,
        int pessoas = 40, double? leqSuc = null) =>
        new(t, pessoas, 1, 0, 40, 6, 20, 1.5, 30, 3, PumpingPipeMaterial.PvcSoldavel, 55, 600, leqSuc);

    [Fact]
    public void Motor_RecebeFolgaPorFaixaDePotencia()
    {
        var r = ReservoirAndPumpingCalculator.Calculate(Bomba());
        Assert.True(r.CalculatedShaftPowerCv <= 2.0);
        Assert.True(r.SelectedMotorPowerCv >= r.CalculatedShaftPowerCv * 1.5 - 1e-9, "até 2 CV: folga de 50%");
        Assert.Contains(r.NormativeAlerts, a => a.Contains("folga de 50%"));
    }

    [Fact]
    public void SemComprimentoEquivalente_AlertaSobreSuccao()
    {
        Assert.Contains(ReservoirAndPumpingCalculator.Calculate(Bomba()).NormativeAlerts, a => a.Contains("válvula de pé"));
        Assert.DoesNotContain(ReservoirAndPumpingCalculator.Calculate(Bomba(leqSuc: 18)).NormativeAlerts, a => a.Contains("válvula de pé"));
    }

    [Fact]
    public void EscolaEHospital_SeparadosDosAntigos120Litros()
    {
        Assert.Equal(40 * 50.0, ReservoirAndPumpingCalculator.Calculate(Bomba(ReservoirBuildingTypology.EscolaExternato)).DailyConsumptionLiters, 1);
        Assert.Equal(40 * 250.0, ReservoirAndPumpingCalculator.Calculate(Bomba(ReservoirBuildingTypology.Hospital)).DailyConsumptionLiters, 1);
    }

    // ---------------------------- E4 ----------------------------
    [Theory]
    [InlineData("Bacia c/ Válvula", "Bacia c/ Válvula", 32.0, 1.10)]  // REGRESSÃO: altura 0,20 m no planejador
    [InlineData("Vaso Sanitário Caixa Acoplada", "Vaso Sanitário", 0.3, 0.20)]
    [InlineData("Chuveiro Elétrico 220V", "Chuveiro", 0.1, 2.10)]
    [InlineData("Ducha Higiênica Parede", "Chuveiro", 0.4, 2.10)]
    [InlineData("Máquina de Lavar", "Máquina de Lavar", 1.0, 0.90)]
    [InlineData("Pia de Cozinha Inox", "Pia de Cozinha", 0.7, 0.60)]
    [InlineData("Bancada Banheiro Suíte", "Lavatório", 0.3, 0.60)]   // REGRESSÃO: "bancada" virava pia de cozinha (0,7)
    [InlineData("Mictório Cerâmico Sifão Integrado Válvula", "Mictório", 2.8, 1.10)]
    [InlineData("Torneira de Jardim", "Torneira Externa", 0.4, 0.60)]
    public void CatalogoAguaFria_PesosNbr5626EAlturas(string nome, string categoria, double peso, double altura)
    {
        var a = CatalogoAparelhosAguaFria.Classificar(nome);
        Assert.NotNull(a);
        Assert.Equal(categoria, a!.Categoria);
        Assert.Equal(peso, a.PesoRelativo);
        Assert.Equal(altura, a.AlturaPontoM);
    }

    [Theory]
    [InlineData("Hidrômetro DN 25")]       // REGRESSÃO: "hidro" virava banheira
    [InlineData("Tubo PVC Soldável 25")]   // REGRESSÃO: "tub" virava banheira
    [InlineData("Bancada")]                // ambíguo: não inventa
    [InlineData("Registro de Pressão")]
    public void CatalogoAguaFria_NaoConfundeComponentes(string nome) => Assert.Null(CatalogoAparelhosAguaFria.Classificar(nome));

    [Theory]
    [InlineData("Vaso Sanitário")]
    [InlineData("Bacia c/ Válvula")]
    [InlineData("Chuveiro")]
    [InlineData("Pia de Cozinha")]
    [InlineData("Tanque")]
    [InlineData("Lavatório")]
    [InlineData("Banheira")]
    [InlineData("Mictório")]
    [InlineData("Bidê")]
    [InlineData("Torneira Externa")]
    public void CategoriasDoTracado_SaoReconhecidasPeloCatalogo(string categoria) =>
        Assert.Equal(categoria, CatalogoAparelhosAguaFria.Classificar(categoria)?.Categoria);

    [Theory]
    [InlineData("Válvula de Retenção", 2.5)]   // REGRESSÃO: recebia 0,9 por casar "te" antes de "retencao"
    [InlineData("Joelho 90°", 1.2)]            // REGRESSÃO: 0,9 na extração × 1,2 no catálogo
    [InlineData("Registro de Gaveta", 0.2)]
    [InlineData("Tê (Saída Lateral)", 1.3)]
    public void FittingCatalog_ObterK(string nome, double k) => Assert.Equal(k, FittingCatalog.ObterK(nome, -1));
}
