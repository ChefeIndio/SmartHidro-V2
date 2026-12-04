#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Routing;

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

        // ------------------------------------------------------------------------------------------------------------------
        // Tipo de tubo utilizável para um diâmetro: duplica o "Default", vincula joelho/tê JÁ TESTADOS e valida com a sonda.
        // Carregar um .rfa só traz peças (FamilySymbol); o PipeType e a regra de roteamento que aponta para a peça são do tipo de tubo.
        // ------------------------------------------------------------------------------------------------------------------
        public sealed class ResultadoPreparoTipo
        {
            public PipeType Tipo;
            public bool Ok, JoelhoOk, TeOk, CriouTipo;
            public string Detalhe = "";
            public string Mensagem = "";
        }

        public static List<ConexaoTemplate> ListarConexoes(Document doc)
        {
            var r = new List<ConexaoTemplate>();
            foreach (FamilySymbol s in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PipeFitting).OfClass(typeof(FamilySymbol)))
            {
                if (PlanejadorTipoTubo.Bloqueada(s.FamilyName, s.Name)) continue;   // ex.: ZNãoUsar
                var classe = ClasseConexao.Desconhecida;
                var p = s.Family?.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                if (p != null && p.HasValue)
                {
                    var pt = (PartType)p.AsInteger();
                    classe = pt == PartType.Elbow ? ClasseConexao.Joelho : (pt == PartType.Tee || pt == PartType.Wye) ? ClasseConexao.Te
                        : pt == PartType.Transition ? ClasseConexao.Reducao : pt == PartType.Union ? ClasseConexao.Uniao : pt == PartType.Cap ? ClasseConexao.Tampao : ClasseConexao.Desconhecida;
                }
                r.Add(new ConexaoTemplate(s.Id.Value, s.FamilyName, s.Name, classe, s.Family?.Id.Value ?? 0));
            }
            return r;
        }

        private static (bool Joelho, bool Te) Resultado(string detalhe)
            => (string.IsNullOrEmpty(detalhe) || detalhe.IndexOf("Joelho:", StringComparison.Ordinal) < 0,
                string.IsNullOrEmpty(detalhe) || detalhe.IndexOf("Tê:", StringComparison.Ordinal) < 0);

        /// <summary>Nomes das famílias (do grupo) que as regras de roteamento do tipo de tubo já usam: é a família que o usuário vinculou.</summary>
        private static List<string> FamiliasDasRegras(Document doc, RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType grupo)
        {
            var r = new List<string>();
            int n = rpm.GetNumberOfRules(grupo);
            for (int i = 0; i < n; i++)
                if (rpm.GetRule(grupo, i)?.MEPPartId is ElementId id && id != ElementId.InvalidElementId && doc.GetElement(id) is FamilySymbol fs) r.Add($"{fs.FamilyName} : {fs.Name}");
            return r;
        }

        /// <summary>
        /// Garante joelho e tê inseríveis em <paramref name="diametroMm"/>, SEM trocar a família que o usuário indicou:
        /// • tipo escolhido pelo usuário com regra própria no grupo: é mantido; se a peça não serve no diâmetro, a mensagem diz qual família e qual Ø;
        /// • grupo sem regra (ou tipo recém-criado): vincula a primeira família candidata que a sonda aceita, as indicadas primeiro;
        /// • <paramref name="familiasIndicadas"/> + <paramref name="forcarIndicadas"/>: as famílias que o usuário acabou de carregar passam a ser a regra nº 1.
        /// <paramref name="duplicarBase"/> cria um tipo novo a partir de <paramref name="tipo"/> (o "Default" nunca é alterado).
        /// </summary>
        public static ResultadoPreparoTipo GarantirConexoes(Document doc, PipeType tipo, bool duplicarBase, ElementId systemTypeId, double diametroMm, List<string> logs = null,
            IReadOnlySet<long> familiasIndicadas = null, bool forcarIndicadas = false)
        {
            var res = new ResultadoPreparoTipo { Tipo = tipo };
            var nivel = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();
            if (nivel == null) { res.Mensagem = "O projeto não tem nenhum nível; crie um nível antes de traçar."; return res; }
            if (systemTypeId == null || systemTypeId == ElementId.InvalidElementId || doc.GetElement(systemTypeId) == null)
            { res.Mensagem = "Não há sistema de tubulação para testar as conexões."; return res; }
            double dnFt = UnitUtils.ConvertToInternalUnits(diametroMm > 0 ? diametroMm : 25.0, UnitTypeId.Millimeters);
            var conexoes = ListarConexoes(doc);
            string mensagemFamilia = null;

            ExecutarEmTransacao(doc, "Smart Hidro - Preparar tipo de tubo", () =>
            {
                PipeType alvo = tipo;
                if (duplicarBase)
                {
                    // o tipo leva o nome REAL da família do usuário; sem família indicada não se cria tipo (nada de "Tubo SmartHidro")
                    var nomesFam = conexoes.Where(c => c.FamiliaId != 0 && familiasIndicadas != null && familiasIndicadas.Contains(c.FamiliaId)
                        && PlanejadorTipoTubo.ClasseEfetiva(c) is ClasseConexao.Joelho or ClasseConexao.Te).Select(c => c.Familia);
                    string nomeBase = PlanejadorTipoTubo.NomeTipoDaFamilia(nomesFam);
                    if (nomeBase == null)
                    {
                        mensagemFamilia = "Nenhuma família de joelho/tê foi reconhecida. Carregue a família do fabricante (Conexões de Tubulação) pelo botão 'Carregar famílias (.rfa)…'; o Smart Hidro não cria tipo de tubo genérico nem usa o 'Default'.";
                        return;
                    }
                    string nome = PlanejadorTipoTubo.NomeUnico(nomeBase, new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().Select(t => t.Name));
                    if (tipo.Duplicate(nome) is PipeType novo)
                    {
                        alvo = novo; res.CriouTipo = true;
                        // o duplicado herda as regras do tipo de origem: zera, para só valerem as peças da família do usuário
                        var rpmNovo = novo.RoutingPreferenceManager;
                        foreach (var gr in new[] { RoutingPreferenceRuleGroupType.Elbows, RoutingPreferenceRuleGroupType.Junctions, RoutingPreferenceRuleGroupType.Transitions, RoutingPreferenceRuleGroupType.Unions, RoutingPreferenceRuleGroupType.Caps })
                            for (int i = rpmNovo.GetNumberOfRules(gr) - 1; i >= 0; i--) rpmNovo.RemoveRule(gr, i);
                        logs?.Add($"[Tipo de tubo] Criado '{nome}' (nome da família) com as peças dela.");
                    }
                }
                res.Tipo = alvo;
                var rpm = alvo.RoutingPreferenceManager;
                bool protegido = !res.CriouTipo;   // regra que o usuário vinculou num tipo dele não é trocada por outra família
                var grupos = new[]
                {
                    (Grupo: RoutingPreferenceRuleGroupType.Elbows, G: GrupoConexao.Joelho, Prefixo: "Joelho:", Peca: "joelho"),
                    (Grupo: RoutingPreferenceRuleGroupType.Junctions, G: GrupoConexao.Juncao, Prefixo: "Tê:", Peca: "tê")
                };

                var t0 = PipeFittingAutoConnector.VerificarConexoes(doc, alvo.Id, systemTypeId, nivel.Id, dnFt);
                (res.JoelhoOk, res.TeOk) = Resultado(t0.Detalhe); res.Detalhe = t0.Detalhe;
                try { rpm.PreferredJunctionType = PreferredJunctionType.Tee; } catch (Exception ex) { RelatorioOperacao.Registrar(ex, "PreferredJunctionType"); }

                foreach (var g in grupos)
                {
                    bool ok = g.G == GrupoConexao.Joelho ? res.JoelhoOk : res.TeOk;
                    bool forcar = forcarIndicadas && PlanejadorTipoTubo.TemIndicadas(conexoes, g.G, familiasIndicadas);
                    bool temRegra = TemRegraValida(doc, rpm, g.Grupo);
                    if (ok && !forcar) continue;
                    if (!forcar && protegido && temRegra) continue;     // mantém a família do usuário; a falha é explicada abaixo
                    bool vinculou = AjustarGrupoComSonda(doc, alvo, rpm, g.Grupo, g.G, conexoes, systemTypeId, nivel.Id, dnFt, diametroMm, g.Prefixo, familiasIndicadas, forcar, alvo.Name);
                    if (g.G == GrupoConexao.Joelho) res.JoelhoOk = res.JoelhoOk || vinculou; else res.TeOk = res.TeOk || vinculou;
                    if (forcar && !vinculou)
                    {
                        var nomes = conexoes.Where(c => c.FamiliaId != 0 && familiasIndicadas.Contains(c.FamiliaId) && PlanejadorTipoTubo.ClasseEfetiva(c) == (g.G == GrupoConexao.Joelho ? ClasseConexao.Joelho : ClasseConexao.Te)).Select(c => c.Familia);
                        mensagemFamilia = (mensagemFamilia == null ? "" : mensagemFamilia + "\n") + PlanejadorTipoTubo.MensagemFamiliaSemPeca(alvo.Name, diametroMm, g.Peca, nomes, null);
                        if (g.G == GrupoConexao.Joelho) res.JoelhoOk = false; else res.TeOk = false;
                    }
                }

                var t1 = PipeFittingAutoConnector.VerificarConexoes(doc, alvo.Id, systemTypeId, nivel.Id, dnFt);
                var (j1, e1) = Resultado(t1.Detalhe);
                res.JoelhoOk = j1 && (mensagemFamilia == null || res.JoelhoOk); res.TeOk = e1 && (mensagemFamilia == null || res.TeOk); res.Detalhe = t1.Detalhe;
                res.Ok = t1.Ok && mensagemFamilia == null;
                if (res.Ok) ConfigurarPreferenciasComSeguranca(doc, alvo);   // transições/uniões/tampas: melhor esforço, sem sonda

                if (!res.Ok && res.CriouTipo) { doc.Delete(alvo.Id); res.Tipo = tipo; res.CriouTipo = false; }
                else if (!res.Ok)
                {
                    // família do usuário sem peça neste Ø: nomeia a família que o tipo usa
                    var msgs = new List<string>();
                    foreach (var g in grupos)
                    {
                        bool ok = g.G == GrupoConexao.Joelho ? res.JoelhoOk : res.TeOk;
                        if (!ok && TemRegraValida(doc, rpm, g.Grupo))
                            msgs.Add(PlanejadorTipoTubo.MensagemFamiliaSemPeca(alvo.Name, diametroMm, g.Peca, FamiliasDasRegras(doc, rpm, g.Grupo), res.Detalhe));
                    }
                    if (msgs.Count > 0 && mensagemFamilia == null) mensagemFamilia = string.Join("\n", msgs);
                }
            });

            if (!res.Ok) res.Mensagem = mensagemFamilia ?? PlanejadorTipoTubo.MensagemSemConexao(res.Tipo?.Name, diametroMm, conexoes, res.JoelhoOk, res.TeOk, res.Detalhe);
            else if (logs != null) logs.Add($"[Tipo de tubo] '{res.Tipo.Name}' valida joelho e tê em Ø {diametroMm:F0} mm.");
            return res;
        }

        /// <summary>Testa, uma a uma, as famílias candidatas do grupo (as indicadas pelo usuário primeiro); fica com a primeira que a sonda aceita e a deixa como regra nº 1.</summary>
        private static bool AjustarGrupoComSonda(Document doc, PipeType tipo, RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType grupo, GrupoConexao g,
            List<ConexaoTemplate> conexoes, ElementId systemTypeId, ElementId nivelId, double dnFt, double dnMm, string prefixoErro, IReadOnlySet<long> indicadas, bool somenteIndicadas, string nomeTipoTubo)
        {
            foreach (var c in PlanejadorTipoTubo.Candidatas(conexoes, g, dnMm, indicadas, somenteIndicadas, nomeTipoTubo).Take(12))
            {
                var symbol = doc.GetElement(new ElementId(c.Id)) as FamilySymbol;
                if (symbol == null) continue;
                bool adicionou = false;
                try
                {
                    if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                    // a mesma peça não fica duplicada nas regras
                    for (int i = rpm.GetNumberOfRules(grupo) - 1; i >= 0; i--)
                        if (rpm.GetRule(grupo, i)?.MEPPartId == symbol.Id) rpm.RemoveRule(grupo, i);
                    var regra = new RoutingPreferenceRule(symbol.Id, $"SmartHidro - {symbol.FamilyName} - {symbol.Id.Value}");
                    regra.AddCriterion(PrimarySizeCriterion.All());
                    rpm.AddRule(grupo, regra, 0); adicionou = true;
                    var t = PipeFittingAutoConnector.VerificarConexoes(doc, tipo.Id, systemTypeId, nivelId, dnFt);
                    if (t.Detalhe == null || t.Detalhe.IndexOf(prefixoErro, StringComparison.Ordinal) < 0) return true;
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Regra de roteamento"); }
                if (adicionou) { try { rpm.RemoveRule(grupo, 0); } catch (Exception ex) { RelatorioOperacao.Registrar(ex, "RemoveRule"); } }
            }
            return false;
        }

        /// <summary>
        /// Depois de carregar famílias: as peças (joelho/tê) das famílias que o usuário ACABOU de carregar viram as regras nº 1 do tipo
        /// "PVC - Smart Hidro" (criado a partir do Default se não existir), cada uma validada pela sonda no diâmetro pedido.
        /// Sem peças de conexão nas famílias carregadas, só garante que exista um tipo utilizável.
        /// </summary>
        public static string PrepararAposCarga(Document doc, IReadOnlySet<long> familiasIndicadas = null, double diametroMm = 25.0)
        {
            var sistema = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                .OrderBy(s => s.SystemClassification == MEPSystemClassification.DomesticColdWater ? 0 : 1).FirstOrDefault();
            if (sistema == null) return "Não há sistema de tubulação no projeto: o tipo de tubo será preparado no primeiro traçado.";
            var tipos = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().ToList();
            var conexoes = ListarConexoes(doc);
            bool temIndicadas = PlanejadorTipoTubo.TemIndicadas(conexoes, GrupoConexao.Joelho, familiasIndicadas) || PlanejadorTipoTubo.TemIndicadas(conexoes, GrupoConexao.Juncao, familiasIndicadas);
            if (!temIndicadas)
                return "Nenhuma peça de joelho/tê foi reconhecida nas famílias carregadas (famílias com 'ZNãoUsar' são ignoradas). Carregue famílias da categoria Conexões de Tubulação.";

            // o tipo tem o nome REAL da família: reaproveita se já existe, senão cria a partir do tipo de origem (o "Default" não é alterado)
            var nomesFam = conexoes.Where(c => c.FamiliaId != 0 && familiasIndicadas.Contains(c.FamiliaId) && PlanejadorTipoTubo.ClasseEfetiva(c) is ClasseConexao.Joelho or ClasseConexao.Te).Select(c => c.Familia);
            string nomeTipo = PlanejadorTipoTubo.NomeTipoDaFamilia(nomesFam);
            var existente = tipos.FirstOrDefault(t => t.Name.Equals(nomeTipo, StringComparison.OrdinalIgnoreCase));
            var logs = new List<string>();
            ResultadoPreparoTipo r;
            if (existente != null) r = GarantirConexoes(doc, existente, false, sistema.Id, diametroMm, logs, familiasIndicadas, true);
            else
            {
                var origem = tipos.FirstOrDefault(t => t.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) ?? tipos.FirstOrDefault();
                if (origem == null) return "O projeto não tem nenhum tipo de tubo para servir de origem.";
                r = GarantirConexoes(doc, origem, true, sistema.Id, diametroMm, logs, familiasIndicadas, true);
            }
            return r.Ok ? string.Join("\n", logs) : r.Mensagem;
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

                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Elbows, pipeType.Name);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Junctions, pipeType.Name);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Transitions, pipeType.Name);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Unions, pipeType.Name);
                    TentarAdicionarRegraSegura(doc, rpm, conexoes, RoutingPreferenceRuleGroupType.Caps, pipeType.Name);
                });
            }
            catch (Exception exSvc7) { RelatorioOperacao.Registrar(exSvc7, "PipeRoutingProfileService"); }
        }

        private static void TentarAdicionarRegraSegura(
            Document doc,
            RoutingPreferenceManager rpm,
            List<FamilySymbol> conexoes,
            RoutingPreferenceRuleGroupType groupType,
            string nomeTipoTubo)
        {
            if (TemRegraValida(doc, rpm, groupType))
                return;

            var candidatas = conexoes
                .Where(s => EhCompativelComGrupo(s, groupType) && PlanejadorTipoTubo.Permitida(s.FamilyName, s.Name, nomeTipoTubo))   // sem ZNãoUsar e sem misturar Roscável/Soldável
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