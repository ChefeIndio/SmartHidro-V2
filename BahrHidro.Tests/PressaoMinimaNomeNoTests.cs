using BahrHidro.Core.Hydraulic.Network;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Regressão C1: o extrator do Revit nomeia o nó "&lt;família&gt; PC-&lt;id&gt;". A pressão mínima por aparelho
/// precisa reconhecer o aparelho nesse formato (antes o nome era só "PC-&lt;id&gt;" e caía sempre em 1,0 mca).
/// </summary>
public class PressaoMinimaNomeNoTests
{
    [Theory]
    [InlineData("Bacia Sanitária com Válvula de Descarga PC-123456", 1.5)]
    [InlineData("Chuveiro Elétrico PC-98", 2.0)]
    [InlineData("Lavatório PC-77", 1.0)]
    [InlineData("PC-1234", 1.0)]
    public void Mca_reconhece_aparelho_no_nome_do_no_extraido(string nome, double esperadoMca)
        => Assert.Equal(esperadoMca, PressaoMinimaAparelho.Mca(nome), 6);

    [Fact]
    public void PorNos_inclui_so_pontos_com_minimo_acima_do_geral()
    {
        var descarga = new HydraulicNode { Name = "Bacia com Válvula PC-1", Type = HydraulicNodeType.ConsumptionPoint };
        var lavatorio = new HydraulicNode { Name = "Lavatório PC-2", Type = HydraulicNodeType.ConsumptionPoint };

        var minimos = PressaoMinimaAparelho.PorNos(new[] { descarga, lavatorio });

        Assert.Equal(1.5, minimos[descarga.Id], 6);
        Assert.DoesNotContain(lavatorio.Id, minimos.Keys);
    }
}
