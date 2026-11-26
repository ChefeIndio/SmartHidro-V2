using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BahrHidro.Presentation.Mvvm
{
    /// <summary>Base dos ViewModels: notificação de alteração de propriedades para o binding do WPF.</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? nome = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nome));

        /// <summary>Atribui o campo e notifica somente se o valor mudou.</summary>
        protected bool SetProperty<T>(ref T campo, T valor, [CallerMemberName] string? nome = null)
        {
            if (EqualityComparer<T>.Default.Equals(campo, valor)) return false;
            campo = valor;
            OnPropertyChanged(nome);
            return true;
        }
    }
}
