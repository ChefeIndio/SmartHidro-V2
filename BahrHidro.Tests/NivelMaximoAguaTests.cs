using BahrHidro.Core;
using BahrHidro.Core.Hydraulic.Network;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>C2: a pressão estática (limite de 40 mca) usa o nível máximo da água; a dinâmica usa a cota do nó (nível mínimo).</summary>
public class NivelMaximoAguaTests
{
    private static readonly List<PipeDiameterOption> Pvc = new()
    {
        new("DE 25", 21.6), new("DE 32", 27.8), new("DE 40", 35.2), new("DE 50", 44.0)
    };

    private static HydraulicNetwork Rede(double? nivelMaximo)
    {
        var rede = new HydraulicNetwork("T");
        var res = new HydraulicNode { Name = "Reservatório", Type = HydraulicNodeType.Reservoir, ElevationMeters = 10.0, NivelMaximoAguaElevationMeters = nivelMaximo };
        var ch = new HydraulicNode { Name = "Lavatório", Type = HydraulicNodeType.ConsumptionPoint, ElevationMeters = 0.0, RelativeWeight = 0.3 };
        rede.AddNode(res); rede.AddNode(ch);
        rede.AddSegment(new HydraulicPipeSegment { Name = "Tubo 01", StartNodeId = res.Id, EndNodeId = ch.Id, LengthMeters = 2.0, AbsoluteRoughnessMm = 0.0015, TotalLossCoefficientK = 1.0 });
        return rede;
    }

    [Fact]
    public void Estatica_Usa_Nivel_Maximo_Quando_Informado()
    {
        var v = HydraulicNetworkDesigner.Dimensionar(Rede(55.0), Pvc).Verificacoes.Single();
        Assert.Equal(55.0, v.PressaoEstaticaMca, 6);
        Assert.False(v.AtendeEstatica);
    }

    [Fact]
    public void Estatica_Sem_Nivel_Maximo_Usa_Cota_Do_Reservatorio()
    {
        var v = HydraulicNetworkDesigner.Dimensionar(Rede(null), Pvc).Verificacoes.Single();
        Assert.Equal(10.0, v.PressaoEstaticaMca, 6);
        Assert.True(v.AtendeEstatica);
    }
}
