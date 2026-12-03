using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit
{
    public static class PipeNetworkHelper
    {
        public static ElementId GetOrCreateColdWaterSystemTypeId(Document doc)
        {
            return GetOrCreateSystemTypeId(doc, MEPSystemClassification.DomesticColdWater, "Água Fria - Smart Hidro");
        }

        public static ElementId GetOrCreateHotWaterSystemTypeId(Document doc)
        {
            return GetOrCreateSystemTypeId(doc, MEPSystemClassification.DomesticHotWater, "Água Quente - Smart Hidro");
        }

        public static ElementId GetOrCreateSystemTypeId(Document doc, MEPSystemClassification classification, string defaultName)
        {
            if (doc == null) return ElementId.InvalidElementId;

            var sysTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(PipingSystemType))
                .Cast<PipingSystemType>()
                .ToList();

            var named = sysTypes.FirstOrDefault(s =>
                s.SystemClassification == classification &&
                s.Name.Equals(defaultName, StringComparison.OrdinalIgnoreCase));
            if (named != null) return named.Id;

            var existing = sysTypes.FirstOrDefault(s => s.SystemClassification == classification);
            if (existing != null) return existing.Id;

            try
            {
                var created = PipingSystemType.Create(doc, classification, defaultName);
                return created?.Id ?? ElementId.InvalidElementId;
            }
            catch
            {
                // nunca devolver um sistema de OUTRA classificação (tubos de água fria caindo em esgoto): quem chama trata o Invalid
                return ElementId.InvalidElementId;
            }
        }

        public static void NormalizePipesForSizing(Document doc, IEnumerable<Pipe>? targetPipes = null)
        {
            if (doc == null) return;

            var pipes = (targetPipes ?? new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_PipeCurves)
                .OfClass(typeof(Pipe))
                .Cast<Pipe>())
                .Where(p => p != null && p.IsValidObject)
                .ToList();

            if (pipes.Count == 0) return;

            ElementId cwSysId = GetOrCreateColdWaterSystemTypeId(doc);
            ElementId hwSysId = GetOrCreateHotWaterSystemTypeId(doc);
            ElementId sanSysId = GetOrCreateSystemTypeId(doc, MEPSystemClassification.Sanitary, "Esgoto Sanitário - Smart Hidro");
            ElementId ventSysId = GetOrCreateSystemTypeId(doc, MEPSystemClassification.Vent, "Ventilação Sanitária - Smart Hidro");

            foreach (var pipe in pipes)
            {
                try
                {
                    var sysParam = pipe.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
                    if (sysParam == null || sysParam.IsReadOnly) continue;

                    string cmt = SmartHidroStorage.LerIdentidade(pipe);

                    ElementId currentId = sysParam.AsElementId();
                    var currentSys = doc.GetElement(currentId) as PipingSystemType;
                    if (currentSys == null ||
                        currentSys.SystemClassification == MEPSystemClassification.OtherPipe ||
                        currentSys.SystemClassification == MEPSystemClassification.UndefinedSystemClassification)
                    {
                        ElementId targetId = cwSysId;
                        if (cmt.Contains("AQ |")) targetId = hwSysId;
                        else if (cmt.Contains("VENT |")) targetId = ventSysId;
                        else if (cmt.Contains("ESG |") || cmt.Contains("AP |") || cmt.Contains("UHC=")) targetId = sanSysId;

                        if (targetId != ElementId.InvalidElementId)
                            sysParam.Set(targetId);
                    }
                }
                catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }
        }

        public static List<Element> GetAllPlumbingFixtures(Document doc)
        {
            var results = new List<Element>();
            if (doc == null) return results;

            results.AddRange(new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                .ToList());

            foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc != null)
                {
                    results.AddRange(new FilteredElementCollector(linkDoc)
                        .WhereElementIsNotElementType()
                        .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                        .ToList());
                }
            }

            return results;
        }
    
        public static int PurgePreviousBahrHidroElements(Document doc, bool purgeWater, bool purgeSanitaryAndStorm)
        {
            if (doc == null) return 0;

            bool MatchesTarget(string cmt)
            {
                if (string.IsNullOrEmpty(cmt) || !cmt.StartsWith("BahrHidro", StringComparison.OrdinalIgnoreCase))
                    return false;
                bool isSan = cmt.Contains("ESG") || cmt.Contains("VENT") || cmt.Contains("AP |");
                bool isWat = cmt.Contains("AF") || cmt.Contains("AQ");
                if (purgeWater && purgeSanitaryAndStorm) return true;
                if (purgeWater && isWat) return true;
                if (purgeSanitaryAndStorm && isSan) return true;
                return false;
            }

            // ---------------------------------------------------------------------------------
            // Auditoria C6: a versão anterior apagava QUALQUER FamilyInstance conectada aos tubos
            // marcados — inclusive bacias, lavatórios, reservatórios, bombas e aquecedores.
            // Regras atuais:
            //   1) Tubos: apenas os marcados pelo plugin (comentário "BahrHidro...").
            //   2) Conexões e acessórios: apenas OST_PipeFitting / OST_PipeAccessory que NÃO
            //      estejam ligados a nenhum tubo do usuário (tubo fora do conjunto a apagar).
            //   3) Aparelhos sanitários, equipamentos e qualquer outra categoria: NUNCA.
            // ---------------------------------------------------------------------------------
            var tubosAlvo = new HashSet<ElementId>();
            var candidatosConexao = new Dictionary<ElementId, FamilyInstance>();

            var pipes = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_PipeCurves)
                .OfClass(typeof(Pipe))
                .Cast<Pipe>()
                .ToList();

            foreach (var p in pipes)
            {
                string cmt = SmartHidroStorage.LerIdentidade(p);
                if (!MatchesTarget(cmt)) continue;

                tubosAlvo.Add(p.Id);
                var cm = p.ConnectorManager;
                if (cm == null) continue;
                foreach (Connector c in cm.Connectors)
                {
                    if (c == null || !c.IsConnected) continue;
                    foreach (Connector refC in c.AllRefs)
                    {
                        if (refC?.Owner is FamilyInstance fiRef && fiRef.Id != p.Id && EhConexaoOuAcessorio(fiRef))
                            candidatosConexao[fiRef.Id] = fiRef;
                    }
                }
            }

            // Ponto fixo: uma conexão ligada a outra conexão que será preservada também é preservada.
            bool mudou;
            do
            {
                mudou = false;
                foreach (var id in candidatosConexao.Keys.ToList())
                {
                    if (!TodasLigacoesSaoRemoviveis(candidatosConexao[id], tubosAlvo, candidatosConexao))
                    {
                        candidatosConexao.Remove(id);
                        mudou = true;
                    }
                }
            } while (mudou);

            var toDelete = new HashSet<ElementId>(tubosAlvo);
            toDelete.UnionWith(candidatosConexao.Keys);

            if (toDelete.Count == 0) return 0;
            try
            {
                doc.Delete(toDelete.ToList());
                doc.Regenerate();
                return toDelete.Count;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Smart Hidro - limpeza do traçado anterior falhou: {ex.Message}");
                return 0; // antes retornava a contagem mesmo sem apagar nada
            }
        }

        private static bool EhConexaoOuAcessorio(Element e)
        {
            long cat = e.Category?.Id.Value ?? 0;
            return cat == (long)BuiltInCategory.OST_PipeFitting || cat == (long)BuiltInCategory.OST_PipeAccessory;
        }

        /// <summary>
        /// Uma conexão/acessório só é removida se cada uma das suas ligações for:
        /// um tubo que também será apagado, outra conexão candidata, ou um aparelho/equipamento
        /// (o aparelho em si é preservado; só a peça gerada pelo plugin junto a ele sai).
        /// Se estiver ligada a qualquer tubo do usuário, é preservada.
        /// </summary>
        private static bool TodasLigacoesSaoRemoviveis(
            FamilyInstance fi,
            HashSet<ElementId> tubosAlvo,
            Dictionary<ElementId, FamilyInstance> candidatos)
        {
            var conectores = fi.MEPModel?.ConnectorManager?.Connectors;
            if (conectores == null) return false;

            bool ligadoAoPlugin = false;
            foreach (Connector c in conectores)
            {
                if (c == null || !c.IsConnected) continue;
                foreach (Connector refC in c.AllRefs)
                {
                    Element? dono = refC?.Owner;
                    if (dono == null || dono.Id == fi.Id) continue;
                    if (dono is MEPSystem) continue; // referência lógica de sistema, não física

                    if (dono is Pipe)
                    {
                        if (!tubosAlvo.Contains(dono.Id)) return false; // tubo do usuário: preservar
                        ligadoAoPlugin = true;
                    }
                    else if (candidatos.ContainsKey(dono.Id))
                    {
                        // outra conexão gerada na mesma rede
                    }
                    else if (dono is MEPCurve)
                    {
                        return false; // outro tipo de curva MEP do usuário
                    }
                    // aparelhos e equipamentos: permitidos como vizinhos, mas nunca apagados
                }
            }
            return ligadoAoPlugin;
        }

        public static List<XYZ> GetExistingVerticalStackLocations(Document doc)
        {
            var points = new List<XYZ>();
            if (doc == null) return points;

            foreach (var p in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PipeCurves).OfClass(typeof(Pipe)).Cast<Pipe>())
            {
                if (p.Location is not LocationCurve lc || lc.Curve is not Line line) continue;
                XYZ a = line.GetEndPoint(0);
                XYZ b = line.GetEndPoint(1);
                if (Math.Abs(a.X - b.X) < 0.03 && Math.Abs(a.Y - b.Y) < 0.03 && Math.Abs(a.Z - b.Z) > 1.0)
                    points.Add(new XYZ(a.X, a.Y, (a.Z + b.Z) * 0.5));
            }
            return points;
        }
}
}
