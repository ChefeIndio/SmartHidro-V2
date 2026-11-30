using System;
using System.IO;
using System.Text;

namespace BahrHidro.Core.Diagnostics
{
    /// <summary>
    /// Log de erros "melhor esforço" para a interface e o Core (que não enxergam o RelatorioOperacao do Revit).
    /// Substitui os <c>catch { }</c> vazios: a operação continua, mas a falha fica em %APPDATA%\BahrHidro\Logs\smarthidro-AAAAMMDD.log.
    /// Gravar o log nunca lança exceção.
    /// </summary>
    public static class LogLocal
    {
        private static readonly object Trava = new();

        public static string Pasta => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BahrHidro", "Logs");

        public static void Registrar(Exception ex, string contexto)
        {
            try
            {
                string linha = $"[{DateTime.Now:HH:mm:ss}] [Ignorado] {contexto}: {ex.GetType().Name}: {ex.Message}";
                lock (Trava)
                {
                    Directory.CreateDirectory(Pasta);
                    File.AppendAllText(Path.Combine(Pasta, $"smarthidro-{DateTime.Now:yyyyMMdd}.log"), linha + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Último recurso: o log não pode derrubar a operação.
            }
        }
    }
}
