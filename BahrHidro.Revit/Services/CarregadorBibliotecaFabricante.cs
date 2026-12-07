using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Routing;

namespace BahrHidro.Revit.Services
{
    /// <summary>Biblioteca de fabricante encontrada em <c>Familias\&lt;Sistema&gt; - &lt;Fabricante&gt;</c>.</summary>
    public sealed record BibliotecaFabricante(string Nome, string Sistema, string Fabricante, string Pasta, string CaminhoRvt);

    /// <summary>Resultado estruturado do carregamento. <c>Status</c>: "JaCarregada", "Carregada" ou "Erro".</summary>
    public sealed record ResultadoCarregamentoBiblioteca(
        bool Sucesso, string Biblioteca, string NomePipeType, string NomeJoelhoLR, string Status, string Mensagem);

    /// <summary>
    /// Carrega, no documento ativo, o PipeType oficial Soldável e o Joelho 90° Soldável com Bucha de Latão (LR) de uma biblioteca de
    /// fabricante (.rvt em <c>Familias\</c>). Nada é criado do zero: os elementos são copiados do .rvt do fabricante.
    /// </summary>
    public static class CarregadorBibliotecaFabricante
    {
        public const string MensagemCarregarBiblioteca =
            "O PipeType oficial Soldável da biblioteca de Água Fria não está neste projeto. " +
            "Na aba Água Fria, escolha a biblioteca (ex.: Agua Fria - Amanco) e clique em \"Carregar Biblioteca\" antes de gerar o traçado.";

        private static readonly string[] FabricantesBase = { "amanco", "tigre" };

        // Elementos que vieram de uma biblioteca carregada nesta sessão: "doc|fabricante" -> nomes (PipeType e "Familia: Tipo" do joelho).
        private static readonly Dictionary<string, HashSet<string>> Carregados = new(StringComparer.OrdinalIgnoreCase);

        // ------------------------------------------------------------------------------------------------ listagem

        public static string PastaFamilias()
        {
            string baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
            string? dir = baseDir;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
            {
                string candidata = Path.Combine(dir, "Familias");
                if (Directory.Exists(candidata)) return candidata;
            }
            return Path.Combine(baseDir, "Familias");
        }

        /// <summary>Subpastas de <c>Familias\</c> que contêm ao menos um .rvt (padrão "&lt;Sistema&gt; - &lt;Fabricante&gt;").</summary>
        public static List<BibliotecaFabricante> Listar()
        {
            var lista = new List<BibliotecaFabricante>();
            string raiz = PastaFamilias();
            if (!Directory.Exists(raiz)) return lista;

            foreach (string pasta in Directory.GetDirectories(raiz).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var rvts = Directory.GetFiles(pasta, "*.rvt", SearchOption.TopDirectoryOnly);
                if (rvts.Length == 0) continue;

                string nome = Path.GetFileName(pasta);
                int sep = nome.IndexOf(" - ", StringComparison.Ordinal);
                string sistema = sep > 0 ? nome[..sep].Trim() : nome;
                string fabricante = sep > 0 ? nome[(sep + 3)..].Trim() : string.Empty;
                string rvt = rvts.OrderBy(f => Norm(Path.GetFileName(f)).Contains("sold") ? 0 : 1)
                                 .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).First();
                lista.Add(new BibliotecaFabricante(nome, sistema, fabricante, pasta, rvt));
            }
            return lista;
        }

        public static List<BibliotecaFabricante> ListarAguaFria() =>
            Listar().Where(b => Norm(b.Sistema).Replace(" ", "") == "aguafria").ToList();

        // ------------------------------------------------------------------------------------------------ carregamento

        public static ResultadoCarregamentoBiblioteca Carregar(Document docAtivo, string nomeBiblioteca)
        {
            var lib = Listar().FirstOrDefault(b => Norm(b.Nome) == Norm(nomeBiblioteca ?? ""));
            if (lib == null)
                return Erro(nomeBiblioteca ?? "", $"Biblioteca '{nomeBiblioteca}' não encontrada em '{PastaFamilias()}'.");
            if (docAtivo == null)
                return Erro(lib.Nome, "Abra um projeto no Revit antes de carregar a biblioteca.");
            if (docAtivo.IsFamilyDocument)
                return Erro(lib.Nome, "O documento ativo é uma família. Abra um projeto do Revit.");

            string fab = Norm(lib.Fabricante);

            // a) já existem no documento ativo?
            var ptExistente = LocalizarPipeTypeOficial(docAtivo, fab);
            var jExistente = LocalizarJoelhoLR(docAtivo, fab);
            if (ptExistente != null && jExistente != null)
            {
                Registrar(docAtivo, fab, ptExistente.Name, NomeSimbolo(jExistente));
                return new ResultadoCarregamentoBiblioteca(true, lib.Nome, ptExistente.Name, NomeSimbolo(jExistente), "JaCarregada",
                    $"Biblioteca '{lib.Nome}' já estava no projeto.");
            }

            // b) abre o .rvt em segundo plano e localiza exclusivamente o PipeType Soldável e o Joelho 90° Soldável LR
            Application app = docAtivo.Application;
            Document? libDoc = null;
            bool abriuAqui = false;
            try
            {
                libDoc = app.Documents.Cast<Document>().FirstOrDefault(d =>
                    !d.IsLinked && string.Equals(d.PathName, lib.CaminhoRvt, StringComparison.OrdinalIgnoreCase));
                if (libDoc == null)
                {
                    libDoc = app.OpenDocumentFile(lib.CaminhoRvt);
                    abriuAqui = true;
                }

                PipeType? ptOrigem = ptExistente == null ? LocalizarPipeTypeOficial(libDoc, fab, aceitarSemFabricante: true) : null;
                FamilySymbol? jOrigem = jExistente == null ? LocalizarJoelhoLR(libDoc, fab, aceitarSemFabricante: true) : null;

                if (ptExistente == null && ptOrigem == null)
                    return Erro(lib.Nome, $"O arquivo '{Path.GetFileName(lib.CaminhoRvt)}' não tem um PipeType Soldável utilizável " +
                                          "(Default, Standard, Roscável e 'ZNãoUsar' são ignorados).");
                if (jExistente == null && jOrigem == null)
                    return Erro(lib.Nome, $"O arquivo '{Path.GetFileName(lib.CaminhoRvt)}' não tem a família Joelho 90° Soldável com Bucha de Latão (LR).");

                string nomePt = ptExistente?.Name ?? ptOrigem!.Name;
                string nomeJoelho = jExistente != null ? NomeSimbolo(jExistente) : NomeSimbolo(jOrigem!);
                string familiaJoelho = jOrigem?.FamilyName ?? jExistente!.FamilyName;
                string tipoJoelho = jOrigem?.Name ?? jExistente!.Name;

                // c) copia para o documento ativo, sem popups de nomes duplicados
                var ids = new List<ElementId>();
                if (ptOrigem != null) ids.Add(ptOrigem.Id);
                if (jOrigem != null) ids.Add(jOrigem.Id);

                using (var tx = SmartHidroTransacoes.Criar(docAtivo, "Smart Hidro - Carregar Biblioteca " + lib.Nome))
                {
                    tx.Start();
                    var opcoes = new CopyPasteOptions();
                    opcoes.SetDuplicateTypeNamesHandler(new UsarTiposDoDestino());
                    ElementTransformUtils.CopyElements(libDoc, ids, docAtivo, Transform.Identity, opcoes);
                    tx.ConfirmarOuFalhar();
                }

                var ptFinal = BuscarPipeTypePorNome(docAtivo, nomePt);
                var jFinal = BuscarSimbolo(docAtivo, familiaJoelho, tipoJoelho);

                if (ptFinal != null || jFinal != null)
                {
                    using var txAtiva = SmartHidroTransacoes.Criar(docAtivo, "Smart Hidro - Ativar peças da biblioteca");
                    txAtiva.Start();
                    if (jFinal != null && !jFinal.IsActive) jFinal.Activate();
                    if (ptFinal != null) AtivarPecasDoTipo(docAtivo, ptFinal);
                    docAtivo.Regenerate();
                    txAtiva.ConfirmarOuFalhar();
                }

                if (ptFinal == null)
                    return Erro(lib.Nome, $"O PipeType '{nomePt}' não apareceu no projeto após a cópia.");
                if (jFinal == null)
                    return Erro(lib.Nome, $"O Joelho LR '{nomeJoelho}' não apareceu no projeto após a cópia.");

                Registrar(docAtivo, fab, ptFinal.Name, NomeSimbolo(jFinal));
                return new ResultadoCarregamentoBiblioteca(true, lib.Nome, ptFinal.Name, NomeSimbolo(jFinal), "Carregada",
                    $"Biblioteca '{lib.Nome}' carregada: tipo de tubo '{ptFinal.Name}' e '{NomeSimbolo(jFinal)}'.");
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "CarregadorBibliotecaFabricante");
                return Erro(lib.Nome, "Falha ao carregar a biblioteca: " + ex.Message);
            }
            finally
            {
                // d) fecha o .rvt da biblioteca sem salvar (somente se foi aberto aqui)
                if (libDoc != null && abriuAqui)
                {
                    try { libDoc.Close(false); }
                    catch (Exception exFecha) { RelatorioOperacao.Registrar(exFecha, "CarregadorBibliotecaFabricante"); }
                }
            }
        }

        // ------------------------------------------------------------------------------------------------ localização

        /// <summary>
        /// PipeType oficial Soldável do fabricante. Ignora Default, Standard, Roscável e qualquer nome com "ZNãoUsar".
        /// <paramref name="fabricanteNorm"/> nulo = qualquer fabricante conhecido (Amanco/Tigre ou carregado nesta sessão).
        /// </summary>
        public static PipeType? LocalizarPipeTypeOficial(Document doc, string? fabricanteNorm, bool aceitarSemFabricante = false)
        {
            var candidatos = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .Where(t => EhNomeSoldavelValido(t.Name))
                .Where(t => PertenceAoFabricante(doc, Norm(t.Name), t.Name, fabricanteNorm, aceitarSemFabricante))
                .ToList();
            if (candidatos.Count == 0) return null;

            return candidatos
                .OrderBy(t => Pronto(t) ? 0 : 1)
                .ThenBy(t => fabricanteNorm != null && Norm(t.Name).Contains(fabricanteNorm) ? 0 : 1)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .First();
        }

        /// <summary>Joelho Soldável com Bucha de Latão (LR), com ou sem "90" no nome, da categoria Conexões de Tubulação.</summary>
        public static FamilySymbol? LocalizarJoelhoLR(Document doc, string? fabricanteNorm, bool aceitarSemFabricante = false)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_PipeFitting)
                .Cast<FamilySymbol>()
                .Where(s => !PlanejadorTipoTubo.Bloqueada(s.FamilyName, s.Name))
                .Where(s => EhJoelhoSoldavelLR(Norm(s.FamilyName + " " + s.Name)))
                .Where(s => PertenceAoFabricante(doc, Norm(s.FamilyName + " " + s.Name), NomeSimbolo(s), fabricanteNorm, aceitarSemFabricante))
                .OrderBy(s => s.IsActive ? 0 : 1)
                .ThenBy(s => s.FamilyName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        /// <summary>Usado pelo modo exclusivo: PipeType oficial da biblioteca carregada, pronto para rotear; ou null + mensagem.</summary>
        public static PipeType? ObterPipeTypeOficialPronto(Document doc, out string? erro)
        {
            erro = null;
            var pt = LocalizarPipeTypeOficial(doc, null);
            if (pt == null) { erro = MensagemCarregarBiblioteca; return null; }
            if (!Pronto(pt))
            {
                erro = $"O tipo de tubo '{pt.Name}' está no projeto, mas sem joelho/tê nas Preferências de Roteamento. " +
                       "Clique em \"Carregar Biblioteca\" novamente para recarregar as peças do fabricante.";
                return null;
            }
            return pt;
        }

        // ------------------------------------------------------------------------------------------------ regras de nome

        private static bool EhNomeSoldavelValido(string? nome)
        {
            string n = Norm(nome ?? "");
            if (!n.Contains("sold")) return false;
            if (PlanejadorTipoTubo.Bloqueada(null, nome)) return false;
            var tokens = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Any(t => t is "default" or "standard" or "padrao")) return false;
            if (n.Contains("roscavel") || n.Contains("roscaveis")) return false;
            if (n.Contains("znaousar")) return false;
            return true;
        }

        /// <summary>
        /// Joelho Soldável com Bucha de Latão (LR), com ou sem "90" no nome. Texto já normalizado (sem acentos, minúsculas).
        /// Ex.: AmancoWavin_ConexõesdeTubos_ÁguaFriaSoldávelJoelhocomBuchadeLatão.
        /// </summary>
        private static bool EhJoelhoSoldavelLR(string n)
        {
            if (n.Contains("roscavel") || n.Contains("roscaveis") || n.Contains("znaousar")) return false;
            bool joelho = n.Contains("joelho") || n.Contains("elbow");
            bool soldavel = n.Contains("sold");
            bool lr = Regex.IsMatch(n, @"(^|\s)lr(\s|$)") || (n.Contains("bucha") && n.Contains("latao"));
            return joelho && soldavel && lr;
        }

        private static IEnumerable<string> FabricantesConhecidos() =>
            FabricantesBase.Concat(Listar().Select(b => Norm(b.Fabricante)).Where(f => f.Length > 0)).Distinct();

        private static bool PertenceAoFabricante(Document doc, string textoNorm, string nomeOriginal, string? fabricanteNorm, bool aceitarSemFabricante)
        {
            var todos = FabricantesConhecidos().ToList();
            if (fabricanteNorm != null)
            {
                if (textoNorm.Contains(fabricanteNorm)) return true;
                if (todos.Any(f => f != fabricanteNorm && textoNorm.Contains(f))) return false;
                return aceitarSemFabricante || FoiCarregado(doc, fabricanteNorm, nomeOriginal);
            }
            return todos.Any(f => textoNorm.Contains(f)) || todos.Any(f => FoiCarregado(doc, f, nomeOriginal));
        }

        private static string NomeSimbolo(FamilySymbol s) => $"{s.FamilyName}: {s.Name}";

        private static bool Pronto(PipeType t)
        {
            try { return PipeRoutingProfileService.PipeTypeEstaPronto(t); } catch { return false; }
        }

        // ------------------------------------------------------------------------------------------------ utilidades

        private static string ChaveDoc(Document doc, string fab) => $"{doc.Title}|{fab}";

        private static void Registrar(Document doc, string fab, string nomePipeType, string nomeJoelho)
        {
            string chave = ChaveDoc(doc, fab);
            if (!Carregados.TryGetValue(chave, out var set)) Carregados[chave] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(nomePipeType);
            set.Add(nomeJoelho);
        }

        private static bool FoiCarregado(Document doc, string fab, string nome) =>
            Carregados.TryGetValue(ChaveDoc(doc, fab), out var set) && set.Contains(nome);

        private static PipeType? BuscarPipeTypePorNome(Document doc, string nome) =>
            new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .FirstOrDefault(t => string.Equals(t.Name, nome, StringComparison.OrdinalIgnoreCase));

        private static FamilySymbol? BuscarSimbolo(Document doc, string familia, string tipo) =>
            new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_PipeFitting)
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => string.Equals(s.FamilyName, familia, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(s.Name, tipo, StringComparison.OrdinalIgnoreCase));

        private static void AtivarPecasDoTipo(Document doc, PipeType pt)
        {
            var rpm = pt.RoutingPreferenceManager;
            if (rpm == null) return;
            foreach (var g in new[] { RoutingPreferenceRuleGroupType.Elbows, RoutingPreferenceRuleGroupType.Junctions,
                                      RoutingPreferenceRuleGroupType.Transitions, RoutingPreferenceRuleGroupType.Unions,
                                      RoutingPreferenceRuleGroupType.Caps })
            {
                int n = rpm.GetNumberOfRules(g);
                for (int i = 0; i < n; i++)
                {
                    var regra = rpm.GetRule(g, i);
                    if (regra?.MEPPartId == null || regra.MEPPartId == ElementId.InvalidElementId) continue;
                    if (doc.GetElement(regra.MEPPartId) is FamilySymbol fs && !fs.IsActive)
                    {
                        try { fs.Activate(); }
                        catch (Exception ex) { RelatorioOperacao.Registrar(ex, "CarregadorBibliotecaFabricante"); }
                    }
                }
            }
        }

        private static ResultadoCarregamentoBiblioteca Erro(string biblioteca, string mensagem) =>
            new(false, biblioteca, string.Empty, string.Empty, "Erro", mensagem);

        /// <summary>Minúsculas, sem acentos, só letras/dígitos separados por espaço simples.</summary>
        private static string Norm(string? texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return string.Empty;
            var sb = new StringBuilder();
            foreach (char c in texto!.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private sealed class UsarTiposDoDestino : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) =>
                DuplicateTypeAction.UseDestinationTypes;
        }
    }
}
