using BahrHidro.UI;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// OfficeProfileManager (preferências do traçado) e OfficeProfileService (aba Configurações) gravavam o MESMO arquivo
/// com esquemas diferentes: usar um apagava os dados do outro. Os testes reproduzem o cenário que perdia dados.
/// Compartilham a pasta redirecionada, por isso rodam sem paralelismo.
/// </summary>
[Collection("PerfilEscritorio")]
public sealed class PerfilEscritorioPersistenciaTests : IDisposable
{
    private readonly string _pasta = Path.Combine(Path.GetTempPath(), "smarthidro-perfil-" + Guid.NewGuid().ToString("N"));

    public PerfilEscritorioPersistenciaTests()
    {
        Directory.CreateDirectory(_pasta);
        OfficeProfilePaths.RedirecionarPara(_pasta);
    }

    public void Dispose()
    {
        OfficeProfilePaths.RedirecionarPara(null);
        try { Directory.Delete(_pasta, recursive: true); } catch (IOException) { }
    }

    private static OfficeProfileConfig Config() => new()
    {
        ProfileName = "Escritório do Frederico",
        AlturaChuveiroM = 2.00,
        AlturaLavatorioM = 0.85,
        VelocidadeMaximaMs = 2.5,
        PressaoMinimaDinamicaMca = 2.0
    };

    private static OfficeProfileSettings Preferencias() => new()
    {
        PreferredPipeTypeName = "PVC Soldável",
        DefaultTopOffsetMeters = 2.40,
        InsertValvesAutomatically = false
    };

    [Fact]
    public void GerarTraco_NaoApagaAsConfiguracoes()
    {
        // REGRESSÃO: Gerar Traçado 3D (Manager.Save) zerava a aba Configurações
        OfficeProfileService.SaveCurrent(Config());
        OfficeProfileManager.Save(Preferencias());

        var cfg = OfficeProfileService.LoadCurrent();
        Assert.Equal("Escritório do Frederico", cfg.ProfileName);
        Assert.Equal(2.00, cfg.AlturaChuveiroM);
        Assert.Equal(2.5, cfg.VelocidadeMaximaMs);
        Assert.Equal(2.0, cfg.PressaoMinimaDinamicaMca);
    }

    [Fact]
    public void SalvarConfiguracoes_NaoApagaAsPreferenciasDoTraco()
    {
        // REGRESSÃO: salvar as Configurações (Service.SaveCurrent) apagava o tipo de tubo preferido
        OfficeProfileManager.Save(Preferencias());
        OfficeProfileService.SaveCurrent(Config());
        OfficeProfileService.SaveCurrent(OfficeProfileService.LoadCurrent());

        var prefs = OfficeProfileManager.Load();
        Assert.Equal("PVC Soldável", prefs.PreferredPipeTypeName);
        Assert.Equal(2.40, prefs.DefaultTopOffsetMeters);
        Assert.False(prefs.InsertValvesAutomatically);
    }

    [Fact]
    public void SaoArquivosDiferentes()
    {
        OfficeProfileService.SaveCurrent(Config());
        OfficeProfileManager.Save(Preferencias());

        Assert.NotEqual(OfficeProfileService.DefaultProfilePath, Path.Combine(_pasta, OfficeProfileManager.NomeArquivo));
        Assert.True(File.Exists(OfficeProfileService.DefaultProfilePath));
        Assert.True(File.Exists(Path.Combine(_pasta, OfficeProfileManager.NomeArquivo)));
    }

    [Fact]
    public void ArquivoAntigoComPreferencias_E_MigradoSemPerda()
    {
        // O formato antigo deixou as preferências dentro de office_profile.json
        File.WriteAllText(Path.Combine(_pasta, "office_profile.json"),
            "{ \"PreferredPipeTypeName\": \"PPR\", \"DefaultTopOffsetMeters\": 2.3, \"AvoidSteelFrameClashes\": false }");

        var prefs = OfficeProfileManager.Load();
        Assert.Equal("PPR", prefs.PreferredPipeTypeName);
        Assert.Equal(2.3, prefs.DefaultTopOffsetMeters);
        Assert.False(prefs.AvoidSteelFrameClashes);
        Assert.True(File.Exists(Path.Combine(_pasta, OfficeProfileManager.NomeArquivo)), "a migração deve gravar o arquivo novo");

        // depois da migração, salvar as Configurações não pode mais apagar as preferências
        OfficeProfileService.SaveCurrent(Config());
        Assert.Equal("PPR", OfficeProfileManager.Load().PreferredPipeTypeName);
    }

    [Fact]
    public void ArquivoAntigoSoComConfiguracoes_NaoViraPreferencias()
    {
        OfficeProfileService.SaveCurrent(Config());
        var prefs = OfficeProfileManager.Load();

        Assert.Null(prefs.PreferredPipeTypeName);
        Assert.Equal(2.60, prefs.DefaultTopOffsetMeters);                       // padrão
        Assert.False(File.Exists(Path.Combine(_pasta, OfficeProfileManager.NomeArquivo)));
        Assert.Equal("Escritório do Frederico", OfficeProfileService.LoadCurrent().ProfileName);
    }

    [Fact]
    public void ArquivoNovoTemPrecedenciaSobreOLegado()
    {
        File.WriteAllText(Path.Combine(_pasta, "office_profile.json"), "{ \"PreferredPipeTypeName\": \"antigo\" }");
        OfficeProfileManager.Save(new OfficeProfileSettings { PreferredPipeTypeName = "novo" });

        Assert.Equal("novo", OfficeProfileManager.Load().PreferredPipeTypeName);
    }

    [Theory]
    [InlineData("{ isto nao e json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    public void ArquivosCorrompidos_VoltamAoPadraoSemLancar(string conteudo)
    {
        File.WriteAllText(Path.Combine(_pasta, "office_profile.json"), conteudo);
        File.WriteAllText(Path.Combine(_pasta, OfficeProfileManager.NomeArquivo), conteudo);

        var prefs = OfficeProfileManager.Load();
        var cfg = OfficeProfileService.LoadCurrent();
        Assert.Equal(2.60, prefs.DefaultTopOffsetMeters);
        Assert.Equal(3.0, cfg.VelocidadeMaximaMs);
    }

    [Fact]
    public void Gravacao_NaoDeixaArquivoTemporario()
    {
        OfficeProfileManager.Save(Preferencias());
        OfficeProfileService.SaveCurrent(Config());
        Assert.Empty(Directory.GetFiles(_pasta, "*.tmp"));
    }

    [Fact]
    public void ImportarArquivoInvalido_Lanca()
    {
        string invalido = Path.Combine(_pasta, "nulo.json");
        File.WriteAllText(invalido, "null");
        Assert.Throws<InvalidOperationException>(() => OfficeProfileService.ImportFromFile(invalido));
    }

    [Fact]
    public void ImportarArquivoValido_SalvaComoAtual_E_PreservaPreferencias()
    {
        OfficeProfileManager.Save(Preferencias());
        string exportado = Path.Combine(_pasta, "exportado.json");
        OfficeProfileService.ExportToFile(Config(), exportado);

        var importado = OfficeProfileService.ImportFromFile(exportado);

        Assert.Equal("Escritório do Frederico", importado.ProfileName);
        Assert.Equal("Escritório do Frederico", OfficeProfileService.LoadCurrent().ProfileName);
        Assert.Equal("PVC Soldável", OfficeProfileManager.Load().PreferredPipeTypeName);
    }
}
