using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace BahrHidro.UI
{
    /// <summary>Gravado pelo instalador (AtualizarSmartHidro.exe) em %APPDATA%\BahrHidro\version_state.json.</summary>
    public sealed class LocalVersionState
    {
        public string InstalledSha256 { get; set; } = string.Empty;
        public string InstalledDate { get; set; } = string.Empty;
    }

    public sealed record GitHubUpdateCheckResult(
        bool UpdateAvailable,
        string LatestDateFormatted,
        string StatusSummary);

    public static class GitHubUpdateService
    {
        private const string GitHubLatestReleaseApiUrl = "https://api.github.com/repos/ChefeIndio/SmartHidro-V2/releases/latest";

        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BahrHidro-Revit2026");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public static string VersionStatePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "BahrHidro");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "version_state.json");
            }
        }

        public static LocalVersionState LoadLocalState()
        {
            try
            {
                if (File.Exists(VersionStatePath))
                {
                    string json = File.ReadAllText(VersionStatePath);
                    var state = JsonSerializer.Deserialize<LocalVersionState>(json);
                    if (state != null) return state;
                }
            }
            catch (Exception exLog) { BahrHidro.Core.Diagnostics.LogLocal.Registrar(exLog, "GitHubUpdateService.LoadLocalState"); }
            return new LocalVersionState();
        }

        /// <summary>
        /// A tag da release é sempre "latest" (não muda), então a versão é identificada pelo SHA-256 do pacote:
        /// compara o que o instalador gravou com o arquivo .zip.sha256 publicado na última release.
        /// </summary>
        public static async Task<GitHubUpdateCheckResult> CheckForUpdatesAsync()
        {
            var local = LoadLocalState();

            using var response = await Http.GetAsync(GitHubLatestReleaseApiUrl);
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            string dateFormatted = "";
            if (root.TryGetProperty("published_at", out var pub) && DateTimeOffset.TryParse(pub.GetString(), out var dto))
                dateFormatted = dto.ToLocalTime().ToString("dd/MM/yyyy HH:mm");

            string? shaUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.EndsWith(".zip.sha256", StringComparison.OrdinalIgnoreCase) && asset.TryGetProperty("browser_download_url", out var u))
                        shaUrl = u.GetString();
                }
            }

            if (string.IsNullOrEmpty(shaUrl))
                return new GitHubUpdateCheckResult(false, dateFormatted,
                    "A última versão publicada no GitHub não informa o SHA-256 do pacote; não foi possível comparar. Use o AtualizarSmartHidro.exe se quiser reinstalar.");

            string shaTexto = await Http.GetStringAsync(shaUrl);
            string remoto = shaTexto.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

            if (string.IsNullOrWhiteSpace(local.InstalledSha256))
                return new GitHubUpdateCheckResult(true, dateFormatted,
                    $"Última versão no GitHub: {dateFormatted}. A versão instalada neste PC é desconhecida (foi instalada sem o atualizador). Clique em 'Atualizar Plugin no Windows' para sincronizar.");

            bool atualizada = string.Equals(remoto, local.InstalledSha256, StringComparison.OrdinalIgnoreCase);
            return atualizada
                ? new GitHubUpdateCheckResult(false, dateFormatted, $"Plugin atualizado! Você já está na última versão (publicada em {dateFormatted}).")
                : new GitHubUpdateCheckResult(true, dateFormatted, $"Nova atualização encontrada! Instalada em {local.InstalledDate}; última publicada em {dateFormatted}. Clique em 'Atualizar Plugin no Windows'.");
        }
    }
}
