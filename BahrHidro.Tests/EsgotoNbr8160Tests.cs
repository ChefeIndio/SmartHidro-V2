using BahrHidro.Core.Hydraulic.Sewer;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>Auditoria C10 — tabelas conferidas com a ABNT NBR 8160:1999.</summary>
public class EsgotoNbr8160Tests
{
    [Theory] // Tabela 5 — ramais de esgoto
    [InlineData(3, 40)]
    [InlineData(4, 50)]
    [InlineData(6, 50)]
    [InlineData(7, 75)]
    [InlineData(20, 75)]
    [InlineData(21, 100)]
    [InlineData(160, 100)]
    public void Tabela5_RamalDeEsgoto(double uhc, int dn) => Assert.Equal(dn, Nbr8160Tabelas.DnRamalDeEsgoto(uhc));

    [Fact]
    public void Tabela5_AcimaDe160_ExigeTabela7() =>
        Assert.Throws<NormativeLimitException>(() => Nbr8160Tabelas.DnRamalDeEsgoto(161));

    [Theory] // Tabela 6 — duas colunas (até 3 pavimentos / mais de 3)
    [InlineData(30, 2, false, 75)]
    [InlineData(31, 2, false, 100)]   // REGRESSÃO: antes 75 até 70 UHC também em prédio baixo
    [InlineData(70, 5, false, 75)]
    [InlineData(240, 3, false, 100)]
    [InlineData(241, 3, false, 150)]
    [InlineData(500, 8, false, 100)]
    [InlineData(4, 1, true, 100)]     // recebe bacia → DN ≥ 100
    public void Tabela6_TuboDeQueda(double uhc, int pav, bool bacia, int dn) =>
        Assert.Equal(dn, Nbr8160Tabelas.DnTuboDeQueda(uhc, pav, bacia));

    [Theory] // Tabela 7 — subcoletores (DN 100 e 150 não admitem 0,5%)
    [InlineData(180, 1.0, 100)]
    [InlineData(181, 1.0, 150)]
    [InlineData(216, 2.0, 100)]
    [InlineData(250, 4.0, 100)]
    [InlineData(700, 1.0, 150)]
    [InlineData(10, 0.5, 200)]        // a 0,5% o menor DN admitido é 200
    [InlineData(1400, 0.5, 200)]
    [InlineData(4600, 1.0, 300)]
    [InlineData(4601, 1.0, 400)]
    public void Tabela7_Subcoletor(double uhc, double i, int dn) => Assert.Equal(dn, Nbr8160Tabelas.DnSubcoletor(uhc, i));

    [Fact]
    public void Tabela7_Excedente_LancaEmVezDeDevolverDnArbitrario()
    {
        Assert.Throws<NormativeLimitException>(() => Nbr8160Tabelas.DnSubcoletor(12001, 4.0));
        Assert.Throws<ArgumentException>(() => Nbr8160Tabelas.DnSubcoletor(100, 6.0)); // declividade máx. 5%
    }

    [Theory] // Tabela 8 — ramais de ventilação
    [InlineData(12, false, 40)]
    [InlineData(13, false, 50)]
    [InlineData(36, false, 75)]
    [InlineData(17, true, 50)]
    [InlineData(18, true, 75)]
    public void Tabela8_RamalDeVentilacao(double uhc, bool bacia, int dn) =>
        Assert.Equal(dn, Nbr8160Tabelas.DnRamalDeVentilacao(uhc, bacia));

    [Theory] // Tabela 2 — colunas de ventilação
    [InlineData(100, 140, 50.0, 75)]   // linha (100, 140): 8 / 61 / 229 m para DN 50 / 75 / 100
    [InlineData(100, 140, 70.0, 100)]
    [InlineData(100, 140, 8.0, 50)]
    [InlineData(75, 21, 30.0, 50)]
    public void Tabela2_ColunaDeVentilacao(int dnTq, double uhc, double comprimento, int dn) =>
        Assert.Equal(dn, Nbr8160Tabelas.DnColunaDeVentilacao(dnTq, uhc, comprimento));

    [Theory] // 5.1.1.2 — caixas sifonadas
    [InlineData(6, 100)]
    [InlineData(7, 125)]
    [InlineData(15, 150)]
    public void CaixaSifonada(double uhc, int dn) => Assert.Equal(dn, Nbr8160Tabelas.DnCaixaSifonada(uhc));

    [Fact]
    public void Tabela3_MictorioComValvula_6Uhc_Dn75()
    {
        var m = Nbr8160Tabelas.ObterAparelho("Mictório com válvula de descarga");
        Assert.Equal(6, m.Uhc);                 // REGRESSÃO: catálogo antigo tinha 3 UHC / DN 50
        Assert.Equal(75, m.DnMinimoRamalDescarga);
    }

    [Theory]
    [InlineData("Bacia Sanitária Caixa Acoplada", "Bacia sanitária")]
    [InlineData("WC Suspenso", "Bacia sanitária")]
    [InlineData("Mictório Individual", "Mictório com válvula de descarga")]
    [InlineData("Bancada com Cuba de Embutir", "Lavatório de residência")]
    [InlineData("Pia de Cozinha Inox", "Pia de cozinha residencial")]
    [InlineData("Chuveiro Coletivo Vestiário", "Chuveiro coletivo")]
    [InlineData("Máquina de Lavar Roupas", "Máquina de lavar roupas")]
    [InlineData("Lava-Louças", "Máquina de lavar louças")]
    public void ClassificarAparelho_PorPalavras(string nome, string esperado) =>
        Assert.Equal(esperado, Nbr8160Tabelas.ClassificarAparelho(nome)?.Nome);

    [Theory]
    [InlineData("Hidrômetro DN 25")]   // REGRESSÃO: "hidro" virava banheira
    [InlineData("Tubo PVC Soldável")]  // REGRESSÃO: "tub" virava banheira
    [InlineData("Ralo Sifonado 100")]  // ralo não é aparelho com UHC própria
    [InlineData("Caixa Sifonada 150x150x50")]
    public void ClassificarAparelho_NaoConfundeComponentes(string nome) =>
        Assert.Null(Nbr8160Tabelas.ClassificarAparelho(nome));

    [Fact]
    public void SewerCalculator_621Uhc_UsaTabela7EmVezDe200Arbitrario()
    {
        var r = SewerCalculator.CalculateBranch(621, 100);
        Assert.Equal(150, r.RequiredDiameterMm);     // antes: DN 200 (limite "620" inexistente na norma)
        Assert.Contains("Tabela 7", r.ComponentType);
    }

    [Fact]
    public void SewerCalculator_UhcFracionaria()
    {
        var r = SewerCalculator.CalculateBranch(2.5, 40); // bebedouro (0,5) + chuveiro (2)
        Assert.Equal(40, r.RequiredDiameterMm);
        Assert.Equal(2.5, r.TotalUhcExact);
        Assert.Equal(3, r.TotalUhc);
    }

    [Fact]
    public void SewerCalculator_AlemDaTabela_Lanca() =>
        Assert.Throws<NormativeLimitException>(() => SewerCalculator.CalculateBranch(9000, 100));
}
