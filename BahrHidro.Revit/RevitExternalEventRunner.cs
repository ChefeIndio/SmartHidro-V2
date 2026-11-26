using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

using System.Runtime.InteropServices;

namespace BahrHidro.Revit
{
    public sealed class RevitExternalEventRunner : IExternalEventHandler
    {
        private readonly ConcurrentQueue<Action<UIApplication>> _queue = new();
        private readonly ExternalEvent _externalEvent;

        public RevitExternalEventRunner()
        {
            _externalEvent = ExternalEvent.Create(this);
        }

        public Task<T> RunAsync<T>(Func<UIApplication, T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            bool cancelado = false;
            _queue.Enqueue(app =>
            {
                if (cancelado) return; // solicitação recusada pelo Revit: não executar depois, às escondidas
                try
                {
                    T result = func(app);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            var pedido = _externalEvent.Raise();
            if (pedido == ExternalEventRequest.Denied || pedido == ExternalEventRequest.TimedOut)
            {
                // O Revit recusou o evento (ex.: modo de edição ativo). Sem isto, a Task nunca concluía.
                cancelado = true;
                tcs.TrySetException(new InvalidOperationException(
                    $"O Revit não aceitou a solicitação ({pedido}). Saia de qualquer comando/edição em andamento no Revit e tente novamente."));
                return tcs.Task;
            }
            try { SetForegroundWindow(System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle); } catch { }
            return tcs.Task;
        }

        public Task RunAsync(Action<UIApplication> action)
        {
            return RunAsync<bool>(app =>
            {
                action(app);
                return true;
            });
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var work))
            {
                // Auditoria C13: cada operação vinda da interface tem seu próprio relatório; ocorrências
                // (falhas capturadas, avisos/erros do Revit) são exibidas ao final com opção de seleção.
                using var relatorio = RelatorioOperacao.Iniciar(GetName());
                work(app);
                relatorio.MostrarSeNecessario(app);
            }
        }

        public string GetName() => "Smart Hidro - Executor Assíncrono BIM";
    
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
}
}
