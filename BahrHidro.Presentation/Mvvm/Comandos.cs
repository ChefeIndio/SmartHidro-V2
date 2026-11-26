using System.Windows.Input;
using BahrHidro.Presentation.Servicos;

namespace BahrHidro.Presentation.Mvvm
{
    /// <summary>Comando síncrono. Exceções vão para o serviço de diálogo, nunca derrubam o Revit.</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action _executar;
        private readonly Func<bool>? _podeExecutar;
        private readonly IDialogService? _dialogos;
        private readonly string _titulo;

        public RelayCommand(Action executar, Func<bool>? podeExecutar = null, IDialogService? dialogos = null, string titulo = "Smart Hidro")
        {
            _executar = executar ?? throw new ArgumentNullException(nameof(executar));
            _podeExecutar = podeExecutar;
            _dialogos = dialogos;
            _titulo = titulo;
        }

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => _podeExecutar?.Invoke() ?? true;

        public void Execute(object? parameter)
        {
            try { _executar(); }
            catch (Exception ex) when (_dialogos != null)
            {
                _dialogos.MostrarErro(_titulo, ex.Message);
            }
        }

        public void NotificarMudancaDeEstado() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Comando assíncrono — substitui os handlers "async void" do code-behind: impede execução dupla
    /// (o botão fica desabilitado enquanto roda) e centraliza o tratamento de erros.
    /// </summary>
    public sealed class AsyncRelayCommand : ICommand
    {
        private readonly Func<Task> _executar;
        private readonly Func<bool>? _podeExecutar;
        private readonly IDialogService? _dialogos;
        private readonly string _titulo;
        private bool _executando;

        public AsyncRelayCommand(Func<Task> executar, Func<bool>? podeExecutar = null, IDialogService? dialogos = null, string titulo = "Smart Hidro")
        {
            _executar = executar ?? throw new ArgumentNullException(nameof(executar));
            _podeExecutar = podeExecutar;
            _dialogos = dialogos;
            _titulo = titulo;
        }

        public bool Executando => _executando;
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => !_executando && (_podeExecutar?.Invoke() ?? true);

        public async void Execute(object? parameter) => await ExecutarAsync();

        /// <summary>Execução aguardável (usada nos testes e por outros ViewModels).</summary>
        public async Task ExecutarAsync()
        {
            if (!CanExecute(null)) return;
            _executando = true;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await _executar();
            }
            catch (Exception ex) when (_dialogos != null)
            {
                _dialogos.MostrarErro(_titulo, ex.Message);
            }
            finally
            {
                _executando = false;
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
