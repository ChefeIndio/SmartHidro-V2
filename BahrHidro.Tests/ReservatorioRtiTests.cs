using BahrHidro.Core.Hydraulic.Reservoirs;
using Xunit;

namespace BahrHidro.Tests;

public class ReservatorioRtiTests
{
    [Fact]
    public void Rti_Fica_Inteira_No_Reservatorio_Superior()
    {
        // 4 moradores x 150 L = 600 L/dia, 2 dias = 1200 L potáveis; 60% cisterna (720) + 40% superior (480); RTI 5000 L entra só em cima
        var r = ReservoirCalculator.Calculate(BuildingCategory.Residencia, 4, 2, 5000, 0.60);
        Assert.Equal(600, r.TotalDailyConsumptionLiters, 6);
        Assert.Equal(6200, r.TotalRequiredVolumeLiters, 6);
        Assert.Equal(720, r.LowerReservoirVolumeLiters, 6);
        Assert.Equal(5480, r.UpperReservoirVolumeLiters, 6);
        Assert.Equal(r.TotalRequiredVolumeLiters, r.LowerReservoirVolumeLiters + r.UpperReservoirVolumeLiters, 6);
    }

    [Fact]
    public void Sem_Rti_Mantem_A_Divisao_Percentual()
    {
        var r = ReservoirCalculator.Calculate(BuildingCategory.Apartamento, 10, 1, 0, 0.60);
        Assert.Equal(2000, r.TotalRequiredVolumeLiters, 6);
        Assert.Equal(1200, r.LowerReservoirVolumeLiters, 6);
        Assert.Equal(800, r.UpperReservoirVolumeLiters, 6);
    }

    [Fact]
    public void Mesma_Regra_Do_Dimensionamento_De_Bombeamento()
    {
        var antigo = ReservoirCalculator.Calculate(BuildingCategory.Apartamento, 20, 1, 3000, 0.60);
        // ReservoirAndPumpingCalculator: superior = potável x 40% + RTI (mesmo critério)
        double potavel = 20 * 200.0;
        Assert.Equal(potavel * 0.40 + 3000, antigo.UpperReservoirVolumeLiters, 6);
    }

    [Theory]
    [InlineData(BuildingCategory.Hospital)]
    [InlineData(BuildingCategory.Hotel)]
    [InlineData(BuildingCategory.Escola)]
    [InlineData(BuildingCategory.Residencia)]
    [InlineData(BuildingCategory.Apartamento)]
    [InlineData(BuildingCategory.Escritorio)]
    public void Consumo_Per_Capita_Igual_Ao_Dimensionamento_De_Bombeamento(BuildingCategory categoria)
    {
        var tipologia = categoria switch
        {
            BuildingCategory.Residencia => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.ResidencialUnifamiliar,
            BuildingCategory.Apartamento => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.ResidencialMultifamiliar,
            BuildingCategory.Escritorio => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.ComercialEscritorio,
            BuildingCategory.Hotel => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.HotelPousada,
            BuildingCategory.Hospital => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.Hospital,
            _ => BahrHidro.Core.Hydraulic.Pumping.ReservoirBuildingTypology.EscolaExternato
        };
        var r = ReservoirCalculator.Calculate(categoria, 100, 1, 0, 0.60);
        Assert.Equal(100 * BahrHidro.Core.Hydraulic.Pumping.ReservoirAndPumpingCalculator.LitrosPorPessoaDia(tipologia), r.TotalDailyConsumptionLiters, 6);
    }

    [Fact]
    public void Hospital_Usa_250_Litros_Nas_Duas_Telas()
    {
        var r = ReservoirCalculator.Calculate(BuildingCategory.Hospital, 100, 1, 0, 0.60);
        Assert.Equal(25000, r.TotalDailyConsumptionLiters, 6);
    }
}
