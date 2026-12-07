using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace SmartHidro.Installer
{
    internal class Program
    {
        private const string GitHubRepo = "ChefeIndio/SmartHidro-V2";
        private static readonly string[] SupportedRevitYears = { "2025", "2026" };

        static async Task Main(string[] args)
        {
            Console.Title = "Smart Hidro BIM - Instalador e Atualizador Automático";
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine("============================================================");
            Console.WriteLine("   SMART HIDRO BIM - INSTALADOR & ATUALIZADOR AUTOMÁTICO");
            Console.WriteLine("============================================================");
            Console.ResetColor();
            Console.WriteLine();

            try
            {
                string exeDir = AppContext.BaseDirectory;
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string addinsBaseDir = Path.Combine(appData, "Autodesk", "Revit", "Addins");
                var targetYears = SupportedRevitYears
                    .Where(y => Directory.Exists(Path.Combine(addinsBaseDir, y)) ||
                                Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", $"Revit {y}")))
                    .ToList();
                if (targetYears.Count == 0)
                    targetYears.Add("2026");

                string primaryInstallDir = Path.Combine(addinsBaseDir, targetYears[0], "SmartHidro");
                string localBinDir = Path.Combine(exeDir, "bin");

                // 1. Revit aberto bloqueia as DLLs. NUNCA fechar à força: o usuário pode ter modelo sem salvar.
                //    Esperamos ele salvar e fechar por conta própria (até 5 minutos).
                if (Process.GetProcessesByName("Revit").Length > 0)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine("[!] O Autodesk Revit está aberto e bloqueia os arquivos do plugin.");
                    Console.WriteLine("    SALVE seu trabalho e FECHE o Revit. A instalação continua sozinha quando ele fechar (espera até 5 min).");
                    Console.ResetColor();
                    var limite = DateTime.UtcNow.AddMinutes(5);
                    while (Process.GetProcessesByName("Revit").Length > 0 && DateTime.UtcNow < limite)
                        await Task.Delay(2000);
                    if (Process.GetProcessesByName("Revit").Length > 0)
                    {
                        Console.WriteLine("    O Revit continua aberto. Operação cancelada; nada foi alterado.");
                        PauseAndExit(1);
                        return;
                    }
                    Console.WriteLine("    Revit fechado. Continuando...");
                }

                // 2. Baixar última versão do GitHub Releases ou usar a pasta bin/ do ZIP
                string tempExtractDir = Path.Combine(Path.GetTempPath(), "SmartHidro_Install_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempExtractDir);
                string? sourceDirToCopy = null;

                Console.WriteLine($"[1/4] Verificando última versão no GitHub ({GitHubRepo})...");
                var (downloadedZip, downloadedSha256) = await TryDownloadLatestZipAsync(exeDir, primaryInstallDir);

                if (!string.IsNullOrEmpty(downloadedZip) && File.Exists(downloadedZip))
                {
                    Console.WriteLine("      Extraindo pacote mais recente do GitHub (SHA-256 conferido)...");
                    ZipFile.ExtractToDirectory(downloadedZip, tempExtractDir, true);
                    string nestedBin = Path.Combine(tempExtractDir, "bin");
                    sourceDirToCopy = Directory.Exists(nestedBin) ? nestedBin : tempExtractDir;
                }
                else if (Directory.Exists(localBinDir) && Directory.GetFiles(localBinDir, "BahrHidro.Revit.dll", SearchOption.AllDirectories).Any())
                {
                    Console.WriteLine("      Instalando arquivos empacotados neste ZIP...");
                    sourceDirToCopy = localBinDir;
                }
                else if (Directory.GetFiles(exeDir, "BahrHidro.Revit.dll", SearchOption.TopDirectoryOnly).Any())
                {
                    Console.WriteLine("      Instalando arquivos da pasta atual...");
                    sourceDirToCopy = exeDir;
                }
                else
                {
                    throw new Exception("Nenhuma release encontrada no GitHub e nenhuma DLL encontrada na pasta bin/.");
                }

                // 3. Limpar versões antigas e copiar novos arquivos para cada Revit detectado
                foreach (string revitYear in targetYears)
                {
                    string addinsDir = Path.Combine(addinsBaseDir, revitYear);
                    string installDir = Path.Combine(addinsDir, "SmartHidro");
                    string addinFile = Path.Combine(addinsDir, "SmartHidro.addin");

                    Console.WriteLine($"[2/4] Instalando arquivos para Revit {revitYear} em: {installDir}");
                    Directory.CreateDirectory(addinsDir);

                    foreach (var oldAddin in Directory.GetFiles(addinsDir, "*.addin"))
                    {
                        string name = Path.GetFileName(oldAddin);
                        if (name.Contains("BahrHidro", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("SmartHidro", StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(oldAddin); } catch { }
                        }
                    }

                    string legacyFolder = Path.Combine(addinsDir, "BahrHidro");
                    if (Directory.Exists(legacyFolder))
                    {
                        try { Directory.Delete(legacyFolder, true); } catch { }
                    }

                    bool origemEhDestino = Path.GetFullPath(sourceDirToCopy).TrimEnd('\\')
                        .Equals(Path.GetFullPath(installDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

                    if (origemEhDestino)
                    {
                        Directory.CreateDirectory(installDir);
                        CopyDirectory(sourceDirToCopy, installDir);
                    }
                    else
                    {
                        // Copia para uma pasta nova e só troca depois que TUDO copiou: se algo falhar, a versão antiga continua funcionando.
                        string novoDir = installDir + ".novo";
                        string antigoDir = installDir + ".antigo";
                        TryDeleteDir(novoDir);
                        TryDeleteDir(antigoDir);
                        CopyDirectory(sourceDirToCopy, novoDir);

                        string? currentExe0 = Environment.ProcessPath;
                        if (!string.IsNullOrEmpty(currentExe0) && File.Exists(currentExe0))
                            File.Copy(currentExe0, Path.Combine(novoDir, "AtualizarSmartHidro.exe"), true);

                        if (!Directory.GetFiles(novoDir, "BahrHidro.Revit.dll", SearchOption.AllDirectories).Any())
                        {
                            TryDeleteDir(novoDir);
                            throw new Exception("O pacote copiado não contém 'BahrHidro.Revit.dll'. A versão instalada foi mantida.");
                        }

                        TrocarPasta(installDir, novoDir, antigoDir);
                    }

                    // 4. Gerar manifesto SmartHidro.addin
                    Console.WriteLine($"[3/4] Criando manifesto SmartHidro.addin para Revit {revitYear}...");
                    string? mainDll = Directory.GetFiles(installDir, "BahrHidro.Revit.dll", SearchOption.AllDirectories).FirstOrDefault();
                    if (string.IsNullOrEmpty(mainDll))
                        throw new Exception("DLL principal 'BahrHidro.Revit.dll' não encontrada.");

                    string escapedPath = SecurityElement.Escape(mainDll)!;
                    string addinXml = $@"<?xml version=""1.0"" encoding=""utf-8"" standalone=""no""?>
<RevitAddIns>
  <AddIn Type=""Application"">
    <Name>Smart Hidro</Name>
    <Assembly>{escapedPath}</Assembly>
    <AddInId>8F4A9C21-3B7D-4E8A-9C12-5D6E7F8A9B01</AddInId>
    <FullClassName>BahrHidro.Revit.BahrHidroApp</FullClassName>
    <VendorId>BAHR</VendorId>
    <VendorDescription>Smart Hidro - Engenharia Hidraulica e BIM</VendorDescription>
  </AddIn>
</RevitAddIns>";

                    File.WriteAllText(addinFile, addinXml, new UTF8Encoding(false));
                }

                try { Directory.Delete(tempExtractDir, true); } catch { }
                if (!string.IsNullOrEmpty(downloadedZip)) { try { File.Delete(downloadedZip); } catch { } }
                GravarVersaoInstalada(downloadedSha256);

                Console.WriteLine("[4/4] Concluído!");
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("✅ SMART HIDRO INSTALADO E ATUALIZADO COM SUCESSO!");
                Console.ResetColor();
                foreach (string revitYear in targetYears)
                {
                    Console.WriteLine($"   • Revit {revitYear} : {Path.Combine(addinsBaseDir, revitYear, "SmartHidro")}");
                }
                Console.WriteLine("\nAbra o Revit e clique na aba 'Smart Hidro'.");
                PauseAndExit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"❌ ERRO NA INSTALAÇÃO: {ex.Message}");
                Console.ResetColor();
                PauseAndExit(1);
            }
        }

        /// <summary>
        /// Baixa o .zip da última release e SÓ o aceita se o SHA-256 bater com o arquivo .sha256 publicado junto.
        /// Sem .sha256 ou com hash diferente: não instala o download (cai nos arquivos locais).
        /// </summary>
        private static async Task<(string? Zip, string? Sha256)> TryDownloadLatestZipAsync(string exeDir, string installDir)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
                http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SmartHidroUpdater", "2.0"));

                string? token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
                foreach (var dir in new[] { exeDir, installDir })
                {
                    string tokenFile = Path.Combine(dir, "github_token.txt");
                    if (string.IsNullOrWhiteSpace(token) && File.Exists(tokenFile))
                        token = File.ReadAllText(tokenFile).Trim();
                }
                if (!string.IsNullOrWhiteSpace(token))
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                var resp = await http.GetAsync($"https://api.github.com/repos/{GitHubRepo}/releases/latest");
                if (!resp.IsSuccessStatusCode)
                {
                    Console.WriteLine($"      Aviso: Release online indisponível (HTTP {(int)resp.StatusCode}). Usando arquivos locais.");
                    return (null, null);
                }

                string json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                string tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";

                if (doc.RootElement.TryGetProperty("assets", out var assets))
                {
                    string? zipName = null, zipUrl = null, shaUrl = null;
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.GetProperty("name").GetString() ?? "";
                        string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && zipUrl == null) { zipName = name; zipUrl = url; }
                        else if (name.EndsWith(".zip.sha256", StringComparison.OrdinalIgnoreCase)) shaUrl = url;
                    }

                    if (zipUrl != null && zipName != null)
                    {
                        if (shaUrl == null)
                        {
                            Console.WriteLine("      Aviso: a release não traz o arquivo .sha256; por segurança o download NÃO será instalado. Usando arquivos locais.");
                            return (null, null);
                        }

                        string shaTexto = await http.GetStringAsync(shaUrl);
                        string esperado = shaTexto.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

                        Console.WriteLine($"      Baixando {zipName} ({tag})...");
                        byte[] data = await http.GetByteArrayAsync(zipUrl);
                        string obtido = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
                        if (!string.Equals(esperado, obtido, StringComparison.OrdinalIgnoreCase))
                        {
                            Console.WriteLine("      ERRO: o SHA-256 do download não confere com o publicado. Download descartado; usando arquivos locais.");
                            return (null, null);
                        }

                        string tempZip = Path.Combine(Path.GetTempPath(), $"SmartHidro_{Guid.NewGuid():N}_{zipName}");
                        await File.WriteAllBytesAsync(tempZip, data);
                        return (tempZip, obtido.ToLowerInvariant());
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"      Aviso ao acessar GitHub: {ex.Message}");
            }
            return (null, null);
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        /// <summary>
        /// Troca a pasta instalada pela nova. Se não der para renomear (ex.: este próprio .exe está rodando de dentro dela),
        /// sobrescreve os arquivos por cima. Se a troca falhar no meio, a versão antiga é restaurada.
        /// </summary>
        private static void TrocarPasta(string installDir, string novoDir, string antigoDir)
        {
            if (!Directory.Exists(installDir))
            {
                Directory.Move(novoDir, installDir);
                return;
            }

            bool renomeou = false;
            try { Directory.Move(installDir, antigoDir); renomeou = true; } catch (IOException) { } catch (UnauthorizedAccessException) { }

            if (renomeou)
            {
                try
                {
                    Directory.Move(novoDir, installDir);
                }
                catch
                {
                    TryDeleteDir(installDir);
                    Directory.Move(antigoDir, installDir);   // volta a versão antiga
                    throw;
                }
                TryDeleteDir(antigoDir);
                return;
            }

            // Sem renomear: sobrescreve arquivo a arquivo (o .exe em execução é pulado).
            string? emUso = Environment.ProcessPath;
            foreach (string arquivo in Directory.GetFiles(novoDir, "*", SearchOption.AllDirectories))
            {
                string destino = Path.Combine(installDir, Path.GetRelativePath(novoDir, arquivo));
                if (emUso != null && Path.GetFullPath(destino).Equals(Path.GetFullPath(emUso), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destino)!);
                File.Copy(arquivo, destino, true);
            }
            TryDeleteDir(novoDir);
        }

        /// <summary>Registra qual pacote está instalado; o botão "Verificar atualizações" do plugin compara com o .sha256 da release.</summary>
        private static void GravarVersaoInstalada(string? sha256)
        {
            if (string.IsNullOrEmpty(sha256)) return;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BahrHidro");
                Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(new { InstalledSha256 = sha256, InstalledDate = DateTime.Now.ToString("dd/MM/yyyy HH:mm") });
                File.WriteAllText(Path.Combine(dir, "version_state.json"), json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"      Aviso: não foi possível registrar a versão instalada: {ex.Message}");
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("BahrHidro.UI", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("BahrHidro.UI.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                File.Copy(file, Path.Combine(destDir, fileName), true);
            }
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
            }
        }

        private static void PauseAndExit(int code)
        {
            Console.WriteLine("\nPressione qualquer tecla para fechar...");
            try { Console.ReadKey(true); } catch { }
            Environment.Exit(code);
        }
    }
}
