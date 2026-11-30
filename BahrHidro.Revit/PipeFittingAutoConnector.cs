using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit
{
    public static class PipeFittingAutoConnector
    {
        // ---------------------------------------------------------------------------------------
        // Auditoria E8: esta rotina era chamada a CADA tubo criado e, a cada chamada, (1) verificava/carregava
        // famílias — varrendo a biblioteca do disco se faltasse transição —, (2) alterava as regras de TODOS os
        // tipos de tubo do projeto e (3) escolhia a primeira conexão do tipo certo, sem olhar material
        // (podia pôr joelho de esgoto/aço em tubo de PVC de pressão). Agora: saída imediata quando o tipo já
        // tem regras; apenas o tipo usado; conexões compatíveis com material e disciplina.
        // ---------------------------------------------------------------------------------------
        public static bool EnsureElbowRoutingPreference(Document doc, ElementId pipeTypeId)
        {
            if (doc == null || pipeTypeId == ElementId.InvalidElementId) return false;
            if (doc.GetElement(pipeTypeId) is not PipeType targetPt) return false;

            if (TemRegrasValidas(doc, targetPt)) return true; // caminho rápido (chamadas repetidas)

            FamilyLoader.EnsureEssentialFittings(doc);
            return EnsureRoutingPreferences(doc, targetPt);
        }

        private static bool TemRegrasValidas(Document doc, PipeType pt)
        {
            var rpm = pt.RoutingPreferenceManager;
            if (rpm == null) return false;
            bool Grupo(RoutingPreferenceRuleGroupType g)
            {
                if (rpm.GetNumberOfRules(g) == 0) return false;
                var r = rpm.GetRule(g, 0);
                return r != null && doc.GetElement(r.MEPPartId) is FamilySymbol fs && fs.IsActive;
            }
            return Grupo(RoutingPreferenceRuleGroupType.Elbows) && Grupo(RoutingPreferenceRuleGroupType.Junctions);
        }

        public static bool EnsureRoutingPreferences(Document doc, PipeType? pipeType)
        {
            if (doc == null || pipeType == null) return false;

            var rpm = pipeType.RoutingPreferenceManager;
            if (rpm == null) return false;

            var fittingSymbols = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_PipeFitting)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .ToList();

            if (fittingSymbols.Count == 0) return false;

            // Compatibilidade de material e disciplina com o tipo de tubo
            fittingSymbols = OrdenarPorCompatibilidade(pipeType, fittingSymbols);

            bool okElbow = EnsureRuleGroup(doc, rpm, fittingSymbols, RoutingPreferenceRuleGroupType.Elbows, PartType.Elbow, new[] { "joelho", "elbow", "curva" });
            EnsureRuleGroup(doc, rpm, fittingSymbols, RoutingPreferenceRuleGroupType.Junctions, PartType.Tee, new[] { "te ", "tê", "tee", "junção", "juncao" });
            EnsureRuleGroup(doc, rpm, fittingSymbols, RoutingPreferenceRuleGroupType.Transitions, PartType.Transition, new[] { "redu", "transi", "bucha" });
            return okElbow;
        }

        private static readonly string[] Materiais = { "cpvc", "ppr", "pex", "pvc", "cobre", "copper", "galv", "aco", "steel", "ferro", "pead", "hdpe" };
        private static readonly string[] TermosEsgoto = { "sanit", "esgoto", "dwv", "sewer", "drain", "wye", "junção 45", "juncao 45" };

        private static List<FamilySymbol> OrdenarPorCompatibilidade(PipeType pt, List<FamilySymbol> simbolos)
        {
            string nomeTubo = RemoverAcentosSimples($"{pt.Name} {pt.FamilyName}").ToLowerInvariant();
            string? material = Materiais.FirstOrDefault(m => nomeTubo.Contains(m));
            bool tuboEsgoto = TermosEsgoto.Any(t => nomeTubo.Contains(t)) || nomeTubo.Contains("vent");

            int Pontuacao(FamilySymbol fs)
            {
                string n = RemoverAcentosSimples($"{fs.FamilyName} {fs.Name}").ToLowerInvariant();
                bool conexaoEsgoto = TermosEsgoto.Any(t => n.Contains(t));
                int pontos = 0;
                if (conexaoEsgoto == tuboEsgoto) pontos += 10; else pontos -= 20; // disciplina incompatível: evitar
                if (material != null)
                {
                    if (n.Contains(material)) pontos += 5;
                    else if (Materiais.Any(m => m != material && n.Contains(m) && !(material == "cpvc" && m == "pvc"))) pontos -= 5;
                }
                return pontos;
            }

            return simbolos.OrderByDescending(Pontuacao).ToList();
        }

        private static string RemoverAcentosSimples(string texto)
        {
            var normalized = texto.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(normalized.Length);
            foreach (char c in normalized)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString();
        }

        private static bool EnsureRuleGroup(
            Document doc,
            RoutingPreferenceManager rpm,
            List<FamilySymbol> symbols,
            RoutingPreferenceRuleGroupType groupType,
            PartType targetPartType,
            string[] nameHints)
        {
            if (rpm.GetNumberOfRules(groupType) > 0)
            {
                var existing = rpm.GetRule(groupType, 0);
                if (existing != null && existing.MEPPartId != ElementId.InvalidElementId)
                {
                    if (doc.GetElement(existing.MEPPartId) is FamilySymbol existingSym)
                    {
                        if (!existingSym.IsActive)
                        {
                            existingSym.Activate();
                            doc.Regenerate();
                        }
                        return true;
                    }
                }
            }

            // "symbols" já vem ordenado por compatibilidade de material/disciplina
            FamilySymbol? symbol = symbols.FirstOrDefault(s =>
            {
                var p = s.Family?.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                return p != null && p.AsInteger() == (int)targetPartType;
            });

            symbol ??= symbols.FirstOrDefault(s =>
            {
                string full = $" {s.FamilyName} {s.Name} ".ToLowerInvariant();
                return nameHints.Any(h => full.Contains(h));
            });

            if (symbol == null) return false;

            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }

            if (!global::BahrHidro.Revit.PipeRoutingProfileService.EhCompativelComGrupo(symbol, groupType))
            {
                var compativel = symbols
                    .Where(s => global::BahrHidro.Revit.PipeRoutingProfileService.EhCompativelComGrupo(s, groupType))
                    .OrderBy(s => s.FamilyName.IndexOf("Aninhad", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                    .FirstOrDefault();
                if (compativel == null) return false;
                symbol = compativel;
                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }
            }
            if (groupType == RoutingPreferenceRuleGroupType.Junctions)
            {
                try { rpm.PreferredJunctionType = PreferredJunctionType.Tee; } catch (Exception exTe) { RelatorioOperacao.Registrar(exTe, "PreferredJunctionType"); }
            }
            try
            {
                var novaRegra = new RoutingPreferenceRule(symbol.Id, $"Regra Automática Smart Hidro ({groupType})");
                novaRegra.AddCriterion(PrimarySizeCriterion.All());
                rpm.AddRule(groupType, novaRegra, 0);
            }
            catch (Exception exRegra)
            {
                RelatorioOperacao.Registrar(exRegra, "Regra de roteamento não adicionada");
                return false;
            }
            RelatorioOperacao.RegistrarAviso($"Preferência de traçado criada no tipo de tubo: {groupType} → {symbol.FamilyName} ({symbol.Name}). Confira se é a conexão desejada.");
            return true;
        }

        public static int ConnectPipesWithElbows(Document doc, IEnumerable<Pipe> createdPipes)
        {
            var pipes = createdPipes?.Where(p => p != null && p.IsValidObject).Distinct().ToList();
            if (doc == null || pipes == null || pipes.Count == 0) return 0;

            PipeNetworkHelper.NormalizePipesForSizing(doc, pipes);
            EnsureElbowRoutingPreference(doc, pipes[0].GetTypeId());
            doc.Regenerate();

            int connectedCount = 0;
            const double tolFeet = 0.05; // ~15 mm

            // 1. Conecta pontas coincidentes (Joelho para ângulos, Luva/Redução ou ConnectTo para colineares)
            for (int i = 0; i < pipes.Count; i++)
            {
                if (!pipes[i].IsValidObject) continue;
                foreach (var cA in GetOpenEndConnectors(pipes[i]).ToList())
                {
                    if (!pipes[i].IsValidObject || cA.IsConnected) continue;
                    for (int j = i + 1; j < pipes.Count; j++)
                    {
                        if (!pipes[j].IsValidObject) continue;
                        foreach (var cB in GetOpenEndConnectors(pipes[j]).ToList())
                        {
                            if (!pipes[i].IsValidObject || !pipes[j].IsValidObject || cA.IsConnected || cB.IsConnected) continue;
                            if (cA.Origin.DistanceTo(cB.Origin) <= tolFeet)
                            {
                                double angle = cA.CoordinateSystem.BasisZ.AngleTo(cB.CoordinateSystem.BasisZ);
                                if (angle > 0.03 && angle < Math.PI - 0.03)
                                {
                                    // joelho entre bitolas diferentes (ex.: coluna DN32 → ramal DN25): a família comercial de joelho não tem
                                    // redução e o Revit a "conserta" apagando a peça ("Can't create surface of revolution"). O joelho sai
                                    // no maior diâmetro; o dimensionamento depois troca as bitolas com as peças certas.
                                    if (Math.Abs(cA.Radius - cB.Radius) > 0.001) IgualarDiametros(doc, cA, cB);
                                    try
                                    {
                                        doc.Create.NewElbowFitting(cA, cB);
                                        connectedCount++;
                                    }
                                    catch (System.Exception exJoelho)
                                    {
                                        // Ligar direto dois tubos em ângulo é inválido no Revit ("modificado para direção oposta") e desfaz a transação inteira:
                                        // as pontas ficam livres e o ponto vai para o relatório.
                                        RelatorioOperacao.Registrar(exJoelho, "Joelho não criado: ponta deixada livre (ligar direto desfaria o traçado). Verifique trecho curto ou Preferências de Roteamento", pipes[i].Id);
                                    }
                                }
                                else if (angle <= 0.03)
                                {
                                    // as duas pontas apontam para o mesmo lado: um tubo volta sobre o outro (sobreposição).
                                    // Ligar assim o Revit recusa ("modificado para direção oposta") e desfaz tudo; deixa livre e avisa.
                                    RelatorioOperacao.RegistrarAviso("Dois tubos se sobrepõem (um volta sobre o outro) neste ponto; não foram ligados. Afaste o ponto ou refaça o traçado.", pipes[i].Id);
                                }
                                else if (Math.Abs(cA.Radius - cB.Radius) > 0.001)
                                {
                                    try
                                    {
                                        doc.Create.NewTransitionFitting(cA, cB);
                                        connectedCount++;
                                    }
                                    catch (System.Exception exRed)
                                    {
                                        RelatorioOperacao.Registrar(exRed, "Redução não criada: tubos ligados direto, sem peça", pipes[i].Id);
                                        try { cA.ConnectTo(cB); connectedCount++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                                    }
                                }
                                else
                                {
                                    try { cA.ConnectTo(cB); connectedCount++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                                }
                            }
                        }
                    }
                }
            }

            // 2. Conecta ramais que encostam no meio de outro tubo com Tê (quebrando o tronco)
            var workingPipes = new List<Pipe>(pipes);
            foreach (var branch in pipes)
            {
                if (!branch.IsValidObject) continue;
                foreach (var cBranch in GetOpenEndConnectors(branch).ToList())
                {
                    if (!branch.IsValidObject || cBranch.IsConnected) continue;
                    XYZ pt = cBranch.Origin;

                    for (int k = 0; k < workingPipes.Count; k++)
                    {
                        var host = workingPipes[k];
                        if (!host.IsValidObject || host.Id == branch.Id) continue;
                        if (host.Location is not LocationCurve lc || lc.Curve is not Line line) continue;

                        XYZ p0 = line.GetEndPoint(0);
                        XYZ p1 = line.GetEndPoint(1);
                        if (pt.DistanceTo(p0) <= tolFeet || pt.DistanceTo(p1) <= tolFeet) continue;

                        IntersectionResult proj = line.Project(pt);
                        if (proj != null && proj.Distance <= tolFeet)
                        {
                            try
                            {
                                ElementId splitId = PlumbingUtils.BreakCurve(doc, host.Id, proj.XYZPoint);
                                if (splitId != ElementId.InvalidElementId && doc.GetElement(splitId) is Pipe splitPipe)
                                {
                                    workingPipes.Add(splitPipe);
                                    var cHost1 = GetClosestOpenEnd(host, proj.XYZPoint, tolFeet);
                                    var cHost2 = GetClosestOpenEnd(splitPipe, proj.XYZPoint, tolFeet);
                                    if (cHost1 != null && cHost2 != null)
                                    {
                                        if (ConstrutorRedeRevit.TentarTe(doc, cHost1, cHost2, cBranch, igualarDiametros: false)
                                            || ConstrutorRedeRevit.TentarTe(doc, cHost1, cHost2, cBranch, igualarDiametros: true))
                                            connectedCount++;
                                        else
                                        {
                                            RelatorioOperacao.RegistrarAviso("Tê não criado: a derivação ficou com a ponta livre (ligar direto desfaria o traçado). Verifique o tê nas Preferências de Roteamento do tipo de tubo.", branch.Id);
                                            try { cHost1.ConnectTo(cHost2); connectedCount++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }   // só a corrida (colinear)
                                        }
                                        break;
                                    }
                                }
                            }
                            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                    }
                }
            }

            return connectedCount;
        }

        /// <summary>Põe os dois tubos no maior diâmetro (antes de criar um joelho entre eles).</summary>
        private static void IgualarDiametros(Document doc, Connector a, Connector b)
        {
            try
            {
                var tubos = new[] { a.Owner, b.Owner }.OfType<Pipe>().ToList();
                if (tubos.Count < 2) return;
                double maior = tubos.Max(t => t.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0);
                foreach (var t in tubos)
                {
                    var dp = t.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (dp != null && !dp.IsReadOnly && maior > 0 && Math.Abs(dp.AsDouble() - maior) > 1e-6) dp.Set(maior);
                }
                doc.Regenerate();
                RelatorioOperacao.RegistrarAviso("Joelho entre bitolas diferentes criado no maior diâmetro (a família não tem redução); o dimensionamento ajusta as bitolas.", a.Owner.Id);
            }
            catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, "Igualar diâmetros no joelho"); }
        }

        public sealed record ProblemaConexao(ElementId Id, string Motivo);

        /// <summary>
        /// Testa, antes de criar o traçado, se o Revit consegue criar joelho e tê para ESTE tipo de tubo e ESTE diâmetro.
        /// O teste roda numa subtransação desfeita ao final, longe do modelo; nada fica gravado.
        /// Sem isso, a falta de peças só aparecia como tubos soltos ou em canto vivo, sem mensagem alguma.
        /// </summary>
        public static (bool Ok, string Detalhe) VerificarConexoes(Document doc, ElementId pipeTypeId, ElementId systemTypeId, ElementId levelId, double diameterFeet)
        {
            var erros = new List<string>();
            EnsureElbowRoutingPreference(doc, pipeTypeId);

            var sub = new SubTransaction(doc);
            sub.Start();
            try
            {
                Pipe Criar(XYZ a, XYZ b)
                {
                    Pipe novo = Pipe.Create(doc, systemTypeId, pipeTypeId, levelId, a, b);
                    Parameter? dn = novo.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (dn != null && !dn.IsReadOnly && diameterFeet > 0) dn.Set(diameterFeet);
                    return novo;
                }

                const double tol = 0.05;
                var origem = new XYZ(5000.0, 5000.0, 0.0);           // longe de qualquer elemento do projeto

                // joelho: dois tubos em ângulo reto
                XYZ juncaoJoelho = origem + new XYZ(2, 0, 0);
                Pipe j1 = Criar(origem, juncaoJoelho);
                Pipe j2 = Criar(juncaoJoelho, origem + new XYZ(2, 2, 0));
                doc.Regenerate();
                Connector? cj1 = GetClosestOpenEnd(j1, juncaoJoelho, tol);
                Connector? cj2 = GetClosestOpenEnd(j2, juncaoJoelho, tol);
                if (cj1 == null || cj2 == null) erros.Add("Joelho: conectores de teste não localizados.");
                else
                {
                    try { doc.Create.NewElbowFitting(cj1, cj2); }
                    catch (System.Exception ex) { erros.Add($"Joelho: {ex.Message}"); }
                }

                // tê: dois tubos colineares e um perpendicular
                XYZ baseTe = origem + new XYZ(20, 0, 0);
                XYZ juncaoTe = baseTe + new XYZ(2, 0, 0);
                Pipe t1 = Criar(baseTe, juncaoTe);
                Pipe t2 = Criar(juncaoTe, baseTe + new XYZ(4, 0, 0));
                Pipe t3 = Criar(juncaoTe, baseTe + new XYZ(2, 2, 0));
                doc.Regenerate();
                Connector? ct1 = GetClosestOpenEnd(t1, juncaoTe, tol);
                Connector? ct2 = GetClosestOpenEnd(t2, juncaoTe, tol);
                Connector? ct3 = GetClosestOpenEnd(t3, juncaoTe, tol);
                if (ct1 == null || ct2 == null || ct3 == null) erros.Add("Tê: conectores de teste não localizados.");
                else
                {
                    try { doc.Create.NewTeeFitting(ct1, ct2, ct3); }
                    catch (System.Exception ex) { erros.Add($"Tê: {ex.Message}"); }
                }
            }
            catch (System.Exception ex)
            {
                erros.Add($"Teste de conexões: {ex.Message}");
            }
            finally
            {
                if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
            }
            return (erros.Count == 0, string.Join(" | ", erros));
        }

        /// <summary>
        /// Aponta onde o traçado ficou sem peça de conexão: cantos em que dois tubos foram ligados direto (sem joelho)
        /// e pontas de tubo encostadas em outro tubo sem conexão (tê/joelho não criado).
        /// </summary>
        public static List<ProblemaConexao> ListarProblemasDeConexao(IReadOnlyList<Pipe> pipes)
        {
            var problemas = new List<ProblemaConexao>();
            var vistos = new HashSet<string>();
            const double tol = 0.05;
            string Par(Pipe a, Pipe b) => a.Id.Value < b.Id.Value ? $"{a.Id.Value}-{b.Id.Value}" : $"{b.Id.Value}-{a.Id.Value}";

            foreach (var p in pipes)
            {
                if (!p.IsValidObject || p.ConnectorManager == null) continue;
                foreach (Connector c in p.ConnectorManager.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End) continue;

                    if (c.IsConnected)
                    {
                        foreach (Connector r in c.AllRefs)
                        {
                            if (r.Owner is not Pipe outro || outro.Id == p.Id || r.ConnectorType != ConnectorType.End) continue;
                            double angulo = c.CoordinateSystem.BasisZ.AngleTo(r.CoordinateSystem.BasisZ);
                            if (Math.Abs(angulo - Math.PI) <= 0.03) continue;       // continuação reta: não é canto
                            if (vistos.Add(Par(p, outro)))
                                problemas.Add(new ProblemaConexao(p.Id, $"Canto sem joelho: os tubos {p.Id.Value} e {outro.Id.Value} foram ligados direto, sem peça de conexão."));
                        }
                    }
                    else
                    {
                        foreach (var outro in pipes)
                        {
                            if (!outro.IsValidObject || outro.Id == p.Id || outro.Location is not LocationCurve lc || lc.Curve is not Line linha) continue;
                            IntersectionResult? proj = linha.Project(c.Origin);
                            if (proj != null && proj.Distance <= tol)
                            {
                                if (vistos.Add(Par(p, outro)))
                                    problemas.Add(new ProblemaConexao(p.Id, $"Conexão não criada: a ponta do tubo {p.Id.Value} encosta no tubo {outro.Id.Value} mas não há joelho/tê."));
                                break;
                            }
                        }
                    }
                }
            }
            return problemas;
        }

        private static Connector? GetClosestOpenEnd(Pipe pipe, XYZ target, double tol)
        {
            return GetOpenEndConnectors(pipe)
                .OrderBy(c => c.Origin.DistanceTo(target))
                .FirstOrDefault(c => c.Origin.DistanceTo(target) <= tol);
        }

        private static List<Connector> GetOpenEndConnectors(Pipe pipe)
        {
            var result = new List<Connector>();
            var cm = pipe.ConnectorManager;
            if (cm == null) return result;
            foreach (Connector c in cm.Connectors)
            {
                if (c != null && c.ConnectorType == ConnectorType.End && !c.IsConnected)
                    result.Add(c);
            }
            return result;
        }
    }
}
