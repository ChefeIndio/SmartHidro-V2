using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BahrHidro.UI
{
    /// <summary>Preferências do TRAÇADO (tipo de tubo/sistema preferidos, cotas, margens). Arquivo próprio.</summary>
    public sealed class OfficeProfileSettings
    {
        public string? PreferredPipeTypeName { get; set; }
        public string? PreferredSystemTypeName { get; set; }
        public double DefaultTopOffsetMeters { get; set; } = 2.60;
        public double DefaultBottomOffsetMeters { get; set; } = -0.15;
        public double DefaultWasteMarginPercent { get; set; } = 10.0;
        public bool AvoidSteelFrameClashes { get; set; } = true;
        public bool InsertValvesAutomatically { get; set; } = true;
    }

    /// <summary>Pasta de configuração do Smart Hidro (%APPDATA%\BahrHidro). Pode ser redirecionada nos testes.</summary>
    public static class OfficeProfilePaths
    {
        private static string? _redirecionada;

        public static string Pasta => _redirecionada
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BahrHidro");

        public static string Logs => Path.Combine(Pasta, "Logs");

        /// <summary>Somente testes: redireciona a pasta de configuração. Passe null para restaurar o padrão.</summary>
        public static void RedirecionarPara(string? pasta) => _redirecionada = pasta;

        internal static void RegistrarErro(string contexto, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Logs);
                File.AppendAllText(Path.Combine(Logs, "perfil.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {contexto}: {ex.Message}{Environment.NewLine}");
            }
            catch (IOException) { /* o log não pode derrubar a operação */ }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Grava em arquivo temporário e substitui: uma falha no meio não corrompe o arquivo existente.</summary>
        internal static void GravarAtomico(string caminho, string conteudo)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            string temporario = caminho + ".tmp";
            File.WriteAllText(temporario, conteudo);
            File.Move(temporario, caminho, overwrite: true);
        }
    }

    /// <summary>
    /// Persistência das preferências do traçado.
    ///
    /// CORREÇÃO: esta classe e <see cref="OfficeProfileService"/> gravavam o MESMO arquivo (office_profile.json) com
    /// esquemas diferentes, e cada gravação apagava os dados da outra (Gerar Traçado 3D zerava a aba Configurações;
    /// salvar as Configurações apagava o tipo de tubo preferido). Agora as preferências têm arquivo próprio e os dados
    /// que o formato antigo deixou em office_profile.json são migrados na primeira leitura.
    /// </summary>
    public static class OfficeProfileManager
    {
        public const string NomeArquivo = "tracado_preferencias.json";
        private const string NomeArquivoLegado = "office_profile.json";

        private static readonly string[] CamposDePreferencias =
        {
            nameof(OfficeProfileSettings.PreferredPipeTypeName), nameof(OfficeProfileSettings.PreferredSystemTypeName),
            nameof(OfficeProfileSettings.DefaultTopOffsetMeters), nameof(OfficeProfileSettings.DefaultBottomOffsetMeters),
            nameof(OfficeProfileSettings.DefaultWasteMarginPercent), nameof(OfficeProfileSettings.AvoidSteelFrameClashes),
            nameof(OfficeProfileSettings.InsertValvesAutomatically)
        };

        private static readonly JsonSerializerOptions Opcoes = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

        private static string CaminhoArquivo => Path.Combine(OfficeProfilePaths.Pasta, NomeArquivo);
        private static string CaminhoLegado => Path.Combine(OfficeProfilePaths.Pasta, NomeArquivoLegado);

        public static OfficeProfileSettings Load()
        {
            try
            {
                if (File.Exists(CaminhoArquivo))
                    return JsonSerializer.Deserialize<OfficeProfileSettings>(File.ReadAllText(CaminhoArquivo), Opcoes)
                           ?? new OfficeProfileSettings();

                var migradas = TentarMigrarDoArquivoLegado();
                if (migradas != null) return migradas;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                OfficeProfilePaths.RegistrarErro("Preferências do traçado ilegíveis; usando o padrão", ex);
            }
            return new OfficeProfileSettings();
        }

        public static void Save(OfficeProfileSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            try
            {
                OfficeProfilePaths.GravarAtomico(CaminhoArquivo, JsonSerializer.Serialize(settings, Opcoes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                OfficeProfilePaths.RegistrarErro("Preferências do traçado não gravadas", ex);
            }
        }

        /// <summary>Se office_profile.json ainda tem campos de preferências (formato antigo), aproveita-os.</summary>
        private static OfficeProfileSettings? TentarMigrarDoArquivoLegado()
        {
            if (!File.Exists(CaminhoLegado)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(CaminhoLegado));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            bool temCampos = doc.RootElement.EnumerateObject()
                .Any(p => CamposDePreferencias.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
            if (!temCampos) return null;

            var settings = JsonSerializer.Deserialize<OfficeProfileSettings>(doc.RootElement.GetRawText(), Opcoes);
            if (settings != null) Save(settings);
            return settings;
        }
    }
}
