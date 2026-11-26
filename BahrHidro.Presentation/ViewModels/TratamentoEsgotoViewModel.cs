using System.Globalization;
using BahrHidro.Core.Hydraulic.SewageTreatment;
using BahrHidro.Presentation.Mvvm;
using BahrHidro.Presentation.Servicos;

namespace BahrHidro.Presentation.ViewModels
{
    /// <summary>
    /// Aba "Tratamento de Esgoto" (caixa de gordura, tanque séptico, filtro anaeróbio e sumidouro).
    ///
    /// Primeira tela migrada do code-behind do MainWindow para MVVM. Mudanças de comportamento:
    ///   • entrada inválida gera mensagem clara em vez de cair num valor padrão escondido;
    ///   • lençol freático em branco é ERRO (antes virava 4,5 m silenciosamente — risco de sumidouro no aquífero);
    ///   • a lógica é testável sem WPF (BahrHidro.Tests).
    /// </summary>
    public sealed class TratamentoEsgotoViewModel : ObservableObject
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
        private const string TituloJanela = "Smart Hidro — Tratamento de Esgoto";
        private const string TextoInicial =
            "Preencha os parâmetros acima e clique em 'Dimensionar Caixa de Gordura, Fossa, Filtro & Sumidouro' " +
            "para calcular volumes, diâmetros e profundidades normativas.";

        private readonly IDialogService _dialogos;
        private readonly IArquivoService _arquivos;

        public TratamentoEsgotoViewModel(IDialogService dialogos, IArquivoService? arquivos = null)
        {
            _dialogos = dialogos ?? throw new ArgumentNullException(nameof(dialogos));
            _arquivos = arquivos ?? new ArquivoServiceSistema();

            TipologiasNbr17076 = Nbr17076Parametros.Tabela1;
            _tipologiaNbr17076 = TipologiasNbr17076.FirstOrDefault(t => t.Tipo == "Residência padrão médio");

            CalcularCommand = new RelayCommand(() => Calcular(), dialogos: _dialogos, titulo: TituloJanela);
            ExportarMemorialCommand = new RelayCommand(ExportarMemorial, dialogos: _dialogos, titulo: TituloJanela);
        }

        // ------------------------------------------------------------------ entradas (binding)
        private int _tipologiaLegadaIndice = 1;
        public int TipologiaLegadaIndice { get => _tipologiaLegadaIndice; set => SetProperty(ref _tipologiaLegadaIndice, value); }

        private string _ocupantes = "10";
        public string Ocupantes { get => _ocupantes; set => SetProperty(ref _ocupantes, value); }

        private string _piasCozinha = "2";
        public string PiasCozinha { get => _piasCozinha; set => SetProperty(ref _piasCozinha, value); }

        private int _faixaTemperaturaIndice = 1;
        public int FaixaTemperaturaIndice { get => _faixaTemperaturaIndice; set => SetProperty(ref _faixaTemperaturaIndice, value); }

        private int _intervaloLimpezaIndice;
        public int IntervaloLimpezaIndice { get => _intervaloLimpezaIndice; set => SetProperty(ref _intervaloLimpezaIndice, value); }

        private int _perfilSoloIndice = 1;
        public int PerfilSoloIndice { get => _perfilSoloIndice; set => SetProperty(ref _perfilSoloIndice, value); }

        private string _profundidadeLencol = "4,5";
        public string ProfundidadeLencol { get => _profundidadeLencol; set => SetProperty(ref _profundidadeLencol, value); }

        private string _diametroSumidouro = "1,50";
        public string DiametroSumidouro { get => _diametroSumidouro; set => SetProperty(ref _diametroSumidouro, value); }

        /// <summary>0 = NBR 17076:2024 (padrão, vigente); 1 = NBR 7229/13969 (legado).</summary>
        private int _normaIndice;
        public int NormaIndice { get => _normaIndice; set => SetProperty(ref _normaIndice, value); }

        public IReadOnlyList<ContribuicaoNbr17076> TipologiasNbr17076 { get; }

        private ContribuicaoNbr17076? _tipologiaNbr17076;
        public ContribuicaoNbr17076? TipologiaNbr17076 { get => _tipologiaNbr17076; set => SetProperty(ref _tipologiaNbr17076, value); }

        private string _temperaturaCelsius = "";
        public string TemperaturaCelsius { get => _temperaturaCelsius; set => SetProperty(ref _temperaturaCelsius, value); }

        private string _taxaPercolacao = "";
        public string TaxaPercolacao { get => _taxaPercolacao; set => SetProperty(ref _taxaPercolacao, value); }

        // ------------------------------------------------------------------ saídas
        private string _memorialTexto = TextoInicial;
        public string MemorialTexto { get => _memorialTexto; private set => SetProperty(ref _memorialTexto, value); }

        private SewageTreatmentResult? _ultimoResultado;
        public SewageTreatmentResult? UltimoResultado
        {
            get => _ultimoResultado;
            private set
            {
                if (SetProperty(ref _ultimoResultado, value))
                    ResultadoAtualizado?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Avisa a tela (ex.: inserção 3D, memorial unificado) que há um novo resultado.</summary>
        public event EventHandler? ResultadoAtualizado;

        public RelayCommand CalcularCommand { get; }
        public RelayCommand ExportarMemorialCommand { get; }

        // ------------------------------------------------------------------ lógica
        /// <summary>Monta a entrada validando os campos. Lança ArgumentException com mensagem para o usuário.</summary>
        public SewageTreatmentInput MontarEntrada()
        {
            int ocupantes = LerInteiro(Ocupantes, "Contribuintes", minimo: 1);
            int pias = LerInteiro(PiasCozinha, "Pias de cozinha", minimo: 0);
            double lencol = LerDecimalObrigatorio(ProfundidadeLencol,
                "Profundidade do lençol freático: informe o nível MÁXIMO, em metros, a partir do terreno (obtido em sondagem).");
            double diametro = LerDecimalObrigatorio(DiametroSumidouro, "Diâmetro preferencial do sumidouro (m).");

            return new SewageTreatmentInput(
                Typology: TipologiaLegadaIndice switch
                {
                    0 => SewageBuildingTypology.ResidenciaPadraoAlto,
                    2 => SewageBuildingTypology.ResidenciaPadraoBaixo,
                    3 => SewageBuildingTypology.HotelPousada,
                    4 => SewageBuildingTypology.ComercialEscritorio,
                    5 => SewageBuildingTypology.EscolaExternato,
                    6 => SewageBuildingTypology.FabricaIndustria,
                    _ => SewageBuildingTypology.ResidenciaPadraoMedio
                },
                OccupantsCount: ocupantes,
                KitchenSinksCount: pias,
                TemperatureBand: FaixaTemperaturaIndice switch
                {
                    0 => ColdMonthTemperatureBand.MenorOuIgual10C,
                    2 => ColdMonthTemperatureBand.MaiorQue20C,
                    _ => ColdMonthTemperatureBand.Entre10e20C
                },
                CleaningIntervalYears: Math.Clamp(IntervaloLimpezaIndice + 1, 1, 5),
                SoilProfile: PerfilSoloIndice switch
                {
                    0 => SoilPercolationProfile.AreiaGrossaPedregulho,
                    2 => SoilPercolationProfile.SilteArgiloso,
                    3 => SoilPercolationProfile.ArgilaArenosa,
                    4 => SoilPercolationProfile.ArgilaCompactaImpermeavel,
                    _ => SoilPercolationProfile.AreiaFinaSilteArenoso
                },
                WaterTableDepthMeters: lencol,
                PreferredSumidouroDiameterMeters: diametro,
                ColdMonthTemperatureC: LerDecimalOpcional(TemperaturaCelsius, "Temperatura do mês mais frio"),
                PercolationRateMinPerMeter: LerDecimalOpcional(TaxaPercolacao, "Taxa de percolação", permitirMilhar: true),
                Norma: NormaIndice == 1 ? NormaTratamentoIndividual.Nbr7229e13969Legado : NormaTratamentoIndividual.Nbr17076de2024,
                TipologiaNbr17076: NormaIndice == 1 ? null : TipologiaNbr17076?.Tipo);
        }

        /// <summary>Calcula e publica o resultado. Retorna false (e mostra o erro) se a entrada for inválida.</summary>
        public bool Calcular()
        {
            try
            {
                var resultado = SewageTreatmentAndGreaseTrapCalculator.Calculate(MontarEntrada());
                UltimoResultado = resultado;
                MemorialTexto = resultado.TechnicalMemorialText;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                _dialogos.MostrarErro(TituloJanela, $"Não foi possível dimensionar:\n{ex.Message}");
                return false;
            }
        }

        private void ExportarMemorial()
        {
            if (UltimoResultado == null && !Calcular()) return;

            string nome = UltimoResultado!.NormaAplicada == NormaTratamentoIndividual.Nbr17076de2024
                ? "Memorial_Tratamento_Esgoto_NBR8160_NBR17076.txt"
                : "Memorial_Tratamento_Esgoto_NBR8160_NBR7229_NBR13969.txt";

            string? caminho = _dialogos.EscolherArquivoParaSalvar(
                "Salvar Memorial de Caixa de Gordura, Fossa, Filtro e Sumidouro", "Arquivo de Texto (*.txt)|*.txt", nome);
            if (string.IsNullOrWhiteSpace(caminho)) return;

            _arquivos.GravarTexto(caminho, UltimoResultado.TechnicalMemorialText);
            _dialogos.MostrarInformacao(TituloJanela, $"Memorial de Tratamento de Esgoto exportado com sucesso!\n\nArquivo: {caminho}");
        }

        // ------------------------------------------------------------------ leitura de números (pt-BR)
        private static bool TentarLer(string? texto, out double valor)
        {
            valor = 0;
            if (string.IsNullOrWhiteSpace(texto)) return false;
            string t = texto.Trim();
            // Aceita vírgula (pt-BR) ou ponto como separador decimal; um único separador.
            if (t.Count(c => c == ',' || c == '.') > 1) return false;
            t = t.Replace('.', ',');
            return double.TryParse(t, NumberStyles.Float, PtBr, out valor) && double.IsFinite(valor);
        }

        private static double LerDecimalObrigatorio(string? texto, string descricao)
        {
            if (!TentarLer(texto, out double v) || v <= 0)
                throw new ArgumentException($"Valor inválido ou ausente — {descricao}");
            return v;
        }

        private static double? LerDecimalOpcional(string? texto, string descricao, bool permitirMilhar = false)
        {
            if (string.IsNullOrWhiteSpace(texto)) return null;
            // Em pt-BR "1.200" é mil e duzentos: em campos de valores grandes (ex.: min/m), ponto seguido de
            // grupos de 3 dígitos é separador de milhar.
            if (permitirMilhar && System.Text.RegularExpressions.Regex.IsMatch(texto.Trim(), @"^\d{1,3}(\.\d{3})+(,\d+)?$"))
                texto = texto.Trim().Replace(".", "");
            if (!TentarLer(texto, out double v))
                throw new ArgumentException($"Valor inválido em \"{descricao}\": \"{texto}\". Deixe em branco se não houver o dado.");
            return v;
        }

        private static int LerInteiro(string? texto, string descricao, int minimo)
        {
            if (string.IsNullOrWhiteSpace(texto) || !int.TryParse(texto.Trim(), NumberStyles.Integer, PtBr, out int v) || v < minimo)
                throw new ArgumentException($"Valor inválido em \"{descricao}\": informe um número inteiro ≥ {minimo}.");
            return v;
        }
    }
}
