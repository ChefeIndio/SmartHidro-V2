using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BahrHidro.Core.Hydraulic.Rainwater;

namespace BahrHidro.UI
{
    public partial class RainwaterView : UserControl
    {
        public static RainwaterResult? UltimoResultado { get; private set; }
        public event Action? CalculoAtualizado;

        public RainwaterView()
        {
            InitializeComponent();
            UiNavigationController.Initialize();
            var regioes = RainwaterRegionCatalog.GetRegions();
            CmbRegiao.ItemsSource = regioes;

            var padrao = regioes.FirstOrDefault(r => r.City == "Ponta Grossa") ?? regioes.First();
            CmbRegiao.SelectedItem = padrao;
            AtualizarIntensidadePelaSelecao();
        }

        public void AplicarDadosTelhadoRevit(RevitRoofData roof)
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            TxtLarguraTelhado.Text = roof.WidthMeters.ToString("F2", pt);
            TxtProjecaoTelhado.Text = roof.ProjectionMeters.ToString("F2", pt);
            TxtAlturaTelhado.Text = roof.HeightMeters.ToString("F2", pt);
            ExecutarCalculo();
        }

        private void CmbRegiao_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            AtualizarIntensidadePelaSelecao();
        }

        private void CmbPeriodoRetorno_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            AtualizarIntensidadePelaSelecao();
        }

        private void AtualizarIntensidadePelaSelecao()
        {
            if (CmbRegiao.SelectedItem is not RainwaterRegion regiao) return;

            TxtIntensidade.IsReadOnly = !regiao.IsCustom;
            TxtIntensidade.Background = regiao.IsCustom ? Brushes.White : new SolidColorBrush(Color.FromRgb(241, 245, 249));

            if (!regiao.IsCustom)
            {
                // Auditoria C1: valor direto da coluna da Tabela 5 da NBR 10844 (antes: fator fixo sobre TR 5 anos).
                var periodo = ObterPeriodoRetornoSelecionado();
                double? intensidade = regiao.ObterIntensidade(periodo);
                if (intensidade.HasValue)
                {
                    TxtIntensidade.Text = intensidade.Value.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
                    int observado = regiao.PeriodoObservado(periodo);
                    TxtIntensidade.ToolTip = observado != (int)periodo
                        ? $"NBR 10844, Tabela 5: valor do posto {regiao.City} referente a {observado} anos de observação (nota b)."
                        : $"NBR 10844, Tabela 5: posto {regiao.City}, TR = {(int)periodo} ano(s), duração 5 min.";
                }
                else
                {
                    // A norma não traz esta coluna para o posto: o projetista precisa informar a intensidade local.
                    TxtIntensidade.IsReadOnly = false;
                    TxtIntensidade.Background = Brushes.White;
                    TxtIntensidade.Text = string.Empty;
                    TxtIntensidade.ToolTip = $"A Tabela 5 não fornece TR = {(int)periodo} anos para {regiao.City}. " +
                                             "Informe a intensidade a partir de dados locais (NBR 10844, 5.1.1).";
                }
            }
        }

        private void ChkCalhaManual_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            PainelCalhaManual.Visibility = ChkCalhaManual.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnCalcularPluvial_Click(object sender, RoutedEventArgs e) => ExecutarCalculo();

        public void ExecutarCalculo()
        {
            try
            {
                var regiao = CmbRegiao.SelectedItem as RainwaterRegion;
                string nomeRegiao = regiao != null && !regiao.IsCustom
                    ? $"{regiao.City} - {regiao.State}"
                    : "Região Personalizada";

                var input = new RainwaterInput
                {
                    RegionName = nomeRegiao,
                    IntensityMmPerHour = ParseDouble(TxtIntensidade.Text, "Intensidade pluviométrica"),
                    ReturnPeriod = ObterPeriodoRetornoSelecionado(),
                    RoofWidthMeters = ParseDouble(TxtLarguraTelhado.Text, "Comprimento da calha"),
                    RoofProjectionMeters = ParseDouble(TxtProjecaoTelhado.Text, "Projeção horizontal"),
                    RoofHeightMeters = ParseDouble(TxtAlturaTelhado.Text, "Altura do telhado"),
                    InterceptingWallAreaM2 = ParseDouble(TxtParedeInterceptante.Text, "Parede interceptante"),
                    Shape = (CmbFormatoCalha.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Semicircular"
                        ? GutterShape.Semicircular
                        : GutterShape.Rectangular,
                    Material = Enum.Parse<GutterMaterial>(
                        (CmbMaterialCalha.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "PvcOrMetal"),
                    GutterSlopePercent = ParseDouble(TxtDeclividade.Text, "Declividade da calha"),
                    ManualWidthMm = ChkCalhaManual.IsChecked == true ? ParseDouble(TxtLarguraManual.Text, "Largura/Diâmetro manual") : 0,
                    ManualHeightMm = ChkCalhaManual.IsChecked == true ? ParseDouble(TxtAlturaManual.Text, "Altura manual") : 0,
                    DownspoutCount = (int)Math.Max(1, ParseDouble(TxtQtdCondutores.Text, "Número de descidas")),
                    DownspoutHeightMeters = ParseDouble(TxtAlturaCondutor.Text, "Altura do condutor"),
                    WaterDepthAtExitMm = ParseDouble(TxtLaminaSaida.Text, "Lâmina de saída"),
                    ExitType = (CmbTipoSaida.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Funnel"
                        ? DownspoutExitType.Funnel
                        : DownspoutExitType.SharpEdge
                };

                RainwaterResult res = RainwaterCalculator.Calculate(input);
                UltimoResultado = res;

                var pt = CultureInfo.GetCultureInfo("pt-BR");
                LblResRegiao.Text = $"Região: {res.RegionName} (I = {res.IntensityMmPerHour.ToString("F1", pt)} mm/h)";
                LblResArea.Text = $"Área de Contribuição: {res.ContributionAreaM2.ToString("F2", pt)} m²";
                LblResVazao.Text = $"Vazão Total (Q): {res.DesignFlowLitersPerMinute.ToString("F2", pt)} L/min ({res.DesignFlowLitersPerSecond.ToString("F2", pt)} L/s)";

                LblResCalha.Text = $"Seção Comercial: {res.SelectedGutterDescription}";
                LblResCapacidadeCalha.Text = $"Capacidade Máxima: {res.GutterMaxCapacityLitersPerMinute.ToString("F2", pt)} L/min (n = {res.ManningRoughnessN.ToString("F3", pt)})";
                LblResOcupacaoCalha.Text = $"Ocupação: {res.GutterOccupancyPercentage.ToString("F1", pt)}% | Velocidade: {res.GutterVelocityMetersPerSecond.ToString("F2", pt)} m/s";

                if (res.GutterMeetsRequirement)
                {
                    LblStatusCalha.Text = "Status: ATENDE À VAZÃO DE PROJETO (NBR 10844)";
                    LblStatusCalha.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                }
                else
                {
                    LblStatusCalha.Text = "Status: INSUFICIENTE — Aumente a seção ou declividade";
                    LblStatusCalha.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                }

                LblResCondutor.Text = $"Diâmetro Nominal: {res.DownspoutCount}× Tubo PVC DN {res.RequiredDownspoutDiameterMm} mm";
                LblResVazaoCondutor.Text = $"Vazão por descida: {res.FlowPerDownspoutLitersPerMinute.ToString("F2", pt)} L/min";
                LblResCapCondutor.Text = $"Capacidade por tubo: {res.DownspoutMaxCapacityLitersPerMinute.ToString("F2", pt)} L/min";

                LblSugestaoPluvial.Text =
                    $"• Calha Recomendada: {res.SelectedGutterDescription} em chapa galvanizada nº 24, alumínio ou PVC pluvial (Tigre Aquapluv / Amanco), com suportes a cada 1,0 m.\n" +
                    $"• Condutores Verticais: {res.DownspoutCount}× Tubo PVC Série Reforçada DN {res.RequiredDownspoutDiameterMm} mm com abraçadeiras metálicas.\n" +
                    $"• Peças Obrigatórias (NBR 10844): {res.DownspoutCount}× Ralo hemisférico (abacaxi) nas saídas de calha, {res.DownspoutCount}× Caixa de areia (60×60 cm) no pé das descidas, extravasor de segurança e curvas de 45° (raio longo).";

                CalculoAtualizado?.Invoke();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Verifique os dados informados:\n{ex.Message}", "Smart Hidro - Águas Pluviais", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private RainwaterReturnPeriod ObterPeriodoRetornoSelecionado()
        {
            string tag = (CmbPeriodoRetorno.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "5";
            return tag switch
            {
                "1" => RainwaterReturnPeriod.OneYear,
                "25" => RainwaterReturnPeriod.TwentyFiveYears,
                _ => RainwaterReturnPeriod.FiveYears
            };
        }

        private static double ParseDouble(string text, string fieldName)
        {
            string normalized = (text ?? "").Trim().Replace(",", ".");
            if (!double.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out double value))
                throw new ArgumentException($"Valor inválido no campo '{fieldName}'.");
            return value;
        }
    }
}
