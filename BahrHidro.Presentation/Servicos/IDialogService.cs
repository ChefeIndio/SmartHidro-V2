namespace BahrHidro.Presentation.Servicos
{
    /// <summary>
    /// Interação com o usuário abstraída do ViewModel (MessageBox, SaveFileDialog...). A implementação WPF
    /// fica em BahrHidro.UI; nos testes usa-se um dublê.
    /// </summary>
    public interface IDialogService
    {
        void MostrarErro(string titulo, string mensagem);
        void MostrarInformacao(string titulo, string mensagem);

        /// <summary>Pede o caminho de um arquivo para salvar; null se o usuário cancelar.</summary>
        string? EscolherArquivoParaSalvar(string titulo, string filtro, string nomeSugerido);
    }

    /// <summary>Gravação de arquivos abstraída (testável).</summary>
    public interface IArquivoService
    {
        void GravarTexto(string caminho, string conteudo);
    }

    public sealed class ArquivoServiceSistema : IArquivoService
    {
        public void GravarTexto(string caminho, string conteudo)
        {
            // Grava em arquivo temporário e substitui: não corrompe o destino se a gravação falhar
            string temporario = caminho + ".tmp";
            File.WriteAllText(temporario, conteudo, new System.Text.UTF8Encoding(true));
            File.Move(temporario, caminho, overwrite: true);
        }
    }
}
