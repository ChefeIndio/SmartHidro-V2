using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    public static class RevitClashAndSheetGenerator
    {
        public static ClashCheckSummaryResult RunHydraulicClashCheck(Document doc)
        {
            var pipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .ToList();

            var fittings = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(new[]
                {
                    BuiltInCategory.OST_PipeFitting,
                    BuiltInCategory.OST_PipeAccessory
                }))
                .WhereElementIsNotElementType()
                .OfType<FamilyInstance>()
                .ToList();

            var hydraulicElements = new List<(Element Elem, string Label, WorldAabb Box)>();
            // Tolerância negativa de 5 mm para evitar falso-positivo em encostos tangenciais
            double shrinkFeet = UnitUtils.ConvertToInternalUnits(0.005, UnitTypeId.Meters);

            foreach (var p in pipes)
            {
                BoundingBoxXYZ? bb = p.get_BoundingBox(null);
                if (bb == null) continue;
                string sys = p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString() ?? "Tubulação";
                double diaMm = 0;
                var dParam = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (dParam != null && dParam.HasValue)
                    diaMm = Math.Round(UnitUtils.ConvertFromInternalUnits(dParam.AsDouble(), UnitTypeId.Millimeters), 0);

                hydraulicElements.Add((
                    p,
                    $"Tubo {sys} Ø{diaMm:F0}mm (ID {p.Id.Value})",
                    ShrinkBox(ToWorldAabb(bb, Transform.Identity), shrinkFeet)));
            }

            foreach (var f in fittings)
            {
                BoundingBoxXYZ? bb = f.get_BoundingBox(null);
                if (bb == null) continue;
                string sys = f.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString() ?? "Conexão";
                hydraulicElements.Add((
                    f,
                    $"Conexão {sys}: {f.Symbol?.FamilyName} (ID {f.Id.Value})",
                    ShrinkBox(ToWorldAabb(bb, Transform.Identity), shrinkFeet)));
            }

            if (hydraulicElements.Count == 0)
            {
                return new ClashCheckSummaryResult(
                    0,
                    0,
                    "Nenhuma tubulação encontrada no modelo para verificar interferências.",
                    new List<string>());
            }

            // Coleta elementos estruturais (Steel Frame, pilares, vigas, lajes) do Host e dos Vínculos RVT/IFC
            var structuralBoxes = new List<(string Label, WorldAabb Box)>();
            CollectStructuralTargets(doc, Transform.Identity, "Modelo Atual", structuralBoxes);

            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;
                CollectStructuralTargets(linkDoc, link.GetTotalTransform(), $"Vínculo ({link.Name})", structuralBoxes);
            }

            var clashLogs = new List<string>();
            int clashesCount = 0;

            foreach (var h in hydraulicElements)
            {
                foreach (var s in structuralBoxes)
                {
                    if (BoxesOverlap(h.Box, s.Box))
                    {
                        clashesCount++;
                        double cx = UnitUtils.ConvertFromInternalUnits((Math.Max(h.Box.MinX, s.Box.MinX) + Math.Min(h.Box.MaxX, s.Box.MaxX)) / 2.0, UnitTypeId.Meters);
                        double cy = UnitUtils.ConvertFromInternalUnits((Math.Max(h.Box.MinY, s.Box.MinY) + Math.Min(h.Box.MaxY, s.Box.MaxY)) / 2.0, UnitTypeId.Meters);
                        double cz = UnitUtils.ConvertFromInternalUnits((Math.Max(h.Box.MinZ, s.Box.MinZ) + Math.Min(h.Box.MaxZ, s.Box.MaxZ)) / 2.0, UnitTypeId.Meters);

                        clashLogs.Add($"[COLISÃO #{clashesCount:D2}] {h.Label}  ✕  {s.Label}  |  Coord: (X={cx:F2}m, Y={cy:F2}m, Z={cz:F2}m)");
                        if (clashLogs.Count >= 150) break;
                    }
                }
                if (clashLogs.Count >= 150) break;
            }

            string summary = clashesCount == 0
                ? $"APROVADO (0 Colisões): {hydraulicElements.Count} elemento(s) hidráulico(s) verificado(s) contra {structuralBoxes.Count} elemento(s) estrutural(is) Steel Frame."
                : $"ATENÇÃO: {clashesCount} interferência(s) detectada(s) entre {hydraulicElements.Count} elemento(s) hidráulico(s) e {structuralBoxes.Count} perfil(is) estrutural(is).";

            if (clashesCount == 0)
            {
                clashLogs.Add("Nenhuma interferência geométrica detectada entre as tubulações hidráulicas e os perfis Steel Frame / estrutura.");
            }

            return new ClashCheckSummaryResult(hydraulicElements.Count, clashesCount, summary, clashLogs);
        }

        public static SheetGenerationResult GenerateHydraulicSheets(UIDocument uidoc, string projectName)
        {
            Document doc = uidoc.Document;

            // 1. Busca vistas isométricas e elevações de parede geradas pelo Smart Hidro
            var targetViews = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => !v.IsTemplate &&
                            (v.Name.StartsWith("SmartHidro - Isométrico", StringComparison.OrdinalIgnoreCase) ||
                             v.Name.StartsWith("SmartHidro - Parede Hidráulica", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(v => v.Name)
                .ToList();

            if (targetViews.Count == 0)
            {
                RevitDocumentationGenerator.GenerateWetZoneIsometricViews(uidoc);
                RevitDocumentationGenerator.GenerateHydraulicWallElevations(uidoc);
                targetViews = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .Where(v => !v.IsTemplate &&
                                (v.Name.StartsWith("SmartHidro - Isométrico", StringComparison.OrdinalIgnoreCase) ||
                                 v.Name.StartsWith("SmartHidro - Parede Hidráulica", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(v => v.Name)
                    .ToList();
            }

            if (targetViews.Count == 0)
                throw new InvalidOperationException("Não foi possível localizar ou gerar vistas isométricas/elevações para inserir na prancha.");

            // 2. Carimbo do template (A1, depois A0, depois o primeiro). O selo em si não é alterado.
            FamilySymbol? chosenTitleBlock = OrganizadorPranchaRevit.SelecionarCarimbo(doc);
            ElementId titleBlockId = chosenTitleBlock?.Id ?? ElementId.InvalidElementId;

            var existingSheetNumbers = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s => s.SheetNumber),
                StringComparer.OrdinalIgnoreCase);

            int sheetsCreated = 0;
            int viewportsPlaced = 0;
            ViewSheet? firstSheet = null;

            // Distribui até 4 vistas isométricas por prancha (grade 2x2)
            const int viewsPerSheet = 4;
            int totalSheetsNeeded = (int)Math.Ceiling(targetViews.Count / (double)viewsPerSheet);

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Gerar Pranchas de Plotagem"))
            {
                tx.Start();

                for (int sIdx = 0; sIdx < totalSheetsNeeded; sIdx++)
                {
                    ViewSheet sheet = ViewSheet.Create(doc, titleBlockId);

                    string baseNumber = $"HID-{sIdx + 1:D2}";
                    string finalNumber = baseNumber;
                    int suffix = 1;
                    while (existingSheetNumbers.Contains(finalNumber))
                    {
                        finalNumber = $"{baseNumber}-{suffix++}";
                    }
                    existingSheetNumbers.Add(finalNumber);

                    try
                    {
                        sheet.SheetNumber = finalNumber;
                        sheet.Name = totalSheetsNeeded == 1
                            ? "INSTALAÇÕES HIDROSSANITÁRIAS — DETALHAMENTO ISOMÉTRICO 3D"
                            : $"INSTALAÇÕES HIDROSSANITÁRIAS — ISOMÉTRICOS (FOLHA {sIdx + 1}/{totalSheetsNeeded})";
                    }
                    catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

                    sheetsCreated++;
                    firstSheet ??= sheet;

                    // Posições, escalas e tabelas pelo layout testado (LayoutPrancha): grade sem sobreposição, fora da faixa do selo.
                    var batch = targetViews.Skip(sIdx * viewsPerSheet).Take(viewsPerSheet).ToList();
                    foreach (var v3 in batch.OfType<View3D>()) IsometricoExecutivoVisual.AplicarPerfil(v3);

                    var tabelasDaFolha = new List<ViewSchedule>();
                    if (sIdx == 0)
                    {
                        try
                        {
                            tabelasDaFolha.Add(GetOrCreatePipeTakeoffSchedule(doc));
                            tabelasDaFolha.Add(GetOrCreateFittingTakeoffSchedule(doc));
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }

                    var (excedentes, alertasLayout) = OrganizadorPranchaRevit.Organizar(doc, sheet, batch, tabelasDaFolha);
                    foreach (var al in alertasLayout) RelatorioOperacao.RegistrarAviso($"Prancha {finalNumber}: {al}");
                    viewportsPlaced += batch.Count(vw => new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(Viewport))
                        .Cast<Viewport>().Any(vp => vp.ViewId == vw.Id));

                    if (excedentes.Count > 0)
                        RelatorioOperacao.RegistrarAviso($"Prancha {finalNumber}: {excedentes.Count} tabela(s) não couberam sem espremer as vistas; inseri-las em outra folha.");
                }

                tx.ConfirmarOuFalhar();
            }

            if (firstSheet != null)
            {
                try { uidoc.ActiveView = firstSheet; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            string tbName = chosenTitleBlock != null ? $"{chosenTitleBlock.FamilyName} ({chosenTitleBlock.Name})" : "Folha Padrão";
            string summary = $"Pranchas Geradas: {sheetsCreated} prancha(s) criada(s) [{tbName}] com {viewportsPlaced} vista(s) isométrica(s) posicionada(s).";
            return new SheetGenerationResult(sheetsCreated, viewportsPlaced, summary);
        }


        private static ViewSchedule GetOrCreatePipeTakeoffSchedule(Document doc)
        {
            const string schedName = "SmartHidro - Quantitativo de Tubulações";
            var existing = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSchedule))
                .Cast<ViewSchedule>()
                .FirstOrDefault(s => s.Name.Equals(schedName, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
                return existing;

            ViewSchedule sched = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_PipeCurves));
            sched.Name = schedName;
            sched.Definition.IsItemized = false;

            long[] desiredParams =
            {
                (long)BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM,
                (long)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
                (long)BuiltInParameter.RBS_PIPE_DIAMETER_PARAM,
                (long)BuiltInParameter.CURVE_ELEM_LENGTH
            };

            var schedulable = sched.Definition.GetSchedulableFields();
            foreach (long pId in desiredParams)
            {
                var sf = schedulable.FirstOrDefault(f => f.ParameterId.Value == pId);
                if (sf == null) continue;

                ScheduleField field = sched.Definition.AddField(sf);
                if (pId == (long)BuiltInParameter.CURVE_ELEM_LENGTH)
                {
                    field.ColumnHeading = "Comprimento Total (m)";
                    try { field.DisplayType = ScheduleFieldDisplayType.Totals; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }
                else
                {
                    sched.Definition.AddSortGroupField(new ScheduleSortGroupField(field.FieldId));
                }
            }

            return sched;
        }

        private static ViewSchedule GetOrCreateFittingTakeoffSchedule(Document doc)
        {
            const string schedName = "SmartHidro - Quantitativo de Conexões";
            var existing = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSchedule))
                .Cast<ViewSchedule>()
                .FirstOrDefault(s => s.Name.Equals(schedName, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
                return existing;

            ViewSchedule sched = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_PipeFitting));
            sched.Name = schedName;
            sched.Definition.IsItemized = false;

            long[] desiredParams =
            {
                (long)BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM,
                (long)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
                (long)BuiltInParameter.RBS_CALCULATED_SIZE
            };

            var schedulable = sched.Definition.GetSchedulableFields();
            foreach (long pId in desiredParams)
            {
                var sf = schedulable.FirstOrDefault(f => f.ParameterId.Value == pId);
                if (sf == null) continue;

                ScheduleField field = sched.Definition.AddField(sf);
                sched.Definition.AddSortGroupField(new ScheduleSortGroupField(field.FieldId));
            }

            var countSf = schedulable.FirstOrDefault(f => f.FieldType == ScheduleFieldType.Count);
            if (countSf != null)
            {
                ScheduleField countField = sched.Definition.AddField(countSf);
                countField.ColumnHeading = "Qtd (un)";
                try { countField.DisplayType = ScheduleFieldDisplayType.Totals; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
            }

            return sched;
        }

        private static void CollectStructuralTargets(
            Document targetDoc,
            Transform tr,
            string sourceLabel,
            List<(string Label, WorldAabb Box)> output)
        {
            var categories = new[]
            {
                BuiltInCategory.OST_StructuralFraming,
                BuiltInCategory.OST_StructuralColumns,
                BuiltInCategory.OST_GenericModel
            };

            var elements = new FilteredElementCollector(targetDoc)
                .WherePasses(new ElementMulticategoryFilter(categories))
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (Element elem in elements)
            {
                string elemName = BuildElementName(elem);
                if (elem.Category?.Id.Value == (long)BuiltInCategory.OST_GenericModel)
                {
                    string lower = RemoverAcentos(elemName).ToLowerInvariant();
                    if (!lower.Contains("stud") && !lower.Contains("montante") && !lower.Contains("perfil") &&
                        !lower.Contains("steel") && !lower.Contains("lsf") && !lower.Contains("column") &&
                        !lower.Contains("beam") && !lower.Contains("member"))
                        continue;
                }

                BoundingBoxXYZ? bb = elem.get_BoundingBox(null);
                if (bb == null) continue;

                WorldAabb wb = ToWorldAabb(bb, tr);
                double dx = UnitUtils.ConvertFromInternalUnits(wb.MaxX - wb.MinX, UnitTypeId.Meters);
                double dy = UnitUtils.ConvertFromInternalUnits(wb.MaxY - wb.MinY, UnitTypeId.Meters);
                double dz = UnitUtils.ConvertFromInternalUnits(wb.MaxZ - wb.MinZ, UnitTypeId.Meters);

                if ((dx > 3.5 && dy > 3.5) || dz < 0.03) continue;

                output.Add(($"{elemName} [{sourceLabel}]", wb));
            }
        }

        private static string BuildElementName(Element elem)
        {
            if (elem is FamilyInstance fi && !string.IsNullOrWhiteSpace(fi.Symbol?.FamilyName))
                return $"{fi.Symbol.FamilyName} ({fi.Name})";
            return elem.Name;
        }

        private static WorldAabb ToWorldAabb(BoundingBoxXYZ bb, Transform tr)
        {
            XYZ[] corners =
            {
                new(bb.Min.X, bb.Min.Y, bb.Min.Z),
                new(bb.Max.X, bb.Min.Y, bb.Min.Z),
                new(bb.Min.X, bb.Max.Y, bb.Min.Z),
                new(bb.Max.X, bb.Max.Y, bb.Min.Z),
                new(bb.Min.X, bb.Min.Y, bb.Max.Z),
                new(bb.Max.X, bb.Min.Y, bb.Max.Z),
                new(bb.Min.X, bb.Max.Y, bb.Max.Z),
                new(bb.Max.X, bb.Max.Y, bb.Max.Z)
            };

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

            foreach (var c in corners)
            {
                XYZ p = tr.OfPoint(c);
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }

            return new WorldAabb(minX, minY, minZ, maxX, maxY, maxZ);
        }

        private static WorldAabb ShrinkBox(WorldAabb b, double marginFeet)
        {
            if ((b.MaxX - b.MinX) <= marginFeet * 2.5 ||
                (b.MaxY - b.MinY) <= marginFeet * 2.5 ||
                (b.MaxZ - b.MinZ) <= marginFeet * 2.5)
                return b;

            return new WorldAabb(
                b.MinX + marginFeet,
                b.MinY + marginFeet,
                b.MinZ + marginFeet,
                b.MaxX - marginFeet,
                b.MaxY - marginFeet,
                b.MaxZ - marginFeet);
        }

        private static bool BoxesOverlap(WorldAabb a, WorldAabb b)
        {
            return a.MinX <= b.MaxX && a.MaxX >= b.MinX &&
                   a.MinY <= b.MaxY && a.MaxY >= b.MinY &&
                   a.MinZ <= b.MaxZ && a.MaxZ >= b.MinZ;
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

        private readonly record struct WorldAabb(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);
    }
}
