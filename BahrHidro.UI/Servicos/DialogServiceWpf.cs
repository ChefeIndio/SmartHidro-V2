using System.Windows;
using BahrHidro.Presentation.Servicos;

namespace BahrHidro.UI.Servicos
{
    /// <summary>Implementação WPF de <see cref="IDialogService"/> usada pelos ViewModels de BahrHidro.Presentation.</summary>
    public sealed class DialogServiceWpf : IDialogService
    {
        private readonly Window? _dono;

        public DialogServiceWpf(Window? dono = null) => _dono = dono;

        public void MostrarErro(string titulo, string mensagem)
            => Mostrar(titulo, mensagem, MessageBoxImage.Error);

        public void MostrarInformacao(string titulo, string mensagem)
            => Mostrar(titulo, mensagem, MessageBoxImage.Information);

        public string? EscolherArquivoParaSalvar(string titulo, string filtro, string nomeSugerido)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = titulo, Filter = filtro, FileName = nomeSugerido };
            bool? ok = _dono != null ? dlg.ShowDialog(_dono) : dlg.ShowDialog();
            return ok == true ? dlg.FileName : null;
        }

        private void Mostrar(string titulo, string mensagem, MessageBoxImage icone)
        {
            if (_dono != null)
                MessageBox.Show(_dono, mensagem, titulo, MessageBoxButton.OK, icone);
            else
                MessageBox.Show(mensagem, titulo, MessageBoxButton.OK, icone);
        }
    }
}
