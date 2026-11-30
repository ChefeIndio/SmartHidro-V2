#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit
{
    public class PipeProfile
    {
        public string Sistema { get; set; } = string.Empty;
        public string PipeTypeName { get; set; } = string.Empty;
        public string LibraryRvtPath { get; set; } = string.Empty;
    }

    public static class PipeRoutingProfileService
    {
        private static readonly string PastaConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BahrHidro");

        private static readonly string PastaBibliotecas = Path.Combine(PastaConfig, "Bibliotecas");
        private static readonly string CaminhoJson = Path.Combine(PastaConfig, "perfis_tubulacao.json");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        private static readonly HashSet<string> BibliotecasJaTentadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static List<PipeProfile> CarregarPerfis()
        {
            if (!File.Exists(CaminhoJson))
                return new List<PipeProfile>();

            try
            {
                string json = File.ReadAllText(CaminhoJson);
                return JsonSerializer.Deserialize<List<PipeProfile>>(json) ?? new List<PipeProfile>();
            }
            catch (Exception exPerfis)
            {
                RelatorioOperacao.Registrar(exPerfis, "perfis_tubulacao.json ilegível: usando lista vazia");
                return new List<PipeProfile>();
            }
        }

        public static void SalvarPerfil(string sistema, string pipeTypeName, string libraryRvtPath = "")
        {
            try
            {
                Directory.CreateDirectory(PastaConfig);
                var perfis = CarregarPerfis();

                var existente = perfis.FirstOrDefault(p =>
                    p.Sistema.Equals(sistema, StringComparison.OrdinalIgnoreCase));

                if (existente != null)
                {
                    existente.PipeTypeName = pipeTypeName;
                    if (!string.IsNullOrWhiteSpace(libraryRvtPath))
                        existente.LibraryRvtPath = libraryRvtPath;
                }
                else
                {
                    perfis.Add(new PipeProfile
                    {
                        Sistema = sistema,
                        PipeTypeName = pipeTypeName,
                        LibraryRvtPath = libraryRvtPath
                    });
                }

                File.WriteAllText(CaminhoJson, JsonSerializer.Serialize(perfis, JsonOptions));
            }
            catch (Exception exSvc1) { RelatorioOperacao.Registrar(exSvc1, "PipeRoutingProfileService"); }
        }

        public static bool PipeTypeEstaPronto(PipeType pipeType)
        {
            if (pipeType == null || !pipeType.IsValidObject) return false;
            var doc = pipeType.Document;
            var rpm = pipeType.RoutingPreferenceManager;
            if (doc == null || rpm == null) return false;

            return TemRegraValida(doc, rpm, RoutingPreferenceRuleGroupType.Elbows)
                && TemRegraValida(doc, rpm, RoutingPreferenceRuleGroupType.Junctions);
        }

        private static bool TemRegraValida(Document doc, RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType groupType)
        {
            int count = rpm.GetNumberOfRules(groupType);
            for (int i = 0; i < count; i++)
            {
                var rule = rpm.GetRule(groupType, i);
                if (rule != null && rule.MEPPartId != null && rule.MEPPartId != ElementId.InvalidElementId)
                {
                    if (doc.GetElement(rule.MEPPartId) is FamilySymbol)
                        return true;
                }
            }
            return false;
        }

        public static List<PipeType> ListarPipeTypesProntos(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(PipeType))
                .Cast<PipeType>()
                .Where(PipeTypeEstaPronto)
                .OrderBy(pt => pt.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(pt => pt.Name)
                .ToList();
        }

        public static PipeType ObterOuPrepararPipeType(Document doc, string sistema = "AguaFria")
        {
            var perfis = CarregarPerfis();
            var perfil = perfis.FirstOrDefault(p => p.Sistema.Equals(sistema, StringComparison.OrdinalIgnoreCase));
            if (perfil != null && !string.IsNullOrWhiteSpace(perfil.PipeTypeName))
            {
                var salvo = BuscarPipeTypePorNome(doc, perfil.PipeTypeName);
                if (salvo != null && PipeTypeEstaPronto(salvo)) return salvo;
            }
            string caminhoRvt = ResolverCaminhoBiblioteca(perfil, sistema);
            // Abrir o .rvt da biblioteca é caro: no máximo UMA tentativa por documento e biblioteca nesta sessão.
            // Antes, se a importação não gerasse um tipo pronto, o arquivo era reaberto a cada chamada.
            if (!string.IsNullOrWhiteSpace(caminhoRvt) && File.Exists(caminhoRvt) && !doc.IsModifiable
                && BibliotecasJaTentadas.Add($"{doc.Title}|{caminhoRvt}"))
            {
                var imp = ImportarPipeTypeDeBiblioteca(doc, caminhoRvt, perfil?.PipeTypeName ?? "");
                if (imp != null && PipeTypeEstaPronto(imp)) { SalvarPerfil(sistema, imp.Name, caminhoRvt); return imp; }
                RelatorioOperacao.RegistrarAviso($"A biblioteca '{Path.GetFileName(caminhoRvt)}' não forneceu um tipo de tubo com joelho/tê prontos; seguindo com os tipos do projeto.");
            }
            var prontos = ListarPipeTypesProntos(doc).Where(pt => !pt.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)).ToList();
            if (prontos.Count > 0) return EscolherMelhorParaSistema(prontos, sistema) ?? prontos.First();
            var fb = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .OrderBy(pt => pt.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 1 : 0).FirstOrDefault();
            if (fb != null) { ConfigurarPreferenciasComSeguranca(doc, fb); return fb; }
            return null;
        }
        public static int PrioridadeExibicao(PipeType pt) => PrioridadeExibicao(pt, CarregarPerfis());

        /// <summary>
        /// Versão para listas: recebe os perfis já carregados. Antes, o JSON era relido do disco para CADA tipo de tubo
        /// ao montar a lista de opções.
        /// </summary>
        public static int PrioridadeExibicao(PipeType pt, IReadOnlyList<PipeProfile> perfis)
        {
            if (pt == null) return 9;
            string n = RemoverAcentos(pt.Name).ToLowerInvariant();
            if (perfis.Any(p => !string.IsNullOrWhiteSpace(p.PipeTypeName) && n.Contains(RemoverAcentos(p.PipeTypeName).ToLowerInvariant()))) return 0;
            if (n.Contains("amanco") || n.Contains("soldavel") || n.Contains("tigre")) return 1;
            if (PipeTypeEstaPronto(pt) && !n.Equals("default")) return 2;
            return 3;
        }

        private static PipeType EscolherMelhorParaSistema(List<PipeType> prontos, string sistema)
        {
            string s = (sistema ?? "").ToLowerInvariant();
            if (s.Contains("esgoto") || s.Contains("sanit"))
                return prontos.FirstOrDefault(p => ContemAlgum(p.Name, "esgoto", "sanit", "serie", "sn", "sr"));
            if (s.Contains("quente"))
                return prontos.FirstOrDefault(p => ContemAlgum(p.Name, "quente", "cpvc", "ppr", "aquatherm"));

            return prontos.FirstOrDefault(p => ContemAlgum(p.Name, "sold", "agua", "fria", "pvc", "amanco", "tigre"));
        }

        private static bool ContemAlgum(string texto, params string[] termos)
        {
            string n = RemoverAcentos(texto ?? "").ToLowerInvariant();
            return termos.Any(t => n.Contains(t));
        }

        private static string RemoverAcentos(string texto)
        {
            var normalized = texto.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder();
            foreach (char c in normalized)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ResolverCaminhoBiblioteca(PipeProfile perfil, string sistema)
        {
            if (perfil != null && !string.IsNullOrWhiteSpace(perfil.LibraryRvtPath) && File.Exists(perfil.LibraryRvtPath))
                return perfil.LibraryRvtPath;

            if (!Directory.Exists(PastaBibliotecas))
                return string.Empty;

            var rvts = Directory.GetFiles(PastaBibliotecas, "*.rvt", SearchOption.AllDirectories);
            if (rvts.Length == 0)
                return string.Empty;

            string s = (sistema ?? "").ToLowerInvariant();
            if (s.Contains("esgoto"))
            {
                var esg = rvts.FirstOrDefault(f => ContemAlgum(Path.GetFileName(f), "esgoto", "sanit"));
                if (esg != null) return esg;
            }
            else if (s.Contains("quente"))
            {
                var aq = rvts.FirstOrDefault(f => ContemAlgum(Path.GetFileName(f), "quente", "cpvc", "ppr"));
                if (aq != null) return aq;
            }

            return rvts.FirstOrDefault(f => ContemAlgum(Path.GetFileName(f), "agua", "fria", "sold", "amanco")) ?? rvts[0];
        }

        public static PipeType ImportarPipeTypeDeBiblioteca(Document docDestino, string caminhoRvt, string nomePipeType)
        {
            Document libDoc = null;
            try
            {
                libDoc = docDestino.Application.OpenDocumentFile(caminhoRvt);
                var origem = (!string.IsNullOrWhiteSpace(nomePipeType) ? BuscarPipeTypePorNome(libDoc, nomePipeType) : null)
                    ?? ListarPipeTypesProntos(libDoc).FirstOrDefault();

                if (origem == null)
                    return null;

                string nomeReal = origem.Name;

                ExecutarEmTransacao(docDestino, "Smart Hidro - Importar Tipo de Tubo", () =>
                {
                    var ids = new List<ElementId> { origem.Id };
                    var options = new CopyPasteOptions();
                    options.SetDuplicateTypeNamesHandler(new SilentDuplicateHandler());

                    ElementTransformUtils.CopyElements(
                        libDoc,
                        ids,
                        docDestino,
                        Transform.Identity,
                        options);
                });

                var ptImp = BuscarPipeTypePorNome(docDestino, nomeReal); if (ptImp != null) { ExecutarEmTransacao(docDestino, "Smart Hidro - Ativar Conexoes", () => { var rpm = ptImp.RoutingPreferenceManager; foreach (var g in new[] { RoutingPreferenceRuleGroupType.Elbows, RoutingPreferenceRuleGroupType.Junctions, RoutingPreferenceRuleGroupType.Transitions, RoutingPreferenceRuleGroupType.Unions, RoutingPreferenceRuleGroupType.Caps }) for (int i = 0; i < rpm.GetNumberOfRules(g); i++) if (rpm.GetRule(g, i) is var r && r != null && docDestino.GetElement(r.MEPPartId) is FamilySymbol fs && !fs.IsActive) try { fs.Activate(); } catch (Exception exSvc2) { RelatorioOperacao.Registrar(exSvc2, "PipeRoutingProfileService"); } try { docDestino.Regenerate(); } catch (Exception exSvc3) { RelatorioOperacao.Registrar(exSvc3, "PipeRoutingProfileService"); } }); } return ptImp;
            }
            catch (Exception ex) { try { Directory.CreateDirectory(Path.Combine(PastaConfig, "Logs")); File.AppendAllText(Path.Combine(PastaConfig, "Logs", "PipeRoutingProfile.log"), "[" + DateTime.Now.ToString("HH:mm:ss") + "] ImportErro: " + ex.Message + "\r\n"); } catch (Exception exSvc4) { RelatorioOperacao.Registrar(exSvc4, "PipeRoutingProfileService"); } return null; }
            finally
            {
                if (libDoc != null)
                {
                    try { libDoc.Close(false); } catch (Exception exSvc5) { RelatorioOperacao.Registrar(exSvc5, "PipeRoutingProfileService"); }
                }
            }
        }

        public static void ConfigurarPreferenciasComSeguranca(Document doc, PipeType pipeType)
        {
            try
            {
                var conexoes = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PipeFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                ExecutarEmTransacao(doc, "Smart Hidro - Configurar Preferencias", () =>
                {
                    var rpm = pipeType.RoutingPreferenceManager;
                    try { rpm.PreferredJunctionType = PreferredJunctionType.Tee; } catch (Exception exSvc6) { RelatorioOperacao.Registrar(exSvc6, "PipeRoutingProfileService"); }

                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Elbows);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Junctions);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Transitions);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Unions);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Caps);
                });
            }
            catch (Exception exSvc7) { RelatorioOperacao.Registrar(exSvc7, "PipeRoutingProfileService"); }
        }

        private static void TentarAdicionarRegraSegura(
            Document doc,
            RoutingPreferenceManager rpm,
            List<FamilySymbol> conexoes,
            RoutingPreferenceRuleGroupType groupType)
        {
            if (TemRegraValida(doc, rpm, groupType))
                return;

            var candidatas = conexoes
                .Where(s => EhCompativelComGrupo(s, groupType))
                .OrderBy(s => s.FamilyName.IndexOf("Aninhad", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                .ToList();

            foreach (var symbol in candidatas)
            {
                try
                {
                    if (!symbol.IsActive)
                    {
                        symbol.Activate();
                        doc.Regenerate();
                    }

                    var regra = new RoutingPreferenceRule(symbol.Id, $"SmartHidro - {symbol.FamilyName}");
                    regra.AddCriterion(PrimarySizeCriterion.All());
                    rpm.AddRule(groupType, regra, 0);
                    return;
                }
                catch (Exception exSvc8) { RelatorioOperacao.Registrar(exSvc8, "PipeRoutingProfileService"); }
            }
        }

        public static bool EhCompativelComGrupo(FamilySymbol symbol, RoutingPreferenceRuleGroupType groupType)
        {
            if (symbol == null || symbol.Family == null) return false;

            Parameter p = symbol.Family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
            if (p == null || !p.HasValue) return false;

            PartType partType = (PartType)p.AsInteger();

            switch (groupType)
            {
                case RoutingPreferenceRuleGroupType.Elbows:
                    return partType == PartType.Elbow;
                case RoutingPreferenceRuleGroupType.Junctions:
                    return partType == PartType.Tee || partType == PartType.Wye;
                case RoutingPreferenceRuleGroupType.Transitions:
                    return partType == PartType.Transition;
                case RoutingPreferenceRuleGroupType.Unions:
                    return partType == PartType.Union;
                case RoutingPreferenceRuleGroupType.Caps:
                    return partType == PartType.Cap;
                default:
                    return false;
            }
        }

        private static PipeType BuscarPipeTypePorNome(Document doc, string nome)
        {
            if (string.IsNullOrWhiteSpace(nome)) return null;
            string alvo = RemoverAcentos(nome).ToLowerInvariant();
            var todos = new FilteredElementCollector(doc)
                .OfClass(typeof(PipeType))
                .Cast<PipeType>()
                .ToList();

            return todos.FirstOrDefault(pt => RemoverAcentos(pt.Name).ToLowerInvariant().Equals(alvo))
                ?? todos.FirstOrDefault(pt => RemoverAcentos(pt.Name).ToLowerInvariant().Contains(alvo));
        }

        private static void ExecutarEmTransacao(Document doc, string nomeTransacao, Action acao)
        {
            if (doc.IsModifiable)
            {
                acao();
                return;
            }

            using (var tx = new Transaction(doc, nomeTransacao))
            {
                tx.Start();
                acao();
                tx.ConfirmarOuFalhar();
            }
        }

        private class SilentDuplicateHandler : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
            {
                return DuplicateTypeAction.UseDestinationTypes;
            }
        }
    }
}