using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Hydraulic.Pumping;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>M3 (entradas da bomba recusadas, não trocadas em silêncio) e M4 (PumpCalculator só em pontos de consumo).</summary>
public class CoreEntradasEBombaTests
{
    private static ReservoirPumpingInput Bomba(int pessoas = 40, double lenDis = 30, double lenSuc = 3) =>
        new(ReservoirBuildingTypology.ResidencialMultifamiliar, pessoas, 1, 0, 40, 6, 20, 1.5, lenDis, lenSuc, PumpingPipeMaterial.PvcSoldavel, 55, 600, null);

    [Fact]
    public void Ocupantes_Zero_E_Recusado() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(Bomba(pessoas: 0)));

    [Theory]
    [InlineData(0.0, 3.0)]
    [InlineData(30.0, 0.0)]
    [InlineData(-5.0, 3.0)]
    public void Comprimento_Nao_Positivo_E_Recusado(double dis, double suc) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(Bomba(lenDis: dis, lenSuc: suc)));

    [Fact]
    public void Entradas_Fora_Da_Faixa_Sao_Recusadas_Em_Vez_De_Ajustadas_Em_Silencio()
    {
        var ok = Bomba();
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(ok with { AutonomyDays = 8 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(ok with { UpperReservoirSharePercent = 130 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(ok with { PumpOperatingHoursPerDay = 20 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReservoirAndPumpingCalculator.Calculate(ok with { PumpEfficiencyPercent = 20 }));
    }

    [Fact]
    public void Comprimento_Curto_Nao_E_Alterado()
    {
        // Antes: sucção de 0,3 m virava 0,5 m e recalque de 0,6 m virava 1 m.
        var curto = ReservoirAndPumpingCalculator.Calculate(Bomba(lenDis: 0.6, lenSuc: 0.3));
        var antigo = ReservoirAndPumpingCalculator.Calculate(Bomba(lenDis: 1.0, lenSuc: 0.5));
        Assert.True(curto.TotalDynamicHeadAmtMeters <= antigo.TotalDynamicHeadAmtMeters);
    }

    [Fact]
    public void Bomba_Ignora_No_De_Juncao_E_Usa_Minimo_Do_Aparelho()
    {
        var junc = new NodeCalculationResult(Guid.NewGuid(), "Junção", HydraulicNodeType.Junction, 0, 0, 0, 0.2);
        var chuveiro = new NodeCalculationResult(Guid.NewGuid(), "Chuveiro", HydraulicNodeType.ConsumptionPoint, 0, 0.1, 0, 1.5);
        var vd = new NodeCalculationResult(Guid.NewGuid(), "Válvula", HydraulicNodeType.ConsumptionPoint, 0, 1.7, 0, 1.8);
        var res = new NetworkCalculationResult(new[] { junc, chuveiro, vd }, Array.Empty<SegmentCalculationResult>());

        var sem = PumpCalculator.Calculate(res, 1.0);
        Assert.False(sem.RequiresPump);                       // junção (0,2 mca) não conta mais
        Assert.Equal("Chuveiro", sem.CriticalNodeName);

        var min = new Dictionary<Guid, double> { [vd.NodeId] = 1.5 + 0.5 };   // exemplo: mínimo de 2,0 mca no ponto da válvula
        var com = PumpCalculator.Calculate(res, 1.0, 0.6, min);
        Assert.True(com.RequiresPump);
        Assert.Equal("Válvula", com.CriticalNodeName);
        Assert.Equal(0.2, com.RequiredAmtMca, 6);
    }
}
