using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using BahrHidro.Core.Catalog;

namespace BahrHidro.UI
{
    public partial class TubosDoProjetoWindow : Window
    {
        private readonly IRevitBimBridge _bridge;
        private readonly Func<TuboExistenteUi, System.Threading.Tasks.Task> _aoEscolher;
        private IReadOnlyList<TuboExistenteUi> _todos = Array.Empty<TuboExistenteUi>();

        /// <param name="aoEscolher">Chamado com o tipo escolhido: a janela principal seleciona o mesmo tipo no traçado.</param>
        public TubosDoProjetoWindow(IRevitBimBridge bridge, Func<TuboExistenteUi, System.Threading.Tasks.Task> aoEscolher)
        {
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            _aoEscolher = aoEscolher ?? throw new ArgumentNullException(nameof(aoEscolher));
            InitializeComponent();
            Loaded += async (_, _) => await CarregarAsync();
        }

        private async System.Threading.Tasks.Task CarregarAsync()
        {
            try
            {
                StatusText.Text = "Lendo os tipos de tubo do projeto…";
                _todos = await _bridge.ListarTubosDoProjeto();
                Aplicar();
            }
            catch (Exception ex) { StatusText.Text = "Não foi possível ler o projeto: " + ex.Message; }
        }

        private void Aplicar()
        {
            string f = FiltroBox?.Text?.Trim() ?? "";
            bool so = SoProntosCheck?.IsChecked == true;
            var lista = _todos.Where(t => (!so || t.Pronto) &&
                (f.Length == 0 || $"{t.Nome} {t.Fabricante} {t.Material} {t.Sistema}".Contains(f, StringComparison.CurrentCultureIgnoreCase))).ToList();
            TubosGrid.ItemsSource = lista;
            int incompletos = _todos.Count(t => !t.Pronto);
            StatusText.Text = _todos.Count == 0
                ? "Nenhum tipo de tubo encontrado no projeto aberto."
                : $"{lista.Count} de {_todos.Count} tipo(s) exibido(s)." + (incompletos > 0 ? $" {incompletos} sem joelho/tê: use o Catálogo de Joelhos para completá-los." : "");
        }

        private void Filtro_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) Aplicar(); }
        private async void Atualizar_Click(object sender, RoutedEventArgs e) => await CarregarAsync();
        private void Tubos_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => BtnUsar.IsEnabled = TubosGrid.SelectedItem is TuboExistenteUi;
        private async void Tubos_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => await UsarAsync();
        private async void Usar_Click(object sender, RoutedEventArgs e) => await UsarAsync();

        private async System.Threading.Tasks.Task UsarAsync()
        {
            if (TubosGrid.SelectedItem is not TuboExistenteUi t) return;
            try
            {
                await _aoEscolher(t);
                StatusText.Text = $"'{t.Nome}' será usado pelo traçado automático.";
            }
            catch (Exception ex) { StatusText.Text = "Não foi possível selecionar: " + ex.Message; }
        }

        private void Fechar_Click(object sender, RoutedEventArgs e) => Close();
    }
}
