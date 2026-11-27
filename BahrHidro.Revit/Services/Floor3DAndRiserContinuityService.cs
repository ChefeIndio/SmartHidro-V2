#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit
{
    public static class Floor3DAndRiserContinuityService
    {
        public static ElementId ResolveLevelIdForZ(Document doc, double zFeet, ElementId fallbackLevelId)
        {
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (levels.Count == 0)
                return fallbackLevelId;

            // Maior nivel cuja cota seja <= zFeet + 5 cm; se abaixo de todos, pega o mais baixo
            var abaixoOuNoNivel = levels.LastOrDefault(l => l.Elevation <= zFeet + UnitUtils.ConvertToInternalUnits(0.05, UnitTypeId.Meters));
            return abaixoOuNoNivel?.Id ?? levels.First().Id;
        }

        public static List<View3D> CreatePerFloor3DViews(Document doc)
        {
            var createdViews = new List<View3D>();
            if (doc == null) return createdViews;

            var vft3D = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);

            if (vft3D == null) return createdViews;

            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (levels.Count == 0) return createdViews;

            var pipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .Where(p => p.IsValidObject)
                .ToList();

            if (pipes.Count == 0) return createdViews;

            var existingViewNames = new HashSet<string>(
                new FilteredElementCollector(doc)
                    .OfClass(typeof(View3D))
                    .Cast<View3D>()
                    .Where(v => !v.IsTemplate)
                    .Select(v => v.Name),
                StringComparer.OrdinalIgnoreCase);

            double padXY = UnitUtils.ConvertToInternalUnits(1.20, UnitTypeId.Meters);
            double padBelowFeet = UnitUtils.ConvertToInternalUnits(0.45, UnitTypeId.Meters); // mostra tubo subindo do andar inferior
            double padAboveFeet = UnitUtils.ConvertToInternalUnits(0.35, UnitTypeId.Meters);

            for (int i = 0; i < levels.Count; i++)
            {
                Level lvl = levels[i];
                double minZ = lvl.Elevation - padBelowFeet;
                double maxZ = (i < levels.Count - 1)
                    ? levels[i + 1].Elevation + padAboveFeet
                    : lvl.Elevation + UnitUtils.ConvertToInternalUnits(3.20, UnitTypeId.Meters);

                var floorPipes = pipes.Where(p =>
                {
                    if (p.Location is not LocationCurve lc) return false;
                    double zMid = (lc.Curve.GetEndPoint(0).Z + lc.Curve.GetEndPoint(1).Z) * 0.5;
                    return zMid >= minZ && zMid <= maxZ;
                }).ToList();

                if (floorPipes.Count == 0) continue;

                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;

                foreach (var fp in floorPipes)
                {
                    if (fp.Location is not LocationCurve lc) continue;
                    var p0 = lc.Curve.GetEndPoint(0);
                    var p1 = lc.Curve.GetEndPoint(1);
                    minX = Math.Min(minX, Math.Min(p0.X, p1.X));
                    minY = Math.Min(minY, Math.Min(p0.Y, p1.Y));
                    maxX = Math.Max(maxX, Math.Max(p0.X, p1.X));
                    maxY = Math.Max(maxY, Math.Max(p0.Y, p1.Y));
                }

                if (minX > maxX) continue;

                var box = new BoundingBoxXYZ
                {
                    Min = new XYZ(minX - padXY, minY - padXY, minZ),
                    Max = new XYZ(maxX + padXY, maxY + padXY, maxZ)
                };

                string baseName = $"SmartHidro - 3D Andar - {lvl.Name}";
                string finalName = baseName;
                int suffix = 1;
                while (existingViewNames.Contains(finalName))
                {
                    finalName = $"{baseName} ({suffix++})";
                }

                try
                {
                    View3D v3d = View3D.CreateIsometric(doc, vft3D.Id);
                    v3d.Name = finalName;
                    v3d.DetailLevel = ViewDetailLevel.Fine;
                    v3d.SetSectionBox(box);
                    v3d.IsSectionBoxActive = true;

                    try
                    {
                        var ogsWall = new OverrideGraphicSettings().SetSurfaceTransparency(65);
                        v3d.SetCategoryOverrides(new ElementId(BuiltInCategory.OST_Walls), ogsWall);
                    }
                    catch { }

                    existingViewNames.Add(finalName);
                    createdViews.Add(v3d);
                }
                catch { }
            }

            return createdViews;
        }
    }
}