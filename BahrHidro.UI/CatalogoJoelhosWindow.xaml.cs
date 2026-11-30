using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace BahrHidro.UI
{
    public partial class CatalogoJoelhosWindow : Window
    {
        private readonly IRevitBimBridge _bridge;

        private sealed class Linha
        {
            public long Id { get; init; }
            public string Familia { get; init; } = "";
            public string Tipo { get; init; } = "";
            public string AnguloExibicao { get; init; } = "";
            public string UsadoPor { get; init; } = "";
        }

        public CatalogoJoelhosWindow(IRevitBimBridge bridge)
        {
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            InitializeComponent();
            Loaded += async (_, _) => await CarregarAsync();
        }

        private async System.Threading.Tasks.Task CarregarAsync()
        {
            try
            {
                StatusText.Text = "Lendo o projeto do Revit…";
                var opcoes = await _bridge.GetRoutingTemplateOptions();
                TipoTuboCombo.ItemsSource = opcoes.PipeTypes;
                if (TipoTuboCombo.SelectedIndex < 0 && opcoes.PipeTypes.Count > 0) TipoTuboCombo.SelectedIndex = 0;

                var joelhos = await _bridge.ListarJoelhosDoProjeto();
                JoelhosGrid.ItemsSource = joelhos.Select(j => new Linha
                {
                    Id = j.Id, Familia = j.Familia, Tipo = j.Tipo,
                    AnguloExibicao = j.AnguloGraus.HasValue ? j.AnguloGraus.Value.ToString("0.##") + "°" : "—",
                    UsadoPor = j.TiposDeTuboQueUsam.Count == 0 ? "—" : string.Join(", ", j.TiposDeTuboQueUsam)
                }).ToList();
                StatusText.Text = joelhos.Count == 0
                    ? "Nenhum joelho de tubulação carregado no projeto. Carregue as famílias de conexão (Insert > Load Family) e atualize."
                    : $"{joelhos.Count} joelho(s) encontrado(s).";
            }
            catch (Exception ex) { StatusText.Text = "Não foi possível ler o projeto: " + ex.Message; }
        }

        private async void Atualizar_Click(object sender, RoutedEventArgs e) => await CarregarAsync();

        private void Joelhos_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
            => BtnUsar.IsEnabled = JoelhosGrid.SelectedItem is Linha;

        private async void Usar_Click(object sender, RoutedEventArgs e)
        {
            if (JoelhosGrid.SelectedItem is not Linha linha) { StatusText.Text = "Selecione um joelho na lista."; return; }
            if (TipoTuboCombo.SelectedItem is not RevitLookupItem tubo) { StatusText.Text = "Selecione o tipo de tubo."; return; }
            try
            {
                StatusText.Text = await _bridge.CatalogarJoelho(tubo.Id, linha.Id);
                await CarregarAsync();
            }
            catch (Exception ex) { StatusText.Text = "Não foi possível aplicar: " + ex.Message; }
        }

        private void Fechar_Click(object sender, RoutedEventArgs e) => Close();
    }
}
