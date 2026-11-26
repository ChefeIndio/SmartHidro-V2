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

            rpm.AddRule(groupType, new RoutingPreferenceRule(symbol.Id, $"Regra Automática Smart Hidro ({groupType})"), 0);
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
                foreach (var cA in GetOpenEndConnectors(pipes[i]))
                {
                    if (cA.IsConnected) continue;
                    for (int j = i + 1; j < pipes.Count; j++)
                    {
                        foreach (var cB in GetOpenEndConnectors(pipes[j]))
                        {
                            if (cB.IsConnected) continue;
                            if (cA.Origin.DistanceTo(cB.Origin) <= tolFeet)
                            {
                                double angle = cA.CoordinateSystem.BasisZ.AngleTo(cB.CoordinateSystem.BasisZ);
                                if (angle > 0.03 && angle < Math.PI - 0.03)
                                {
                                    try
                                    {
                                        doc.Create.NewElbowFitting(cA, cB);
                                        connectedCount++;
                                    }
                                    catch
                                    {
                                        try { cA.ConnectTo(cB); connectedCount++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                                    }
                                }
                                else if (Math.Abs(cA.Radius - cB.Radius) > 0.001)
                                {
                                    try
                                    {
                                        doc.Create.NewTransitionFitting(cA, cB);
                                        connectedCount++;
                                    }
                                    catch
                                    {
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
                foreach (var cBranch in GetOpenEndConnectors(branch))
                {
                    if (cBranch.IsConnected) continue;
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
                                        try
                                        {
                                            doc.Create.NewTeeFitting(cHost1, cHost2, cBranch);
                                            connectedCount++;
                                        }
                                        catch
                                        {
                                            try { cHost1.ConnectTo(cHost2); cHost1.ConnectTo(cBranch); connectedCount++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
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
