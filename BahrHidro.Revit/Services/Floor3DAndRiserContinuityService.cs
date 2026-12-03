using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit
{
    public static class Floor3DAndRiserContinuityService
    {
        private const string PrefixoVista = "SmartHidro - 3D Andar - ";

        public static List<Level> ListarNiveis(Document doc)
            => new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();

        public static ElementId ResolveLevelIdForZ(Document doc, double zFeet, ElementId fallbackLevelId)
            => ResolveLevelIdForZ(ListarNiveis(doc), zFeet, fallbackLevelId);

        /// <summary>
        /// Versão para laços: recebe os níveis já ordenados por cota. Antes, cada chamada refazia a coleta no documento
        /// (uma consulta por segmento de prumada). Regra: maior nível com cota ≤ z + 5 cm; abaixo de todos, o mais baixo.
        /// </summary>
        public static ElementId ResolveLevelIdForZ(IReadOnlyList<Level> niveisOrdenados, double zFeet, ElementId fallbackLevelId)
        {
            if (niveisOrdenados == null || niveisOrdenados.Count == 0) return fallbackLevelId;

            double tolerancia = UnitUtils.ConvertToInternalUnits(0.05, UnitTypeId.Meters);
            Level? escolhido = null;
            foreach (var nivel in niveisOrdenados)
            {
                if (nivel.Elevation <= zFeet + tolerancia) escolhido = nivel;
                else break;
            }
            return (escolhido ?? niveisOrdenados[0]).Id;
        }

        /// <summary>
        /// Cria (ou ATUALIZA) uma vista 3D por pavimento com a caixa de corte dos tubos. Antes, cada execução criava
        /// vistas novas com sufixo "(1)", "(2)"..., acumulando duplicatas; agora a vista do plugin existente é reaproveitada.
        /// </summary>
        public static List<View3D> CreatePerFloor3DViews(Document doc)
        {
            var createdViews = new List<View3D>();
            if (doc == null) return createdViews;

            var vft3D = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft3D == null) return createdViews;

            var levels = ListarNiveis(doc);
            if (levels.Count == 0) return createdViews;

            var pipes = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .WhereElementIsNotElementType()
                .Cast<Pipe>()
                .Where(p => p.IsValidObject)
                .ToList();
            if (pipes.Count == 0) return createdViews;

            var vistasDoPlugin = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate && v.Name.StartsWith(PrefixoVista, StringComparison.OrdinalIgnoreCase))
                .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var nomesEmUso = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v => v.Name),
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

                string nomeBase = PrefixoVista + lvl.Name;
                try
                {
                    View3D v3d;
                    if (vistasDoPlugin.TryGetValue(nomeBase, out var existente))
                    {
                        v3d = existente;
                    }
                    else
                    {
                        string nomeFinal = nomeBase;
                        int sufixo = 1;
                        while (nomesEmUso.Contains(nomeFinal)) nomeFinal = $"{nomeBase} ({sufixo++})";

                        v3d = View3D.CreateIsometric(doc, vft3D.Id);
                        v3d.Name = nomeFinal;
                        nomesEmUso.Add(nomeFinal);
                    }

                    IsometricoExecutivoVisual.AplicarPerfil(v3d);
                    v3d.SetSectionBox(box);
                    v3d.IsSectionBoxActive = true;

                    try
                    {
                        var ogsWall = new OverrideGraphicSettings().SetSurfaceTransparency(65);
                        v3d.SetCategoryOverrides(new ElementId(BuiltInCategory.OST_Walls), ogsWall);
                    }
                    catch (Exception ex)
                    {
                        RelatorioOperacao.Registrar(ex, $"Transparência das paredes na vista 3D do andar '{lvl.Name}'");
                    }

                    createdViews.Add(v3d);
                }
                catch (Exception ex)
                {
                    RelatorioOperacao.Registrar(ex, $"Vista 3D do andar '{lvl.Name}' não criada/atualizada");
                }
            }

            return createdViews;
        }
    }
}
