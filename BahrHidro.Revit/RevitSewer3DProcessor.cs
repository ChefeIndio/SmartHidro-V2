using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.UI;
using BahrHidro.Core.Hydraulic.Sewer;

namespace BahrHidro.Revit
{
    public static class RevitSewer3DProcessor
    {
        private enum SewerSegmentRole
        {
            Branch,
            VerticalStack,
            SubCollector,
            Vent
        }

        private sealed class PipeNodeInfo
        {
            public Pipe Pipe { get; init; } = null!;
            public long Id => Pipe.Id.Value;
            public SewerSegmentRole Role { get; set; }
            public double MinZ { get; set; }
            public double MaxZ { get; set; }
            public double MidX { get; set; }
            public double MidY { get; set; }
            public double LengthMeters { get; set; }
            public int DirectUhc { get; set; }
            public int DirectMinDnMm { get; set; }
            public bool HasWaterCloset { get; set; }
            public int AccumulatedUhc { get; set; }
            public int RequiredDnMm { get; set; }
            public double RequiredSlopePercent { get; set; }
            public string TagLabel { get; set; } = "";
        }

        public static (Sewer3DCalculationResult Result, Dictionary<string, int> FixtureCounts) CalculateAndApplySewer3D(Document doc)
        {
            var allPipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .Where(IsSanitaryOrVentPipe)
                .ToList();

            if (allPipes.Count == 0)
                throw new InvalidOperationException("Nenhuma tubulação de Esgoto Sanitário ou Ventilação foi encontrada no modelo 3D.");

            var nodesById = new Dictionary<long, PipeNodeInfo>();
            var fixtureCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in allPipes)
            {
                var (p1, p2) = GetPipeEndpointsMeters(p);
                double dz = Math.Abs(p2.Z - p1.Z);
                double dxy = Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
                double lenM = Math.Max(0.05, Math.Sqrt(dx2(p2.X - p1.X, p2.Y - p1.Y, p2.Z - p1.Z)));

                bool isVent = IsVentPipe(p);
                bool isVertical = dz >= 0.80 && dxy <= 0.45;

                var info = new PipeNodeInfo
                {
                    Pipe = p,
                    MinZ = Math.Min(p1.Z, p2.Z),
                    MaxZ = Math.Max(p1.Z, p2.Z),
                    MidX = (p1.X + p2.X) * 0.5,
                    MidY = (p1.Y + p2.Y) * 0.5,
                    LengthMeters = lenM,
                    Role = isVent
                        ? SewerSegmentRole.Vent
                        : (isVertical ? SewerSegmentRole.VerticalStack : SewerSegmentRole.Branch),
                    DirectMinDnMm = isVent ? 50 : 40
                };
                nodesById[info.Id] = info;
            }

            // Mapeia conectividade entre tubos e aparelhos sanitários
            var adj = nodesById.Keys.ToDictionary(id => id, _ => new HashSet<long>());
            var visitedFixtures = new HashSet<long>();

            foreach (var info in nodesById.Values)
            {
                TraverseConnectedElements(info.Pipe, info, nodesById, adj, visitedFixtures, fixtureCounts);
            }

            // Identifica subcoletores / coletores prediais (trechos horizontais na base das prumadas ou cota baixa)
            double globalMinZ = nodesById.Values.Min(n => n.MinZ);
            foreach (var info in nodesById.Values)
            {
                if (info.Role == SewerSegmentRole.Branch)
                {
                    bool connectsToStack = adj[info.Id].Any(nid => nodesById[nid].Role == SewerSegmentRole.VerticalStack);
                    bool isAtBase = info.MaxZ <= globalMinZ + 0.45;
                    if (connectsToStack && isAtBase)
                        info.Role = SewerSegmentRole.SubCollector;
                }
            }

            var niveisM = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .Select(l => l.Elevation * 0.3048)
                .ToList();
            var excedeuTabela = new List<string>();

            // Agrupa componentes conectados e propaga UHC de cima para baixo (montante -> jusante)
            var visitedComp = new HashSet<long>();
            var risersSummary = new List<Sewer3DRiserSummary>();
            int stackCounter = 1;
            int subCounter = 1;
            int ventCounter = 1;

            foreach (var seedId in nodesById.Keys)
            {
                if (!visitedComp.Add(seedId)) continue;

                var compIds = new List<long> { seedId };
                var q = new Queue<long>();
                q.Enqueue(seedId);
                while (q.Count > 0)
                {
                    long curr = q.Dequeue();
                    foreach (long nb in adj[curr])
                    {
                        if (visitedComp.Add(nb))
                        {
                            compIds.Add(nb);
                            q.Enqueue(nb);
                        }
                    }
                }

                // Ordena da maior cota para a menor cota (fluxo gravitacional)
                var orderedDownstream = compIds
                    .Select(id => nodesById[id])
                    .OrderByDescending(n => n.MaxZ)
                    .ThenByDescending(n => n.MinZ)
                    .ToList();

                // Inicializa acumulados
                foreach (var n in orderedDownstream)
                {
                    n.AccumulatedUhc = n.DirectUhc;
                    n.RequiredDnMm = n.DirectMinDnMm;
                }

                // Propaga carga para os vizinhos a jusante (menor ou igual cota)
                foreach (var n in orderedDownstream)
                {
                    var downstreamNeighbors = adj[n.Id]
                        .Select(id => nodesById[id])
                        .Where(nb => nb.MinZ <= n.MinZ + 0.05 && nb.Id != n.Id)
                        .OrderBy(nb => nb.MinZ)
                        .ToList();

                    if (downstreamNeighbors.Count > 0)
                    {
                        var target = downstreamNeighbors.First();
                        target.AccumulatedUhc += n.AccumulatedUhc;
                        if (n.HasWaterCloset) target.HasWaterCloset = true;
                        if (n.Role == SewerSegmentRole.VerticalStack && target.Role == SewerSegmentRole.Branch)
                            target.Role = SewerSegmentRole.SubCollector;
                    }
                }

                // Dimensiona cada trecho pela NBR 8160:1999 — fonte única Nbr8160Tabelas (auditoria C10).
                // Tabela 5 (ramais), 6 (tubos de queda), 7 (subcoletores), 8 e 2 (ventilação).
                double compMinZ = orderedDownstream.Min(x => x.MinZ);
                double compMaxZ = orderedDownstream.Max(x => x.MaxZ);
                int pavimentos = Math.Max(1, niveisM.Count(z => z >= compMinZ - 0.50 && z <= compMaxZ));
                bool compTemBacia = orderedDownstream.Any(x => x.HasWaterCloset);
                int compUhc = Math.Max(1, orderedDownstream.Where(x => x.Role != SewerSegmentRole.Vent).Select(x => x.AccumulatedUhc).DefaultIfEmpty(1).Max());
                int compDnTq = 100;

                foreach (var n in orderedDownstream.Where(x => x.Role == SewerSegmentRole.VerticalStack))
                {
                    int uhc = Math.Max(1, n.AccumulatedUhc);
                    n.RequiredDnMm = Math.Max(DimensionarComLimite(n, () => Nbr8160Tabelas.DnTuboDeQueda(uhc, pavimentos, n.HasWaterCloset), 300, excedeuTabela), n.DirectMinDnMm);
                    n.RequiredSlopePercent = 0.0;
                    n.TagLabel = $"TQ-{stackCounter++}";
                    compDnTq = Math.Max(compDnTq, n.RequiredDnMm);
                }

                foreach (var n in orderedDownstream.Where(x => x.Role != SewerSegmentRole.VerticalStack))
                {
                    int uhc = Math.Max(1, n.AccumulatedUhc);
                    if (n.Role == SewerSegmentRole.Vent)
                    {
                        // Ramal de ventilação (Tabela 8) pela carga do grupo ventilado; se for coluna vertical
                        // longa, verifica também a Tabela 2 com o DN do tubo de queda e o comprimento.
                        int uhcVentilado = Math.Max(1, adj[n.Id]
                            .Select(id => nodesById[id])
                            .Where(nb => nb.Role != SewerSegmentRole.Vent)
                            .Select(nb => nb.AccumulatedUhc)
                            .DefaultIfEmpty(compUhc)
                            .Max());
                        int dnRamal = DimensionarComLimite(n, () => Nbr8160Tabelas.DnRamalDeVentilacao(uhcVentilado, compTemBacia), 75, excedeuTabela);
                        int dnColuna = 0;
                        if (n.MaxZ - n.MinZ >= 0.80)
                            dnColuna = DimensionarComLimite(n, () => Nbr8160Tabelas.DnColunaDeVentilacao(compDnTq, compUhc, Math.Max(0.5, n.LengthMeters)), compDnTq, excedeuTabela);
                        n.RequiredDnMm = Math.Max(dnRamal, dnColuna);
                        n.AccumulatedUhc = uhcVentilado;
                        n.RequiredSlopePercent = Nbr8160Tabelas.AcliveMinimoVentilacaoPercent;
                        n.TagLabel = $"CV-{ventCounter++}";
                    }
                    else if (n.Role == SewerSegmentRole.SubCollector)
                    {
                        const double declividadeSubcoletor = 1.0;
                        int dn = DimensionarComLimite(n, () => Nbr8160Tabelas.DnSubcoletor(uhc, declividadeSubcoletor), 400, excedeuTabela);
                        n.RequiredDnMm = Math.Max(dn, n.DirectMinDnMm);
                        n.RequiredSlopePercent = Math.Max(declividadeSubcoletor, Nbr8160Tabelas.DeclividadeMinimaPercent(n.RequiredDnMm));
                        n.TagLabel = $"SUB-{subCounter++}";
                    }
                    else
                    {
                        int dnMin = Math.Max(n.DirectMinDnMm, n.HasWaterCloset ? 100 : 40);
                        int dn = uhc <= 160
                            ? Nbr8160Tabelas.DnRamalDeEsgoto(uhc, dnMin)
                            : DimensionarComLimite(n, () => Nbr8160Tabelas.DnSubcoletor(uhc, 1.0), 400, excedeuTabela);
                        n.RequiredDnMm = Math.Max(dn, dnMin);
                        n.RequiredSlopePercent = Nbr8160Tabelas.DeclividadeMinimaPercent(n.RequiredDnMm);
                        n.TagLabel = "RAMAL";
                    }
                }

                // Garante monotonicidade (não reduz diâmetro a jusante)
                foreach (var n in orderedDownstream)
                {
                    foreach (long nbId in adj[n.Id])
                    {
                        var nb = nodesById[nbId];
                        if (nb.MinZ <= n.MinZ + 0.05 && nb.Role != SewerSegmentRole.Vent && n.Role != SewerSegmentRole.Vent)
                        {
                            nb.RequiredDnMm = Math.Max(nb.RequiredDnMm, n.RequiredDnMm);
                            if (nb.Role != SewerSegmentRole.VerticalStack)
                                nb.RequiredSlopePercent = Math.Max(nb.RequiredSlopePercent, Nbr8160Tabelas.DeclividadeMinimaPercent(nb.RequiredDnMm));
                        }
                    }
                }

                foreach (var n in orderedDownstream.Where(x => x.Role != SewerSegmentRole.Branch))
                {
                    string tipoTxt = n.Role switch
                    {
                        SewerSegmentRole.VerticalStack => "Tubo de Queda",
                        SewerSegmentRole.SubCollector => "Subcoletor / Coletor",
                        SewerSegmentRole.Vent => "Coluna Ventilação",
                        _ => "Ramal"
                    };
                    risersSummary.Add(new Sewer3DRiserSummary(
                        n.TagLabel,
                        tipoTxt,
                        n.AccumulatedUhc,
                        n.RequiredDnMm,
                        n.RequiredSlopePercent,
                        Math.Round(n.LengthMeters, 2)));
                }
            }

            // Aplica os diâmetros calculados diretamente nos tubos 3D do Revit
            int pipesUpdated = 0;
            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Dimensionar Esgoto 3D (NBR 8160)"))
            {
                tx.Start();
                foreach (var info in nodesById.Values)
                {
                    double dnFeet = UnitUtils.ConvertToInternalUnits(info.RequiredDnMm, UnitTypeId.Millimeters);
                    using (SubTransaction st = new SubTransaction(doc))
                    {
                        st.Start();
                        try
                        {
                            Parameter? diaParam = info.Pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                            if (diaParam != null && !diaParam.IsReadOnly)
                            {
                                diaParam.Set(dnFeet);
                                // Auditoria C11: o caimento NÃO é mais aplicado aqui (antes: baixava a extremidade "b" de cada
                                // tubo isoladamente). Ele é planejado pelo sentido do fluxo e aplicado por junção em
                                // AplicarCaimentoPlanejado, numa transação estrita separada.
                                Parameter? cmt = info.Pipe.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                                if (cmt != null && !cmt.IsReadOnly)
                                {
                                    string slopeTxt = info.RequiredSlopePercent > 0 ? $" | i={info.RequiredSlopePercent:F1}%" : " | Vertical";
                                    // Auditoria C9: carimbo de dimensionamento como ANOTAÇÃO — a identidade original fica no storage
                                    SmartHidroStorage.GravarAnotacao(info.Pipe, $"BahrHidro NBR8160 | {info.TagLabel} | {info.AccumulatedUhc} UHC | DN {info.RequiredDnMm}{slopeTxt}");
                                }
                                st.Commit();
                                if (st.GetStatus() == TransactionStatus.Committed)
                                    pipesUpdated++;
                            }
                            else
                            {
                                st.RollBack();
                            }
                        }
                        catch
                        {
                            if (st.HasStarted()) st.RollBack();
                        }
                    }
                }
                tx.ConfirmarOuFalhar();
            }

            string resumoCaimento = AplicarCaimentoPlanejado(doc, nodesById);

            int totalUhc = Math.Max(1, nodesById.Values.Max(n => n.AccumulatedUhc));
            int mainDn = nodesById.Values.Where(n => n.Role != SewerSegmentRole.Vent).Select(n => n.RequiredDnMm).DefaultIfEmpty(100).Max();
            double mainSlope = mainDn <= 75 ? 2.0 : 1.0;

            int ventPipesCount = nodesById.Values.Count(n => n.Role == SewerSegmentRole.Vent);
            var unventedLongBranches = nodesById.Values
                .Where(n => n.Role == SewerSegmentRole.Branch && n.DirectUhc > 0)
                .Where(n =>
                {
                    double maxDistM = Nbr8160Tabelas.DistanciaMaximaDesconectorVentilacaoM(n.RequiredDnMm);
                    bool hasVentNeighbor = adj[n.Id].Any(nb => nodesById[nb].Role == SewerSegmentRole.Vent || nodesById[nb].Role == SewerSegmentRole.VerticalStack);
                    return !hasVentNeighbor && n.LengthMeters > maxDistM;
                })
                .ToList();

            string ventAuditMsg = unventedLongBranches.Count == 0
                ? $"Ventilação (NBR 8160 Tabela 5): Conforme ({ventPipesCount} trecho(s) de ventilação detectados)."
                : $"Alerta Ventilação (NBR 8160 Tabela 5): {unventedLongBranches.Count} ramal(is) excedem a distância máxima sem coluna/ramal de ventilação.";

            string summary = $"Rede Sanitária 3D dimensionada (ABNT NBR 8160): {allPipes.Count} trechos analisados, {pipesUpdated} tubos atualizados no 3D (com caimento físico) | " +
                             $"{visitedFixtures.Count} aparelhos ({totalUhc} UHC) | Coletor Principal: DN {mainDn} mm (i = {mainSlope:F1}%).\n{ventAuditMsg}" +
                             $"\n{resumoCaimento}" +
                             (excedeuTabela.Count > 0
                                 ? $"\n⚠ {excedeuTabela.Count} trecho(s) excedem as tabelas da NBR 8160 e receberam o maior DN tabelado — revisar: " + string.Join("; ", excedeuTabela.Take(5))
                                 : "");

            var result = new Sewer3DCalculationResult(
                allPipes.Count,
                pipesUpdated,
                visitedFixtures.Count,
                totalUhc,
                mainDn,
                mainSlope,
                summary,
                risersSummary.Take(25).ToList());

            return (result, fixtureCounts);
        }

        public static (VerticalRiserSchematicResult Result, ElementId ViewId) GenerateVerticalRiserSchematic(Document doc)
        {
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .WhereElementIsNotElementType()
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (levels.Count == 0)
                throw new InvalidOperationException("Nenhum nível (pavimento) encontrado no projeto do Revit.");

            var allPipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .ToList();

            // Detecta prumadas verticais (ΔZ >= 0,90 m) em todas as disciplinas
            var rawVerticals = new List<(string Disc, double X, double Y, double MinZ, double MaxZ, int DnMm)>();
            foreach (var p in allPipes)
            {
                var (p1, p2) = GetPipeEndpointsMeters(p);
                double dz = Math.Abs(p2.Z - p1.Z);
                double dxy = Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
                if (dz < 0.90 || dxy > 0.45) continue;

                string disc = ClassifyDisciplineCode(p);
                double dnMm = 25;
                Parameter? dp = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (dp != null && dp.HasValue)
                    dnMm = Math.Round(UnitUtils.ConvertFromInternalUnits(dp.AsDouble(), UnitTypeId.Millimeters));

                rawVerticals.Add((disc, (p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, Math.Min(p1.Z, p2.Z), Math.Max(p1.Z, p2.Z), (int)dnMm));
            }

            // Agrupa tubos verticais colineares (tolerância de 0,25 m em planta) em prumadas únicas
            var groupedRisers = new List<(string Name, string Disc, double MinZ, double MaxZ, List<(double ZMid, int DnMm)> Segments)>();
            var counters = new Dictionary<string, int> { ["AF"] = 1, ["AQ"] = 1, ["TQ"] = 1, ["CV"] = 1 };

            foreach (var seg in rawVerticals.OrderBy(s => s.Disc).ThenBy(s => s.X).ThenBy(s => s.Y))
            {
                _riserCoords.Clear();
// Procura prumada existente mesma disciplina e mesma coordenada XY
                int foundIdx = -1;
                for (int i = 0; i < groupedRisers.Count; i++)
                {
                    // Usa tag temporária armazenada no dicionário de coordenadas
                    if (groupedRisers[i].Disc == seg.Disc)
                    {
                        var coords = _riserCoords[groupedRisers[i].Name];
                        if (Math.Sqrt((coords.X - seg.X) * (coords.X - seg.X) + (coords.Y - seg.Y) * (coords.Y - seg.Y)) <= 0.30)
                        {
                            foundIdx = i;
                            break;
                        }
                    }
                }

                if (foundIdx >= 0)
                {
                    var cur = groupedRisers[foundIdx];
                    cur.Segments.Add(((seg.MinZ + seg.MaxZ) * 0.5, seg.DnMm));
                    groupedRisers[foundIdx] = (cur.Name, cur.Disc, Math.Min(cur.MinZ, seg.MinZ), Math.Max(cur.MaxZ, seg.MaxZ), cur.Segments);
                }
                else
                {
                    int idx = counters.TryGetValue(seg.Disc, out int c) ? c : 1;
                    counters[seg.Disc] = idx + 1;
                    string rName = $"{seg.Disc}-{idx}";
                    _riserCoords[rName] = (seg.X, seg.Y);
                    groupedRisers.Add((rName, seg.Disc, seg.MinZ, seg.MaxZ, new List<(double, int)> { ((seg.MinZ + seg.MaxZ) * 0.5, seg.DnMm) }));
                }
            }

            // Se o modelo ainda não tiver prumadas lançadas, gera esquema-base com os pavimentos do projeto
            if (groupedRisers.Count == 0)
            {
                double minLvl = UnitUtils.ConvertFromInternalUnits(levels.First().Elevation, UnitTypeId.Meters);
                double maxLvl = UnitUtils.ConvertFromInternalUnits(levels.Last().Elevation, UnitTypeId.Meters) + 2.5;
                groupedRisers.Add(("AF-1 (Ref.)", "AF", minLvl, maxLvl, new List<(double, int)> { ((minLvl + maxLvl) * 0.5, 32) }));
                groupedRisers.Add(("AQ-1 (Ref.)", "AQ", minLvl, maxLvl, new List<(double, int)> { ((minLvl + maxLvl) * 0.5, 22) }));
                groupedRisers.Add(("TQ-1 (Ref.)", "TQ", minLvl, maxLvl - 1.5, new List<(double, int)> { ((minLvl + maxLvl) * 0.5, 100) }));
                groupedRisers.Add(("CV-1 (Ref.)", "CV", minLvl, maxLvl + 0.3, new List<(double, int)> { ((minLvl + maxLvl) * 0.5, 50) }));
            }

            const string viewName = "Smart Hidro - Esquema Vertical de Prumadas (ABNT)";
            ViewDrafting? schematicView = null;

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Gerar Esquema Vertical de Prumadas"))
            {
                tx.Start();

                // Remove vista anterior com o mesmo nome para recriar atualizada
                var oldView = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewDrafting))
                    .Cast<ViewDrafting>()
                    .FirstOrDefault(v => v.Name.Equals(viewName, StringComparison.OrdinalIgnoreCase));
                if (oldView != null)
                {
                    try { doc.Delete(oldView.Id); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }

                ViewFamilyType? vft = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(v => v.ViewFamily == ViewFamily.Drafting);

                if (vft == null)
                    throw new InvalidOperationException("Tipo de vista de detalhe (Drafting View) não encontrado no template Revit.");

                schematicView = ViewDrafting.Create(doc, vft.Id);
                schematicView.Name = viewName;
                schematicView.Scale = 50;

                TextNoteType? textType = new FilteredElementCollector(doc)
                    .OfClass(typeof(TextNoteType))
                    .Cast<TextNoteType>()
                    .FirstOrDefault();

                double colSpacingFt = UnitUtils.ConvertToInternalUnits(2.4, UnitTypeId.Meters);
                double leftMarginFt = UnitUtils.ConvertToInternalUnits(4.5, UnitTypeId.Meters);
                double totalWidthFt = leftMarginFt + (groupedRisers.Count + 1) * colSpacingFt;

                double minZFt = levels.First().Elevation;
                double maxZFt = Math.Max(levels.Last().Elevation + UnitUtils.ConvertToInternalUnits(2.5, UnitTypeId.Meters),
                    groupedRisers.Max(r => UnitUtils.ConvertToInternalUnits(r.MaxZ, UnitTypeId.Meters)));

                // Título do Esquema Vertical
                if (textType != null)
                {
                    TextNote.Create(doc, schematicView.Id,
                        new XYZ(0, maxZFt + UnitUtils.ConvertToInternalUnits(2.2, UnitTypeId.Meters), 0),
                        "ESQUEMA VERTICAL DE PRUMADAS HIDROSSANITÁRIAS — ABNT NBR 5626 / 7198 / 8160",
                        textType.Id);
                }

                // Desenha linhas de nível dos pavimentos
                foreach (var lvl in levels)
                {
                    double z = lvl.Elevation;
                    double zMeters = UnitUtils.ConvertFromInternalUnits(z, UnitTypeId.Meters);
                    Line lvlLine = Line.CreateBound(new XYZ(0, z, 0), new XYZ(totalWidthFt, z, 0));
                    doc.Create.NewDetailCurve(schematicView, lvlLine);

                    if (textType != null)
                    {
                        string sign = zMeters >= 0 ? "+" : "";
                        TextNote.Create(doc, schematicView.Id,
                            new XYZ(UnitUtils.ConvertToInternalUnits(0.2, UnitTypeId.Meters), z + UnitUtils.ConvertToInternalUnits(0.35, UnitTypeId.Meters), 0),
                            $"{lvl.Name} ({sign}{zMeters:F2} m)",
                            textType.Id);
                    }
                }

                // Desenha cada prumada vertical
                for (int i = 0; i < groupedRisers.Count; i++)
                {
                    var r = groupedRisers[i];
                    double x = leftMarginFt + i * colSpacingFt;
                    double yBot = Math.Max(minZFt, UnitUtils.ConvertToInternalUnits(r.MinZ, UnitTypeId.Meters));
                    double yTop = UnitUtils.ConvertToInternalUnits(r.MaxZ, UnitTypeId.Meters);
                    if (yTop <= yBot) yTop = yBot + UnitUtils.ConvertToInternalUnits(2.8, UnitTypeId.Meters);

                    Line riserLine = Line.CreateBound(new XYZ(x, yBot, 0), new XYZ(x, yTop, 0));
                    doc.Create.NewDetailCurve(schematicView, riserLine);

                    if (textType != null)
                    {
                        // Cabeçalho da prumada no topo
                        TextNote.Create(doc, schematicView.Id,
                            new XYZ(x - UnitUtils.ConvertToInternalUnits(0.45, UnitTypeId.Meters), yTop + UnitUtils.ConvertToInternalUnits(0.95, UnitTypeId.Meters), 0),
                            r.Name,
                            textType.Id);

                        // Bitola nominal por trecho vertical
                        foreach (var seg in r.Segments.OrderByDescending(s => s.ZMid))
                        {
                            double yLabel = UnitUtils.ConvertToInternalUnits(seg.ZMid, UnitTypeId.Meters);
                            TextNote.Create(doc, schematicView.Id,
                                new XYZ(x + UnitUtils.ConvertToInternalUnits(0.18, UnitTypeId.Meters), yLabel, 0),
                                $"DN {seg.DnMm} mm",
                                textType.Id);
                        }
                    }
                }

                tx.ConfirmarOuFalhar();
            }

            var res = new VerticalRiserSchematicResult(
                viewName,
                groupedRisers.Count,
                levels.Count,
                $"Vista '{viewName}' gerada com {groupedRisers.Count} prumada(s) em {levels.Count} pavimento(s) (Escala 1:50).");

            return (res, schematicView!.Id);
        }

        private static readonly Dictionary<string, (double X, double Y)> _riserCoords = new();

        private static void TraverseConnectedElements(
            Element current,
            PipeNodeInfo originInfo,
            Dictionary<long, PipeNodeInfo> nodesById,
            Dictionary<long, HashSet<long>> adj,
            HashSet<long> visitedFixtures,
            Dictionary<string, int> fixtureCounts)
        {
            var conns = GetConnectors(current);
            if (conns == null) return;

            var localVisited = new HashSet<long> { current.Id.Value };
            var queue = new Queue<Element>();
            queue.Enqueue(current);

            while (queue.Count > 0)
            {
                var elem = queue.Dequeue();
                var elemConns = GetConnectors(elem);
                if (elemConns == null) continue;

                foreach (Connector c in elemConns)
                {
                    if (!c.IsConnected || c.Domain != Domain.DomainPiping) continue;
                    foreach (Connector refC in c.AllRefs)
                    {
                        Element owner = refC.Owner;
                        long ownerId = owner.Id.Value;
                        if (ownerId == originInfo.Id || !localVisited.Add(ownerId)) continue;

                        if (nodesById.ContainsKey(ownerId))
                        {
                            adj[originInfo.Id].Add(ownerId);
                            adj[ownerId].Add(originInfo.Id);
                        }
                        else if (owner is FamilyInstance fi)
                        {
                            if (fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures)
                            {
                                if (visitedFixtures.Add(ownerId))
                                {
                                    var (uhc, minDn, isWc, keyName) = ClassifySanitaryFixture(fi);
                                    originInfo.DirectUhc += uhc;
                                    originInfo.DirectMinDnMm = Math.Max(originInfo.DirectMinDnMm, minDn);
                                    if (isWc) originInfo.HasWaterCloset = true;
                                    fixtureCounts[keyName] = fixtureCounts.TryGetValue(keyName, out int cnt) ? cnt + 1 : 1;
                                }
                            }
                            else
                            {
                                // Conexão (joelho, tê, redução, luva): continua atravessando até o próximo tubo ou aparelho
                                queue.Enqueue(fi);
                            }
                        }
                    }
                }
            }
        }

        // =====================================================================================
        // Auditoria C11 — caimento planejado pelo sentido do fluxo e aplicado por junção
        // =====================================================================================
        private sealed class JuncaoRevit
        {
            public string Chave { get; init; } = "";
            public ElementId? Conexao { get; init; }                     // conexão/acessório a mover como um todo
            public List<(Pipe Tubo, int Ponta)> PontasLivres { get; } = new(); // pontas de tubo movidas pela LocationCurve
            public List<ElementId> Elementos { get; } = new();
            public bool Fixa { get; set; }
            public double? CotaHorizontalM { get; set; }
            public List<double> CotasM { get; } = new();
            public bool TemSubcoletor { get; set; }
        }

        private static string AplicarCaimentoPlanejado(Document doc, Dictionary<long, PipeNodeInfo> nodesById)
        {
            const double PesMetro = 0.3048;
            var esgoto = nodesById.Values.Where(n => n.Role != SewerSegmentRole.Vent && n.Pipe.Location is LocationCurve lc && lc.Curve is Line).ToList();
            if (esgoto.Count == 0) return "Caimento: nenhum trecho sanitário horizontal encontrado.";

            var juncoes = new Dictionary<string, JuncaoRevit>();
            var trechos = new List<TrechoEsgoto>();

            JuncaoRevit Obter(string chave, Func<JuncaoRevit> criar)
            {
                if (!juncoes.TryGetValue(chave, out var j)) { j = criar(); juncoes[chave] = j; }
                return j;
            }

            foreach (var n in esgoto)
            {
                var linha = (Line)((LocationCurve)n.Pipe.Location).Curve;
                XYZ[] pts = { linha.GetEndPoint(0), linha.GetEndPoint(1) };
                double dxyM = Math.Sqrt(Math.Pow(pts[1].X - pts[0].X, 2) + Math.Pow(pts[1].Y - pts[0].Y, 2)) * PesMetro;
                double dzM = Math.Abs(pts[1].Z - pts[0].Z) * PesMetro;
                bool vertical = n.Role == SewerSegmentRole.VerticalStack || dzM > dxyM;
                var chaves = new string[2];

                for (int ponta = 0; ponta < 2; ponta++)
                {
                    Connector? c = ConectorNaPonta(n.Pipe, pts[ponta]);
                    Element? vizinho = c != null && c.IsConnected ? DonoConectado(c, n.Pipe.Id) : null;
                    JuncaoRevit j;

                    if (vizinho is FamilyInstance fi && EhConexaoOuAcessorio(fi))
                    {
                        j = Obter($"F{fi.Id.Value}", () => new JuncaoRevit { Chave = $"F{fi.Id.Value}", Conexao = fi.Id, Fixa = LigadaAAparelho(fi) });
                        if (!j.Elementos.Contains(fi.Id)) j.Elementos.Add(fi.Id);
                    }
                    else if (vizinho is FamilyInstance aparelho)
                    {
                        j = Obter($"X{n.Id}_{ponta}", () => new JuncaoRevit { Chave = $"X{n.Id}_{ponta}", Fixa = true });
                        j.Elementos.Add(aparelho.Id);
                    }
                    else if (vizinho is Pipe outro)
                    {
                        long a = Math.Min(n.Id, outro.Id.Value), b = Math.Max(n.Id, outro.Id.Value);
                        j = Obter($"P{a}_{b}", () => new JuncaoRevit { Chave = $"P{a}_{b}" });
                        j.PontasLivres.Add((n.Pipe, ponta));
                        // tubo vizinho que não é sanitário (ex.: ventilação) não pode ficar para trás
                        if (!esgoto.Any(e => e.Id == outro.Id.Value)) j.Fixa = true;
                    }
                    else
                    {
                        j = Obter($"L{n.Id}_{ponta}", () => new JuncaoRevit { Chave = $"L{n.Id}_{ponta}" });
                        j.PontasLivres.Add((n.Pipe, ponta));
                    }

                    j.Elementos.Add(n.Pipe.Id);
                    double zM = pts[ponta].Z * PesMetro;
                    j.CotasM.Add(zM);
                    if (!vertical) j.CotaHorizontalM ??= zM;
                    if (n.Role == SewerSegmentRole.SubCollector) j.TemSubcoletor = true;
                    chaves[ponta] = j.Chave;
                }

                double declividade = vertical ? 0.0 : Math.Max(n.RequiredSlopePercent, Nbr8160Tabelas.DeclividadeMinimaPercent(Math.Max(40, n.RequiredDnMm)));
                trechos.Add(new TrechoEsgoto($"{n.Id}", chaves[0], chaves[1], dxyM, declividade, vertical));
            }

            double Cota(JuncaoRevit j) => j.CotaHorizontalM ?? j.CotasM.Average();

            // Componentes conexos → uma saída por componente (junção mais baixa, preferindo subcoletor)
            var vizinhosJ = juncoes.Keys.ToDictionary(k => k, _ => new List<string>());
            foreach (var t in trechos) { vizinhosJ[t.JuncaoA].Add(t.JuncaoB); vizinhosJ[t.JuncaoB].Add(t.JuncaoA); }
            var visit = new HashSet<string>();
            var deslocamentos = new Dictionary<string, double>();
            var alertas = new List<string>();

            foreach (string semente in juncoes.Keys)
            {
                if (!visit.Add(semente)) continue;
                var comp = new List<string> { semente };
                var fila = new Queue<string>(new[] { semente });
                while (fila.Count > 0)
                    foreach (string v in vizinhosJ[fila.Dequeue()])
                        if (visit.Add(v)) { comp.Add(v); fila.Enqueue(v); }

                var compSet = comp.ToHashSet();
                var compTrechos = trechos.Where(t => compSet.Contains(t.JuncaoA)).ToList();
                if (!compTrechos.Any(t => !t.Vertical)) continue;

                string saida = comp
                    .OrderByDescending(k => juncoes[k].TemSubcoletor)
                    .ThenBy(k => Cota(juncoes[k]))
                    .First();

                var plano = SewerSlopePlanner.Planejar(
                    comp.Select(k => new JuncaoEsgoto(k, Cota(juncoes[k]), juncoes[k].Fixa)).ToList(),
                    compTrechos,
                    saida);
                foreach (var kv in plano.DeslocamentoPorJuncao) deslocamentos[kv.Key] = kv.Value;
                alertas.AddRange(plano.Alertas);
            }

            var mover = deslocamentos.Where(kv => kv.Value < -0.001 && !juncoes[kv.Key].Fixa).ToList();
            if (mover.Count == 0)
                return alertas.Count == 0
                    ? "Caimento (NBR 8160): rede já atende às declividades mínimas no sentido do fluxo."
                    : "Caimento (NBR 8160): nenhuma junção movida. " + string.Join(" ", alertas.Take(3));

            int movidas = 0, recusadas = 0;
            using (Transaction tx = SmartHidroTransacoes.CriarEstrita(doc, "Smart Hidro - Caimento do Esgoto pelo Sentido do Fluxo (NBR 8160)"))
            {
                tx.Start();
                foreach (var (chave, deltaM) in mover)
                {
                    var j = juncoes[chave];
                    double dzFt = deltaM / PesMetro;
                    int ligadasAntes = ContarLigacoes(doc, j.Elementos);

                    using var st = new SubTransaction(doc);
                    st.Start();
                    try
                    {
                        if (j.Conexao != null)
                        {
                            // Move a conexão inteira; os tubos ligados a ela acompanham.
                            ElementTransformUtils.MoveElement(doc, j.Conexao, new XYZ(0, 0, dzFt));
                        }
                        else
                        {
                            foreach (var (tubo, ponta) in j.PontasLivres)
                            {
                                var lc = (LocationCurve)tubo.Location;
                                var ln = (Line)lc.Curve;
                                XYZ p0 = ln.GetEndPoint(0), p1 = ln.GetEndPoint(1);
                                if (ponta == 0) p0 = new XYZ(p0.X, p0.Y, p0.Z + dzFt); else p1 = new XYZ(p1.X, p1.Y, p1.Z + dzFt);
                                lc.Curve = Line.CreateBound(p0, p1);
                            }
                        }
                        doc.Regenerate();

                        if (ContarLigacoes(doc, j.Elementos) < ligadasAntes)
                        {
                            st.RollBack();
                            recusadas++;
                            RelatorioOperacao.RegistrarAviso($"Caimento: mover a junção {chave} em {deltaM * 100:F1} cm desfaria ligações — mantida na cota original.", j.Elementos.FirstOrDefault());
                        }
                        else
                        {
                            st.Commit();
                            movidas++;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                        recusadas++;
                        RelatorioOperacao.Registrar(ex, $"Caimento da junção {chave}", j.Elementos.FirstOrDefault());
                    }
                }

                if (tx.Commit() != TransactionStatus.Committed)
                    return "Caimento (NBR 8160): o Revit recusou a geometria resultante e a etapa foi revertida (o dimensionamento foi mantido). Veja o relatório.";
            }

            foreach (var a in alertas.Take(10)) RelatorioOperacao.RegistrarAviso($"Caimento: {a}");
            return $"Caimento (NBR 8160) aplicado pelo sentido do fluxo: {movidas} junção(ões) rebaixada(s)" +
                   (recusadas > 0 ? $", {recusadas} mantida(s) para não desfazer ligações" : "") +
                   (alertas.Count > 0 ? $", {alertas.Count} alerta(s) no relatório." : ".");
        }

        private static Connector? ConectorNaPonta(Pipe p, XYZ ponto)
        {
            Connector? melhor = null;
            double dist = double.MaxValue;
            foreach (Connector c in p.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End) continue;
                double d = c.Origin.DistanceTo(ponto);
                if (d < dist) { dist = d; melhor = c; }
            }
            return melhor;
        }

        private static Element? DonoConectado(Connector c, ElementId proprio)
        {
            foreach (Connector r in c.AllRefs)
            {
                if (r.Owner == null || r.Owner.Id == proprio || r.Owner is MEPSystem) continue;
                if (r.ConnectorType == ConnectorType.Logical) continue;
                return r.Owner;
            }
            return null;
        }

        /// <summary>Conexão encaixada diretamente em aparelho/equipamento não pode ser movida (desfaria a ligação).</summary>
        private static bool LigadaAAparelho(FamilyInstance conexao)
        {
            var set = conexao.MEPModel?.ConnectorManager?.Connectors;
            if (set == null) return false;
            foreach (Connector c in set)
            {
                if (!c.IsConnected) continue;
                foreach (Connector r in c.AllRefs)
                {
                    if (r.Owner == null || r.Owner.Id == conexao.Id || r.Owner is MEPSystem || r.Owner is MEPCurve) continue;
                    if (r.Owner is FamilyInstance outro && !EhConexaoOuAcessorio(outro)) return true;
                }
            }
            return false;
        }

        private static bool EhConexaoOuAcessorio(Element e)
        {
            long cat = e.Category?.Id.Value ?? 0;
            return cat == (long)BuiltInCategory.OST_PipeFitting || cat == (long)BuiltInCategory.OST_PipeAccessory;
        }

        private static int ContarLigacoes(Document doc, IEnumerable<ElementId> ids)
        {
            int total = 0;
            foreach (var id in ids.Distinct())
            {
                ConnectorSet? set = doc.GetElement(id) switch
                {
                    MEPCurve mc => mc.ConnectorManager?.Connectors,
                    FamilyInstance fi => fi.MEPModel?.ConnectorManager?.Connectors,
                    _ => null
                };
                if (set == null) continue;
                foreach (Connector c in set)
                    if (c.ConnectorType != ConnectorType.Logical && c.IsConnected) total++;
            }
            return total;
        }

        /// <summary>
        /// Executa a consulta à tabela; se a carga exceder a norma, registra o trecho para o usuário e
        /// aplica o DN de contingência informado (nunca silenciosamente).
        /// </summary>
        private static int DimensionarComLimite(PipeNodeInfo n, Func<int> consulta, int dnContingencia, List<string> excedeu)
        {
            try
            {
                return consulta();
            }
            catch (NormativeLimitException ex)
            {
                excedeu.Add($"tubo {n.Id}: {ex.Message}");
                RelatorioOperacao.RegistrarAviso($"NBR 8160 — {ex.Message}", n.Pipe.Id);
                return dnContingencia;
            }
        }

        private static (int Uhc, int MinDnMm, bool IsWaterCloset, string KeyName) ClassifySanitaryFixture(FamilyInstance fi)
        {
            // Auditoria C10: Tabela 3 da NBR 8160 (fonte única). UHC fracionárias (bebedouro 0,5)
            // são arredondadas para cima neste grafo de inteiros, a favor da segurança.
            var ap = BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.ClassificarAparelho($"{fi.Symbol?.FamilyName} {fi.Name}");
            if (ap == null)
                return (1, 40, false, "Aparelho não identificado (adotado 1 UHC / DN 40)");
            return ((int)Math.Ceiling(ap.Uhc), ap.DnMinimoRamalDescarga, ap.Nome == "Bacia sanitária", ap.Nome);
        }

        private static bool IsSanitaryOrVentPipe(Pipe p)
        {
            // Auditoria C8: classificação MEP primeiro (RevitSystemResolver), nome só como fallback por palavras.
            var d = RevitSystemResolver.Resolver(p);
            return d == BahrHidro.Core.Classification.DisciplinaHidraulica.Esgoto ||
                   d == BahrHidro.Core.Classification.DisciplinaHidraulica.Ventilacao;
        }

        private static bool IsVentPipe(Pipe p)
            => RevitSystemResolver.Resolver(p) == BahrHidro.Core.Classification.DisciplinaHidraulica.Ventilacao;

        private static string ClassifyDisciplineCode(Pipe p)
        {
            if (p.MEPSystem is PipingSystem ps)
            {
                if (ps.SystemType == PipeSystemType.Vent) return "CV";
                if (ps.SystemType == PipeSystemType.Sanitary) return "TQ";
                if (ps.SystemType == PipeSystemType.DomesticHotWater) return "AQ";
                if (ps.SystemType == PipeSystemType.DomesticColdWater) return "AF";
            }
            string sys = Normalize($"{p.MEPSystem?.Name} {p.PipeType?.Name}");
            if (sys.Contains("ventil") || sys.Contains("vent")) return "CV";
            if (sys.Contains("esgoto") || sys.Contains("sanit") || sys.Contains("sewer")) return "TQ";
            if (sys.Contains("quente") || sys.Contains("hot") || sys.Contains("ppr") || sys.Contains("cpvc")) return "AQ";
            return "AF";
        }

        private static (XYZ P1, XYZ P2) GetPipeEndpointsMeters(Pipe p)
        {
            if (p.Location is LocationCurve lc && lc.Curve != null)
            {
                XYZ a = lc.Curve.GetEndPoint(0);
                XYZ b = lc.Curve.GetEndPoint(1);
                return (
                    new XYZ(UnitUtils.ConvertFromInternalUnits(a.X, UnitTypeId.Meters), UnitUtils.ConvertFromInternalUnits(a.Y, UnitTypeId.Meters), UnitUtils.ConvertFromInternalUnits(a.Z, UnitTypeId.Meters)),
                    new XYZ(UnitUtils.ConvertFromInternalUnits(b.X, UnitTypeId.Meters), UnitUtils.ConvertFromInternalUnits(b.Y, UnitTypeId.Meters), UnitUtils.ConvertFromInternalUnits(b.Z, UnitTypeId.Meters))
                );
            }
            return (XYZ.Zero, XYZ.Zero);
        }

        private static ConnectorSet? GetConnectors(Element e)
        {
            if (e is MEPCurve mc) return mc.ConnectorManager?.Connectors;
            if (e is FamilyInstance fi) return fi.MEPModel?.ConnectorManager?.Connectors;
            return null;
        }

        private static double dx2(double dx, double dy, double dz) => dx * dx + dy * dy + dz * dz;

        private static string Normalize(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            string formD = input.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (char ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        }
    }
}
