using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Hydraulic.Network;

namespace BahrHidro.Revit
{
    public class RevitNetworkExtractionResult
    {
        public HydraulicNetwork Network { get; } = new HydraulicNetwork("Rede BIM Revit");
        public Dictionary<Guid, List<Pipe>> PipesBySegmentId { get; } = new();
        public Dictionary<Guid, double> OriginalDiametersMmBySegmentId { get; } = new();
        /// <summary>ElementId do tubo → "Tubo NN" (Marca). Preenchido pela nomeação topológica da extração.</summary>
        public Dictionary<long, string> NomesPorTubo { get; } = new();
        public Dictionary<Guid, List<long>> PipeIdsBySegmentId { get; } = new();
        public Dictionary<Guid, string> SistemaBySegmentId { get; } = new();
        public string DetectionSummary { get; set; } = "";
        public List<string> SubNetworkOptions { get; set; } = new();
        public int SelectedSubNetworkIndex { get; set; }
        public bool IsStreetFeedNetwork { get; set; }
        public double SuggestedInletPressureMca { get; set; }
    }

    public static class RevitNetworkExtractor
    {
        private const int MaxElementsLimit = 2500;

                public static BahrHidro.UI.RevitReservoirScanResult ScanReservoirsInDocument(Document doc)
        {
            var found = new List<BahrHidro.UI.RevitReservoirElementInfo>();
            var instances = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>();

            foreach (var fi in instances)
            {
                string fullName = RemoverAcentos($"{fi.Symbol?.FamilyName} {fi.Name}").ToLowerInvariant();
                if (!(fullName.Contains("reservat") || fullName.Contains("caixa d") ||
                      fullName.Contains("caixa_d") || fullName.Contains("caixad") ||
                      fullName.Contains("tank") || fullName.Contains("cisterna")))
                    continue;

                var conns = GetConnectors(fi);
                double elevM = conns != null && !conns.IsEmpty
                    ? GetElevationMeters(fi, conns)
                    : (fi.Location is LocationPoint lp
                        ? UnitUtils.ConvertFromInternalUnits(lp.Point.Z, UnitTypeId.Meters)
                        : 0.0);

                double modeledLiters = TryExtractTankVolumeLiters(fi, fullName);
                bool isCistern = fullName.Contains("cisterna") || fullName.Contains("inferior") || elevM < 1.0;

                found.Add(new BahrHidro.UI.RevitReservoirElementInfo(
                    fi.Id.Value,
                    $"{fi.Symbol?.FamilyName ?? "Reservatório"} ({fi.Name})",
                    Math.Round(elevM, 2),
                    Math.Round(modeledLiters, 0),
                    isCistern));
            }

            // Verifica se há tubos de entrada pela rua (cota baixa < 1.50m)
            var allPipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .Where(IsColdWaterPipe)
                .ToList();

            bool hasStreetPipe = false;
            double lowestStreetZ = 0.0;
            foreach (var p in allPipes)
            {
                var c = GetConnectors(p);
                if (c == null) continue;
                double z = GetElevationMeters(p, c);
                if (z <= 1.50)
                {
                    if (!hasStreetPipe || z < lowestStreetZ)
                        lowestStreetZ = z;
                    hasStreetPipe = true;
                }
            }

            string summary;
            if (found.Count == 0)
            {
                summary = "Nenhum reservatório 3D encontrado no modelo (será usado o dimensionamento normativo manual/ambientes).";
            }
            else
            {
                var parts = found.Select(r =>
                    $"• {r.Name}: Cota Z = {r.ElevationMeters:F2} m" +
                    (r.ModeledVolumeLiters > 0 ? $" | Volume modelado = {r.ModeledVolumeLiters:F0} L" : " | Volume não paramétrico"));
                summary = $"Reservatório(s) detectado(s) no Revit 3D ({found.Count}):\n" + string.Join("\n", parts);
                if (hasStreetPipe)
                    summary += $"\n• Tubulação de alimentação vinda da rua detectada na cota {lowestStreetZ:F2} m.";
            }

            return new BahrHidro.UI.RevitReservoirScanResult(found, hasStreetPipe, Math.Round(lowestStreetZ, 2), summary);
        }

        private static double TryExtractTankVolumeLiters(FamilyInstance fi, string normalizedName)
        {
            string[] paramNames = { "Volume", "Capacidade", "Capacity", "Litros", "Liters", "Vol" };
            foreach (string pName in paramNames)
            {
                Parameter? p = fi.LookupParameter(pName) ?? fi.Symbol?.LookupParameter(pName);
                if (p != null && p.HasValue && p.StorageType == StorageType.Double)
                {
                    double val = p.AsDouble();
                    if (val > 0)
                    {
                        // Se estiver em m³ (padrão Revit Volume), converte para litros
                        if (val < 50.0) return val * 1000.0;
                        return val;
                    }
                }
            }

            // Tenta extrair do nome da família/tipo (ex: "1000L", "500 L", "1500 litros")
            var m = System.Text.RegularExpressions.Regex.Match(normalizedName, @"(\d{3,5})\s*(l|litros)?\b");
            if (m.Success && double.TryParse(m.Groups[1].Value, out double parsed) && parsed >= 100 && parsed <= 100000)
                return parsed;

            return 0.0;
        }

        public static RevitNetworkExtractionResult ExtractAutomaticFromDocument(Document doc, int subNetworkIndex = -1, double streetPressureMca = 15.0)
        {
            _familiasSemK.Clear();
            var allPipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .ToList();

            if (allPipes.Count == 0)
                throw new InvalidOperationException("Nenhuma tubulação (Pipe) foi encontrada no modelo 3D aberto.");

            // Filtra preferencialmente tubos de Água Fria (DomesticColdWater)
            var coldWaterPipes = allPipes.Where(IsColdWaterPipe).ToList();
            var targetPipes = coldWaterPipes.Count > 0 ? coldWaterPipes : allPipes;

            // Agrupa tubos em sub-redes conectadas (componentes conexos)
            var visitedPipeIds = new HashSet<long>();
            var components = new List<List<Element>>();

            foreach (Pipe seedPipe in targetPipes)
            {
                if (visitedPipeIds.Contains(seedPipe.Id.Value))
                    continue;

                var compElements = CollectConnectedComponent(seedPipe, visitedPipeIds);
                if (compElements.Count > 0)
                    components.Add(compElements);
            }

            if (components.Count == 0)
                throw new InvalidOperationException("Não foi possível identificar conexões hidráulicas válidas nas tubulações do modelo.");

            // Ordena componentes por relevância (quantidade de tubos) e gera rótulos legíveis
            var orderedComponents = components
                .OrderByDescending(c => c.OfType<Pipe>().Count())
                .ThenByDescending(c => c.Count)
                .ToList();

            var subOptions = new List<string>();
            int defaultDistributionIdx = 0;

            for (int i = 0; i < orderedComponents.Count; i++)
            {
                var comp = orderedComponents[i];
                int pCount = comp.OfType<Pipe>().Count();
                int fixCount = comp.OfType<FamilyInstance>().Count(fi => fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures);
                bool hasTank = comp.OfType<FamilyInstance>().Any(IsReservoirFamily);
                bool isStreet = IsStreetFeedComponent(comp);

                string label = isStreet
                    ? $"Sub-rede {i + 1}: Alimentação da Rua → Reservatório ({pCount} tubos)"
                    : hasTank
                        ? $"Sub-rede {i + 1}: Distribuição Principal c/ Reservatório ({pCount} tubos, {fixCount} pts)"
                        : $"Sub-rede {i + 1}: Ramal / Trecho ({pCount} tubos, {fixCount} pts)";

                subOptions.Add(label);
                if (!isStreet && hasTank && defaultDistributionIdx == 0)
                    defaultDistributionIdx = i;
            }

            int chosenIdx = (subNetworkIndex >= 0 && subNetworkIndex < orderedComponents.Count)
                ? subNetworkIndex
                : defaultDistributionIdx;

            var mainComponent = orderedComponents[chosenIdx];
            bool isStreetFeed = IsStreetFeedComponent(mainComponent);

            Element startElement = isStreetFeed
                ? FindStreetInletSource(mainComponent)
                : FindBestSupplySource(mainComponent);

            var result = ExtractFromStartElementInternal(doc, startElement, mainComponent, isStreetFeed, streetPressureMca);
            result.SubNetworkOptions = subOptions;
            result.SelectedSubNetworkIndex = chosenIdx;
            result.IsStreetFeedNetwork = isStreetFeed;
            result.SuggestedInletPressureMca = isStreetFeed ? streetPressureMca : 0.0;

            AtribuirNomesTubo(result);
            int totalPipesCount = result.PipesBySegmentId.Values.Sum(list => list.Count);
            int totalFixtures = result.Network.Nodes.Count(n => n.Type == HydraulicNodeType.ConsumptionPoint);
            double totalWeight = result.Network.Nodes.Sum(n => n.RelativeWeight);

            result.DetectionSummary =
                $"Detecção Automática 3D: {totalPipesCount} tubo(s) agrupados em {result.Network.Segments.Count} trecho(s), " +
                $"{totalFixtures} ponto(s) de consumo (ΣP = {totalWeight:F2})" +
                (components.Count > 1 ? $" | Sub-rede principal selecionada ({components.Count} redes detectadas no modelo)." : ".");

            return result;
        }

        public static RevitNetworkExtractionResult ExtractFromStartElement(Document doc, Element startElement)
        {
            _familiasSemK.Clear();
            var result = ExtractFromStartElementInternal(doc, startElement, allowedElements: null);
            AtribuirNomesTubo(result);
            int totalPipesCount = result.PipesBySegmentId.Values.Sum(list => list.Count);
            int totalFixtures = result.Network.Nodes.Count(n => n.Type == HydraulicNodeType.ConsumptionPoint);
            double totalWeight = result.Network.Nodes.Sum(n => n.RelativeWeight);

            result.DetectionSummary =
                $"Leitura a partir de '{startElement.Name}': {totalPipesCount} tubo(s) em {result.Network.Segments.Count} trecho(s), " +
                $"{totalFixtures} ponto(s) de consumo (ΣP = {totalWeight:F2}).";

            return result;
        }

        /// <summary>
        /// Identificação única "Tubo 01, 02, ..." em ordem topológica (reservatório → pontos). Preserva marcas já no padrão.
        /// Renomeia os trechos da rede com o mesmo rótulo; a gravação na Marca do Revit é feita pela ponte, em transação.
        /// </summary>
        private static void AtribuirNomesTubo(RevitNetworkExtractionResult result)
        {
            var marcas = result.PipesBySegmentId.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<string?>)kv.Value.Select(p => NomeacaoTubosRevit.LerMarca(p)).ToList());
            var nomes = NomesTubo.Atribuir(result.Network, marcas);
            NomesTubo.AplicarRotulos(result.Network, nomes.RotuloDoSegmento);

            result.NomesPorTubo.Clear();
            foreach (var (segId, pipes) in result.PipesBySegmentId)
            {
                var lista = nomes.PorSegmento.TryGetValue(segId, out var l) ? l : Array.Empty<string>();
                for (int i = 0; i < pipes.Count && i < lista.Count; i++)
                    result.NomesPorTubo[pipes[i].Id.Value] = lista[i];
                result.PipeIdsBySegmentId[segId] = pipes.Select(p => p.Id.Value).ToList();
                var primeiro = pipes.FirstOrDefault();
                string sist = primeiro == null ? "" :
                    (primeiro.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() ??
                     (primeiro.Document.GetElement(primeiro.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() ?? ElementId.InvalidElementId)?.Name ?? ""));
                result.SistemaBySegmentId[segId] = sist;
            }
        }

        private static bool IsColdWaterPipe(Pipe pipe)
        {
            try
            {
                string cmt = SmartHidroStorage.LerIdentidade(pipe);
                if (cmt.Contains("AQ |") || cmt.Contains("HotWater") || cmt.Contains("ESG") || cmt.Contains("Sanitary") || cmt.Contains("VENT") || cmt.Contains("AP |"))
                    return false;
                if (cmt.Contains("AF |") || cmt.Contains("ColdWater") || cmt.Contains("AF-PEX"))
                    return true;

                if (pipe.MEPSystem is PipingSystem ps)
                {
                    if (ps.SystemType == PipeSystemType.DomesticColdWater)
                        return true;
                    if (ps.SystemType == PipeSystemType.Sanitary ||
                        ps.SystemType == PipeSystemType.Vent ||
                        ps.SystemType == PipeSystemType.DomesticHotWater)
                        return false;
                }

                // Auditoria C8: Contains("af") aceitava "Esgoto - Shaft" como água fria.
                // Agora: classificação MEP do tipo de sistema e, só então, nome por palavras inteiras.
                return RevitSystemResolver.Resolver(pipe) == BahrHidro.Core.Classification.DisciplinaHidraulica.AguaFria;
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

            return false;
        }

        private static List<Element> CollectConnectedComponent(Element seed, HashSet<long> globalVisitedPipes)
        {
            var component = new List<Element>();
            var visitedLocal = new HashSet<long>();
            var queue = new Queue<Element>();

            queue.Enqueue(seed);
            visitedLocal.Add(seed.Id.Value);

            while (queue.Count > 0 && component.Count < MaxElementsLimit)
            {
                Element current = queue.Dequeue();
                component.Add(current);
                if (current is Pipe)
                    globalVisitedPipes.Add(current.Id.Value);

                ConnectorSet? conns = GetConnectors(current);
                if (conns == null) continue;

                foreach (Connector c in conns)
                {
                    if (!IsValidPipingConnector(c)) continue;
                    foreach (Connector refConn in c.AllRefs)
                    {
                        if (!IsValidPipingConnector(refConn)) continue;
                        Element neighbor = refConn.Owner;
                        if (neighbor == null || visitedLocal.Contains(neighbor.Id.Value)) continue;

                        visitedLocal.Add(neighbor.Id.Value);
                        queue.Enqueue(neighbor);
                    }
                }
            }

            return component;
        }

        private static Element FindBestSupplySource(List<Element> component)
        {
            // 1. Procura reservatório / caixa d'água / equipamento conectado
            foreach (Element elem in component)
            {
                if (elem is FamilyInstance fi)
                {
                    string fullName = RemoverAcentos($"{fi.Symbol?.FamilyName} {fi.Name}").ToLowerInvariant();
                    if (fullName.Contains("reservat") || fullName.Contains("caixa") ||
                        fullName.Contains("tank") || fullName.Contains("cisterna") ||
                        fullName.Contains("barrilete") || fullName.Contains("hidrometro") ||
                        fullName.Contains("meter"))
                    {
                        return fi;
                    }
                }
            }

            // 2. Procura extremidade aberta (ponta solta) na maior cota Z (saída da caixa d'água ou prumada)
            Element? highestOpenEnd = null;
            double highestOpenZ = double.MinValue;

            foreach (Element elem in component)
            {
                ConnectorSet? conns = GetConnectors(elem);
                if (conns == null) continue;

                int connectedCount = 0;
                int totalPipingConns = 0;
                foreach (Connector c in conns)
                {
                    if (c.Domain != Domain.DomainPiping) continue;
                    if (c.ConnectorType != ConnectorType.End && c.ConnectorType != ConnectorType.Curve && c.ConnectorType != ConnectorType.Physical)
                        continue;

                    totalPipingConns++;
                    if (IsValidPipingConnector(c))
                        connectedCount++;
                }

                if (totalPipingConns > connectedCount && connectedCount > 0)
                {
                    double z = GetElevationMeters(elem, conns);
                    if (z > highestOpenZ)
                    {
                        highestOpenZ = z;
                        highestOpenEnd = elem;
                    }
                }
            }

            if (highestOpenEnd != null)
                return highestOpenEnd;

            // 3. Fallback: elemento na cota mais elevada da rede
            return component
                .OrderByDescending(e =>
                {
                    var c = GetConnectors(e);
                    return c != null ? GetElevationMeters(e, c) : double.MinValue;
                })
                .First();
        }

        private static bool IsReservoirFamily(FamilyInstance fi)
        {
            string fullName = RemoverAcentos($"{fi.Symbol?.FamilyName} {fi.Name}").ToLowerInvariant();
            return fullName.Contains("reservat") || fullName.Contains("caixa") ||
                   fullName.Contains("tank") || fullName.Contains("cisterna");
        }

        private static bool IsStreetFeedComponent(List<Element> comp)
        {
            int fixtures = comp.OfType<FamilyInstance>().Count(fi => fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures);
            if (fixtures > 0) return false;

            bool hasTank = comp.OfType<FamilyInstance>().Any(IsReservoirFamily);
            double minZ = double.MaxValue;
            double maxZ = double.MinValue;
            foreach (var e in comp)
            {
                var c = GetConnectors(e);
                if (c == null) continue;
                double z = GetElevationMeters(e, c);
                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
            }
            return hasTank || (minZ <= 1.20 && maxZ >= 2.20);
        }

        private static Element FindStreetInletSource(List<Element> component)
        {
            foreach (Element elem in component)
            {
                if (elem is FamilyInstance fi)
                {
                    string fullName = RemoverAcentos($"{fi.Symbol?.FamilyName} {fi.Name}").ToLowerInvariant();
                    if (fullName.Contains("hidrometro") || fullName.Contains("meter") || fullName.Contains("cavalete"))
                        return fi;
                }
            }

            // Ponta mais baixa (entrada da rua)
            return component
                .OrderBy(e =>
                {
                    var c = GetConnectors(e);
                    return c != null ? GetElevationMeters(e, c) : double.MaxValue;
                })
                .First();
        }

        private static RevitNetworkExtractionResult ExtractFromStartElementInternal(
            Document doc,
            Element startElement,
            List<Element>? allowedElements,
            bool isStreetFeed = false,
            double streetPressureMca = 15.0)
        {
            var result = new RevitNetworkExtractionResult();
            ConnectorSet? startConnectors = GetConnectors(startElement);

            if (startConnectors == null || startConnectors.IsEmpty)
                throw new InvalidOperationException("O elemento inicial não possui conectores hidráulicos válidos.");

            HashSet<long>? allowedIds = allowedElements != null
                ? new HashSet<long>(allowedElements.Select(e => e.Id.Value))
                : null;

            var visitedElementIds = new HashSet<long> { startElement.Id.Value };
            double reservoirElevationM = GetElevationMeters(startElement, startConnectors);

            // C2: níveis da água lidos de parâmetros do elemento inicial (metros acima do conector de saída).
            // Dinâmica: nível MÍNIMO (pior caso); sem parâmetro, lâmina 0 (antes: +0,50 m só se o início era um tubo).
            // Estática: nível MÁXIMO; sem parâmetro, a verificação de 40 mca usa o nível mínimo e subestima a pressão.
            double cotaConectorM = reservoirElevationM;
            double? nivelMinimoM = isStreetFeed ? null : LerNivelAguaM(startElement, "BahrHidro_NivelMinimoM");
            double? nivelMaximoM = isStreetFeed ? null : LerNivelAguaM(startElement, "BahrHidro_NivelMaximoM");
            reservoirElevationM += nivelMinimoM ?? 0.0;

            if (nivelMaximoM.HasValue && nivelMaximoM.Value < (nivelMinimoM ?? 0.0))
            {
                RelatorioOperacao.RegistrarAviso("BahrHidro_NivelMaximoM menor que BahrHidro_NivelMinimoM: nível máximo ignorado.", startElement.Id);
                nivelMaximoM = null;
            }

            if (!isStreetFeed)
            {
                if (nivelMinimoM == null)
                    RelatorioOperacao.RegistrarAviso("Nível mínimo da água do reservatório não informado (parâmetro BahrHidro_NivelMinimoM, em metros acima do conector de saída): adotada lâmina 0 m, a favor da segurança para a pressão dinâmica.", startElement.Id);
                if (nivelMaximoM == null)
                    RelatorioOperacao.RegistrarAviso("Nível máximo da água do reservatório não informado (parâmetro BahrHidro_NivelMaximoM): a pressão estática (limite de 40 mca) foi verificada no nível mínimo e pode estar subestimada.", startElement.Id);
            }

            double effectiveHeadElevation = isStreetFeed
                ? reservoirElevationM + Math.Max(0, streetPressureMca)
                : reservoirElevationM;

            var reservoirNode = new HydraulicNode
            {
                Id = Guid.NewGuid(),
                Name = isStreetFeed ? $"RUA-{startElement.Id.Value} (+{streetPressureMca:F1}mca)" : (startElement is Pipe ? $"ALIM-{startElement.Id.Value}" : $"RES-{startElement.Id.Value}"),
                Type = HydraulicNodeType.Reservoir,
                ElevationMeters = Math.Round(effectiveHeadElevation, 3),
                NivelMaximoAguaElevationMeters = nivelMaximoM.HasValue ? Math.Round(cotaConectorM + nivelMaximoM.Value, 3) : null,
                DemandLitersPerSecond = 0,
                RelativeWeight = 0
            };

            result.Network.AddNode(reservoirNode);

            // Se o elemento inicial for um tubo, inclui ele mesmo no primeiro trecho
            if (startElement is Pipe initialPipe)
            {
                foreach (Connector conn in startConnectors)
                {
                    if (!IsValidPipingConnector(conn)) continue;
                    foreach (Connector refConn in conn.AllRefs)
                    {
                        if (!IsValidPipingConnector(refConn)) continue;
                        if (refConn.Owner.Id.Value == startElement.Id.Value) continue;
                        if (allowedIds != null && !allowedIds.Contains(refConn.Owner.Id.Value)) continue;

                        visitedElementIds.Remove(startElement.Id.Value);
                        TraceBranch(startElement, conn, reservoirNode.Id, result, visitedElementIds, allowedIds);
                        if (result.Network.Segments.Count > 0)
                            return result;
                    }
                }
            }

            foreach (Connector conn in startConnectors)
            {
                if (!IsValidPipingConnector(conn)) continue;

                foreach (Connector refConn in conn.AllRefs)
                {
                    if (!IsValidPipingConnector(refConn)) continue;
                    long ownerId = refConn.Owner.Id.Value;
                    if (ownerId == startElement.Id.Value || visitedElementIds.Contains(ownerId))
                        continue;
                    if (allowedIds != null && !allowedIds.Contains(ownerId))
                        continue;

                    TraceBranch(
                        refConn.Owner,
                        refConn,
                        reservoirNode.Id,
                        result,
                        visitedElementIds,
                        allowedIds);
                }
            }

            if (result.Network.Segments.Count == 0)
                throw new InvalidOperationException("Nenhum trecho conectado foi encontrado a partir da origem detectada.");

            return result;
        }

        private static void TraceBranch(
            Element currentElement,
            Connector entryConnector,
            Guid upstreamNodeId,
            RevitNetworkExtractionResult result,
            HashSet<long> visitedIds,
            HashSet<long>? allowedIds,
            double kInicial = 0.0)
        {
            double accumulatedLengthM = 0;
            double accumulatedK = kInicial; // perda do tê de origem (passagem direta ou saída lateral)
            var segmentPipes = new List<Pipe>();

            Element? element = currentElement;
            Connector? entry = entryConnector;

            while (element != null && entry != null)
            {
                if (visitedIds.Count >= MaxElementsLimit)
                    break;

                visitedIds.Add(element.Id.Value);
                ConnectorSet? connectors = GetConnectors(element);
                if (connectors == null) break;

                var outgoingConnectors = new List<Connector>();
                foreach (Connector c in connectors)
                {
                    if (c.Id == entry.Id || !IsValidPipingConnector(c)) continue;

                    foreach (Connector refConn in c.AllRefs)
                    {
                        if (!IsValidPipingConnector(refConn)) continue;
                        long neighborId = refConn.Owner.Id.Value;
                        if (neighborId != element.Id.Value && !visitedIds.Contains(neighborId))
                        {
                            if (allowedIds == null || allowedIds.Contains(neighborId))
                            {
                                outgoingConnectors.Add(c);
                                break;
                            }
                        }
                    }
                }

                if (element is Pipe pipe)
                {
                    segmentPipes.Add(pipe);
                    Parameter? lengthParam = pipe.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                    if (lengthParam != null && lengthParam.HasValue)
                    {
                        accumulatedLengthM += UnitUtils.ConvertFromInternalUnits(lengthParam.AsDouble(), UnitTypeId.Meters);
                    }

                    if (outgoingConnectors.Count >= 2)
                    {
                        var tapNode = new HydraulicNode
                        {
                            Id = Guid.NewGuid(),
                            Name = $"DER-{pipe.Id.Value}",
                            Type = HydraulicNodeType.Junction,
                            ElevationMeters = Math.Round(GetElevationMeters(pipe, connectors), 3),
                            DemandLitersPerSecond = 0,
                            RelativeWeight = 0
                        };

                        result.Network.AddNode(tapNode);
                        RegisterSegment(result, upstreamNodeId, tapNode.Id, accumulatedLengthM, accumulatedK, segmentPipes);
                        TraceMultipleBranches(pipe.Id.Value, outgoingConnectors, tapNode.Id, result, visitedIds, allowedIds);
                        return;
                    }
                }
                else if (element is FamilyInstance fi)
                {
                    bool isTankTarget = IsReservoirFamily(fi);
                    bool isFixture = isTankTarget || (fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures);

                    if (outgoingConnectors.Count == 0 || isFixture)
                    {
                        double peso = isTankTarget ? 1.0 : ReadFixtureWeight(fi);
                        var consumptionNode = new HydraulicNode
                        {
                            Id = Guid.NewGuid(),
                            // C1: o nome leva a família do aparelho; PressaoMinimaAparelho.Mca classifica o ponto por ele.
                            Name = $"{fi.Symbol?.FamilyName} {fi.Name} PC-{fi.Id.Value}".Trim(),
                            Type = HydraulicNodeType.ConsumptionPoint,
                            // C3: cota do conector de água por onde o tubo chegou (não o primeiro conector qualquer).
                            ElevationMeters = Math.Round(ElevacaoDoPontoMetros(fi, connectors, entry), 3),
                            DemandLitersPerSecond = 0,
                            RelativeWeight = peso
                        };

                        result.Network.AddNode(consumptionNode);
                        RegisterSegment(result, upstreamNodeId, consumptionNode.Id, accumulatedLengthM, accumulatedK, segmentPipes);

                        if (outgoingConnectors.Count > 0)
                            TraceMultipleBranches(fi.Id.Value, outgoingConnectors, consumptionNode.Id, result, visitedIds, allowedIds);
                        return;
                    }

                    if (outgoingConnectors.Count >= 2)
                    {
                        var junctionNode = new HydraulicNode
                        {
                            Id = Guid.NewGuid(),
                            Name = $"NO-{fi.Id.Value}",
                            Type = HydraulicNodeType.Junction,
                            ElevationMeters = Math.Round(GetElevationMeters(fi, connectors), 3),
                            DemandLitersPerSecond = 0,
                            RelativeWeight = 0
                        };

                        result.Network.AddNode(junctionNode);
                        RegisterSegment(result, upstreamNodeId, junctionNode.Id, accumulatedLengthM, accumulatedK, segmentPipes);
                        TraceMultipleBranches(fi.Id.Value, outgoingConnectors, junctionNode.Id, result, visitedIds, allowedIds, entry);
                        return;
                    }

                    accumulatedK += EstimateFittingK(fi);
                }

                if (outgoingConnectors.Count == 1)
                {
                    Connector? nextEntry = null;
                    foreach (Connector refConn in outgoingConnectors[0].AllRefs)
                    {
                        if (!IsValidPipingConnector(refConn)) continue;
                        long neighborId = refConn.Owner.Id.Value;
                        if (neighborId != element.Id.Value && !visitedIds.Contains(neighborId))
                        {
                            if (allowedIds == null || allowedIds.Contains(neighborId))
                            {
                                nextEntry = refConn;
                                break;
                            }
                        }
                    }

                    if (nextEntry == null) break;
                    element = nextEntry.Owner;
                    entry = nextEntry;
                }
                else
                {
                    var pointInfo = ReadPointMetadataFromElement(element);
                    var openEndNode = new HydraulicNode
                    {
                        Id = Guid.NewGuid(),
                        Name = pointInfo.Label ?? $"PC-{element.Id.Value}",
                        Type = HydraulicNodeType.ConsumptionPoint,
                        ElevationMeters = Math.Round(ElevacaoDoPontoMetros(element, connectors, entry), 3),
                        DemandLitersPerSecond = 0,
                        RelativeWeight = pointInfo.Weight
                    };

                    result.Network.AddNode(openEndNode);
                    RegisterSegment(result, upstreamNodeId, openEndNode.Id, accumulatedLengthM, accumulatedK, segmentPipes);
                    break;
                }
            }
        }

        private static void TraceMultipleBranches(
            long ownerId,
            List<Connector> outgoingConnectors,
            Guid junctionNodeId,
            RevitNetworkExtractionResult result,
            HashSet<long> visitedIds,
            HashSet<long>? allowedIds,
            Connector? entradaDoTe = null)
        {
            foreach (Connector outConn in outgoingConnectors)
            {
                // Auditoria E4: a perda localizada do tê era ignorada nas derivações. Passagem direta quando a saída
                // é colinear com a entrada (direções opostas), saída lateral nos demais casos (FittingCatalog).
                double kTe = KDoTe(entradaDoTe, outConn);
                foreach (Connector nextRef in outConn.AllRefs)
                {
                    if (!IsValidPipingConnector(nextRef)) continue;
                    long neighborId = nextRef.Owner.Id.Value;
                    if (neighborId != ownerId && !visitedIds.Contains(neighborId))
                    {
                        if (allowedIds == null || allowedIds.Contains(neighborId))
                        {
                            TraceBranch(nextRef.Owner, nextRef, junctionNodeId, result, visitedIds, allowedIds, kTe);
                        }
                    }
                }
            }
        }

        private static bool IsValidPipingConnector(Connector conn)
        {
            if (conn == null) return false;

            if (conn.ConnectorType != ConnectorType.End &&
                conn.ConnectorType != ConnectorType.Curve &&
                conn.ConnectorType != ConnectorType.Physical)
                return false;

            if (conn.Domain != Domain.DomainPiping) return false;

            return conn.IsConnected;
        }

        private static void RegisterSegment(
            RevitNetworkExtractionResult result,
            Guid startNodeId,
            Guid endNodeId,
            double lengthMeters,
            double totalK,
            List<Pipe> pipes)
        {
            if (startNodeId == endNodeId) return;

            var segmentId = Guid.NewGuid();
            var segment = new HydraulicPipeSegment
            {
                Id = segmentId,
                Name = $"T-{result.Network.Segments.Count + 1}",
                StartNodeId = startNodeId,
                EndNodeId = endNodeId,
                LengthMeters = Math.Max(0.10, Math.Round(lengthMeters, 3)),
                InternalDiameterMm = null,
                AbsoluteRoughnessMm = RugosidadePorMaterial(pipes),
                TotalLossCoefficientK = Math.Round(totalK, 2)
            };

            double originalDiameterMm = 0;
            if (pipes.Count > 0)
            {
                var diametros = new List<double>();
                foreach (var p in pipes)
                {
                    try
                    {
                        // O dimensionamento usa o diâmetro INTERNO (catálogo do fabricante); o parâmetro "Diâmetro" do Revit é o NOMINAL.
                        // Comparar nominal com interno marcava todo trecho como "alterado". Prefere o interno e cai para o nominal só se faltar.
                        Parameter? dParam = p.get_Parameter(BuiltInParameter.RBS_PIPE_INNER_DIAM_PARAM);
                        if (dParam == null || !dParam.HasValue || dParam.AsDouble() <= 0) dParam = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                        if (dParam != null && dParam.HasValue)
                        {
                            diametros.Add(UnitUtils.ConvertFromInternalUnits(dParam.AsDouble(), UnitTypeId.Millimeters));
                        }
                    }
                    catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }
                if (diametros.Count > 0)
                    originalDiameterMm = Math.Round(diametros.Average(), 2);
            }

            result.Network.AddSegment(segment);
            result.PipesBySegmentId[segmentId] = new List<Pipe>(pipes);
            result.OriginalDiametersMmBySegmentId[segmentId] = originalDiameterMm;
        }

        private static double RugosidadePorMaterial(List<Pipe> pipes)
        {
            try
            {
                var p = pipes.FirstOrDefault();
                if (p == null) return BahrHidro.Core.Hydraulic.RugosidadeMaterial.PadraoMm;
                return BahrHidro.Core.Hydraulic.RugosidadeMaterial.Mm(p.PipeType?.Name, p.PipeSegment?.Name);
            }
            catch (System.Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "Material do tubo não lido: rugosidade padrão adotada");
                return BahrHidro.Core.Hydraulic.RugosidadeMaterial.PadraoMm;
            }
        }

        private static ConnectorSet? GetConnectors(Element element)
        {
            try
            {
                if (element is MEPCurve curve) return curve.ConnectorManager?.Connectors;
                if (element is FamilyInstance fi) return fi.MEPModel?.ConnectorManager?.Connectors;
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            return null;
        }

        /// <summary>
        /// Cota (m) do ponto de uso. Aparelho: conector por onde o tubo chegou (o de água). Ponta livre de tubo: o conector
        /// oposto ao de entrada. Sem conector de entrada, cai no primeiro conector (comportamento anterior).
        /// </summary>
        /// <summary>Lê um nível de água (m acima do conector) de parâmetro do elemento ou do tipo; nulo se ausente/inválido.</summary>
        private static double? LerNivelAguaM(Element elemento, string nomeParametro)
        {
            try
            {
                Parameter? p = elemento.LookupParameter(nomeParametro) ?? (elemento as FamilyInstance)?.Symbol?.LookupParameter(nomeParametro);
                if (p == null || !p.HasValue || p.StorageType != StorageType.Double) return null;
                double v = p.AsDouble();
                if (p.Definition.GetDataType() == SpecTypeId.Length)
                    v = UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.Meters);
                return double.IsFinite(v) && v >= 0 ? v : null;
            }
            catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, $"Parâmetro {nomeParametro} não lido"); return null; }
        }

        private static double ElevacaoDoPontoMetros(Element element, ConnectorSet connectors, Connector? entrada)
        {
            if (entrada == null) return GetElevationMeters(element, connectors);
            if (element is FamilyInstance)
                return UnitUtils.ConvertFromInternalUnits(entrada.Origin.Z, UnitTypeId.Meters);

            foreach (Connector c in connectors)
            {
                if (c.Id == entrada.Id) continue;
                if ((c.ConnectorType == ConnectorType.End ||
                     c.ConnectorType == ConnectorType.Curve ||
                     c.ConnectorType == ConnectorType.Physical) &&
                    c.Domain == Domain.DomainPiping)
                    return UnitUtils.ConvertFromInternalUnits(c.Origin.Z, UnitTypeId.Meters);
            }
            return UnitUtils.ConvertFromInternalUnits(entrada.Origin.Z, UnitTypeId.Meters);
        }

        private static double GetElevationMeters(Element element, ConnectorSet connectors)
        {
            foreach (Connector c in connectors)
            {
                if ((c.ConnectorType == ConnectorType.End ||
                     c.ConnectorType == ConnectorType.Curve ||
                     c.ConnectorType == ConnectorType.Physical) &&
                    c.Domain == Domain.DomainPiping)
                {
                    return UnitUtils.ConvertFromInternalUnits(c.Origin.Z, UnitTypeId.Meters);
                }
            }

            BoundingBoxXYZ? bb = element.get_BoundingBox(null);
            if (bb != null)
                return UnitUtils.ConvertFromInternalUnits((bb.Min.Z + bb.Max.Z) / 2.0, UnitTypeId.Meters);

            return 0;
        }

        // Tabela automática de Pesos Relativos conforme ABNT NBR 5626
        private static double ReadFixtureWeight(FamilyInstance fi)
        {
            try
            {
                Parameter? weightParam = fi.LookupParameter("BahrHidro_Peso") ?? fi.LookupParameter("Peso");
                if (weightParam != null && weightParam.StorageType == StorageType.Double && weightParam.AsDouble() > 0)
                    return weightParam.AsDouble();
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

            // Auditoria E4: catálogo único (antes "tub"/"hidro" viravam banheira e o padrão 0,4 era silencioso).
            var ap = BahrHidro.Core.Hydraulic.Network.CatalogoAparelhosAguaFria.Classificar($"{fi.Symbol?.FamilyName} {fi.Name}");
            if (ap != null && ap.PesoRelativo > 0) return ap.PesoRelativo;

            RelatorioOperacao.RegistrarAviso($"Aparelho '{fi.Symbol?.FamilyName} {fi.Name}' não identificado: adotado peso 0,4. Informe o parâmetro BahrHidro_Peso na família.", fi.Id);
            return 0.4;
        }

        // Estimativa automática de coeficiente K conforme ABNT NBR 5626
        private static double KDoTe(Connector? entrada, Connector saida)
        {
            double direta = BahrHidro.Core.Hydraulic.FittingCatalog.ObterK("Tê (Passagem Direta)", 0.9);
            double lateral = BahrHidro.Core.Hydraulic.FittingCatalog.ObterK("Tê (Saída Lateral)", 1.3);
            if (entrada == null) return lateral; // sem referência: a favor da segurança
            try
            {
                double dot = entrada.CoordinateSystem.BasisZ.DotProduct(saida.CoordinateSystem.BasisZ);
                return dot < -0.9 ? direta : lateral;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return lateral;
            }
        }

        // Coeficiente K pelo nome da peça. Auditoria E4: "te" era testado antes de "retencao" (válvula de
        // retenção recebia 0,9 em vez de 2,5) e o joelho tinha K = 0,9 aqui e 1,2 no FittingCatalog.
        // Agora os valores vêm do FittingCatalog e a ordem testa as peças específicas primeiro, por palavras.
        private static readonly HashSet<string> _familiasSemK = new(StringComparer.OrdinalIgnoreCase);

        private static double EstimateFittingK(FamilyInstance fi)
        {
            var p = BahrHidro.Core.Classification.SistemaHidraulicoClassifier.Tokenizar($"{fi.Symbol?.FamilyName} {fi.Name}");
            bool Tem(params string[] x) => p.Any(w => x.Any(w.StartsWith));
            bool Palavra(params string[] x) => p.Any(w => x.Contains(w));
            double K(string nome, double padrao) => BahrHidro.Core.Hydraulic.FittingCatalog.ObterK(nome, padrao);

            if (Tem("retencao", "check")) return K("Válvula de Retenção", 2.5);
            if (Tem("pressao", "globo", "globe")) return K("Registro de Pressão", 10.0);
            if (Tem("esfera", "ball")) return K("Registro de Esfera", 0.1);
            if (Tem("gaveta", "gate")) return K("Registro de Gaveta", 0.2);
            if (Palavra("45")) return K("Joelho 45°", 0.4);
            if (Tem("curva") && Palavra("90")) return K("Curva 90°", 0.4);
            if (Tem("joelho", "cotovelo", "elbow")) return K("Joelho 90°", 1.2);
            if (Palavra("te", "tee")) return K("Tê (Passagem Direta)", 0.9);
            if (Tem("reducao", "bucha", "reducer")) return K("Redução", 0.3);

            // Peça fora do catálogo de K: antes entrava 0,5 em silêncio. Agora aparece no relatório, uma vez por família.
            string familia = $"{fi.Symbol?.FamilyName} {fi.Name}".Trim();
            if (_familiasSemK.Add(familia))
                RelatorioOperacao.RegistrarAviso($"Peça '{familia}' sem coeficiente K conhecido: adotado K = 0,5 na perda localizada. Nomeie a família (joelho, tê, registro...) ou ajuste o K no trecho.", fi.Id);
            return 0.5;
        }

        private static string RemoverAcentos(string texto)
        {
            var normalized = texto.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
    
        private static (string? Label, double Weight) ReadPointMetadataFromElement(Element element)
        {
            try
            {
                Parameter? commentParam = element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                string comment = commentParam?.AsString() ?? "";
                if (comment.StartsWith("BahrHidro|", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = comment.Split('|');
                    if (parts.Length >= 3 &&
                        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) &&
                        w > 0)
                    {
                        return (parts[1], w);
                    }
                }
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            return (null, 0.4);
        }

}
}
