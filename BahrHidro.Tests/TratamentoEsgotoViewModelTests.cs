using System.ComponentModel;
using BahrHidro.Core.Hydraulic.SewageTreatment;
using BahrHidro.Presentation.Mvvm;
using BahrHidro.Presentation.Servicos;
using BahrHidro.Presentation.ViewModels;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>MVVM — primeira tela migrada. Os ViewModels são testáveis sem WPF.</summary>
public class TratamentoEsgotoViewModelTests
{
    private sealed class DialogosFalsos : IDialogService
    {
        public List<string> Erros { get; } = new();
        public List<string> Informacoes { get; } = new();
        public string? CaminhoParaSalvar { get; set; } = "memorial.txt";
        public string? NomeSugerido { get; private set; }
        public void MostrarErro(string titulo, string mensagem) => Erros.Add(mensagem);
        public void MostrarInformacao(string titulo, string mensagem) => Informacoes.Add(mensagem);
        public string? EscolherArquivoParaSalvar(string titulo, string filtro, string nomeSugerido) { NomeSugerido = nomeSugerido; return CaminhoParaSalvar; }
    }

    private sealed class ArquivosFalsos : IArquivoService
    {
        public Dictionary<string, string> Gravados { get; } = new();
        public void GravarTexto(string caminho, string conteudo) => Gravados[caminho] = conteudo;
    }

    private static (TratamentoEsgotoViewModel Vm, DialogosFalsos Dialogos, ArquivosFalsos Arquivos) Criar()
    {
        var d = new DialogosFalsos();
        var a = new ArquivosFalsos();
        return (new TratamentoEsgotoViewModel(d, a), d, a);
    }

    [Fact]
    public void ValoresIniciais_PadraoNbr17076_ResidenciaMedia()
    {
        var (vm, _, _) = Criar();
        Assert.Equal(0, vm.NormaIndice);
        Assert.Equal("Residência padrão médio", vm.TipologiaNbr17076?.Tipo);
        Assert.Equal(24, vm.TipologiasNbr17076.Count);
        Assert.Null(vm.UltimoResultado);
    }

    [Fact]
    public void Calcular_PublicaResultadoEMemorialENotifica()
    {
        var (vm, dialogos, _) = Criar();
        var notificadas = new List<string?>();
        vm.PropertyChanged += (_, e) => notificadas.Add(e.PropertyName);
        int eventos = 0;
        vm.ResultadoAtualizado += (_, _) => eventos++;

        vm.CalcularCommand.Execute(null);

        Assert.Empty(dialogos.Erros);
        Assert.NotNull(vm.UltimoResultado);
        Assert.Equal(NormaTratamentoIndividual.Nbr17076de2024, vm.UltimoResultado!.NormaAplicada);
        Assert.Contains("NBR 17076", vm.MemorialTexto);
        Assert.Contains(nameof(vm.MemorialTexto), notificadas);
        Assert.Contains(nameof(vm.UltimoResultado), notificadas);
        Assert.Equal(1, eventos);
    }

    [Fact]
    public void LencolEmBranco_EhErroClaro_SemPadraoSilenciosoDe45m()
    {
        // REGRESSÃO: o code-behind antigo trocava lençol em branco por 4,5 m sem avisar
        var (vm, dialogos, _) = Criar();
        vm.ProfundidadeLencol = "";
        Assert.False(vm.Calcular());
        Assert.Null(vm.UltimoResultado);
        Assert.Single(dialogos.Erros);
        Assert.Contains("lençol freático", dialogos.Erros[0]);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public void OcupantesInvalidos_SaoRecusados(string valor)
    {
        // REGRESSÃO: antes texto inválido virava 10 contribuintes silenciosamente
        var (vm, dialogos, _) = Criar();
        vm.Ocupantes = valor;
        Assert.False(vm.Calcular());
        Assert.Contains("Contribuintes", dialogos.Erros.Single());
    }

    [Theory]
    [InlineData("1,20", 1.20)]
    [InlineData("1.20", 1.20)]
    [InlineData("3", 3.0)]
    public void DecimaisAceitamVirgulaOuPonto(string texto, double esperado)
    {
        var (vm, _, _) = Criar();
        vm.DiametroSumidouro = texto;
        Assert.Equal(esperado, vm.MontarEntrada().PreferredSumidouroDiameterMeters, 6);
    }

    [Fact]
    public void TaxaDePercolacao_PontoComoMilhar()
    {
        var (vm, _, _) = Criar();
        vm.TaxaPercolacao = "1.200";      // mil e duzentos min/m (pt-BR)
        Assert.Equal(1200.0, vm.MontarEntrada().PercolationRateMinPerMeter);
        vm.TaxaPercolacao = "";
        Assert.Null(vm.MontarEntrada().PercolationRateMinPerMeter);
    }

    [Fact]
    public void ModoLegado_NaoEnviaTipologiaNbr17076()
    {
        var (vm, _, _) = Criar();
        vm.NormaIndice = 1;
        var entrada = vm.MontarEntrada();
        Assert.Equal(NormaTratamentoIndividual.Nbr7229e13969Legado, entrada.Norma);
        Assert.Null(entrada.TipologiaNbr17076);
    }

    [Fact]
    public void Exportar_CalculaSeNecessarioEGravaComNomeDaNorma()
    {
        var (vm, dialogos, arquivos) = Criar();
        vm.ExportarMemorialCommand.Execute(null);

        Assert.Equal("Memorial_Tratamento_Esgoto_NBR8160_NBR17076.txt", dialogos.NomeSugerido);
        Assert.Contains("NBR 17076", arquivos.Gravados["memorial.txt"]);
        Assert.Single(dialogos.Informacoes);
    }

    [Fact]
    public void Exportar_Cancelado_NaoGrava()
    {
        var (vm, dialogos, arquivos) = Criar();
        dialogos.CaminhoParaSalvar = null;
        vm.ExportarMemorialCommand.Execute(null);
        Assert.Empty(arquivos.Gravados);
        Assert.Empty(dialogos.Informacoes);
    }

    [Fact]
    public async Task AsyncRelayCommand_ImpedeExecucaoDuplaETrataErro()
    {
        var dialogos = new DialogosFalsos();
        var liberar = new TaskCompletionSource();
        int execucoes = 0;
        var cmd = new AsyncRelayCommand(async () => { execucoes++; await liberar.Task; throw new InvalidOperationException("falhou"); }, dialogos: dialogos);

        var primeira = cmd.ExecutarAsync();
        Assert.False(cmd.CanExecute(null));      // botão desabilitado enquanto roda
        await cmd.ExecutarAsync();               // segundo clique ignorado
        liberar.SetResult();
        await primeira;

        Assert.Equal(1, execucoes);
        Assert.True(cmd.CanExecute(null));
        Assert.Equal("falhou", dialogos.Erros.Single());
    }

    [Fact]
    public void ObservableObject_NaoNotificaQuandoValorNaoMuda()
    {
        var (vm, _, _) = Criar();
        int n = 0;
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, _) => n++;
        vm.Ocupantes = "10"; // mesmo valor inicial
        vm.Ocupantes = "12";
        Assert.Equal(1, n);
    }
}
