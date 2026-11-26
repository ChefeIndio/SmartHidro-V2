using System;
using System.Collections.Generic;

namespace BahrHidro.Core.Hydraulic.Rainwater
{
    public enum GutterShape
    {
        Rectangular,
        Semicircular
    }

    public enum GutterMaterial
    {
        PvcOrMetal,             // n = 0,011 (PVC, alumínio, zinco, cobre, fibrocimento)
        CastIronOrSmoothConcrete, // n = 0,012 (Ferro fundido, concreto alisado)
        CeramicOrRoughConcrete, // n = 0,013 (Cerâmica, concreto não-alisado)
        UnplasteredBrick        // n = 0,015 (Alvenaria sem revestimento)
    }

    public enum DownspoutExitType
    {
        SharpEdge, // Saída em aresta viva
        Funnel     // Saída com funil
    }

    /// <summary>
    /// Mudança de direção da calha próxima à saída (NBR 10844, 5.5.6 e Tabela 1).
    /// </summary>
    public enum GutterOutletBendCondition
    {
        Nenhuma,                       // saída a 4 m ou mais de qualquer mudança de direção
        CantoRetoAMenosDe2m,           // coeficiente 1,20
        CantoRetoEntre2e4m,            // coeficiente 1,10
        CantoArredondadoAMenosDe2m,    // coeficiente 1,10
        CantoArredondadoEntre2e4m      // coeficiente 1,05
    }

    public class RainwaterInput
    {
        public string RegionName { get; set; } = "Ponta Grossa - PR";
        // Auditoria C1: o padrão anterior (148 mm/h) era o valor de TR = 25 anos de Ponta Grossa;
        // para coberturas (TR = 5 anos) a Tabela 5 da NBR 10844 dá 126 mm/h.
        public double IntensityMmPerHour { get; set; } = 126.0;
        public RainwaterReturnPeriod ReturnPeriod { get; set; } = RainwaterReturnPeriod.FiveYears;

        // Geometria da cobertura
        public double RoofWidthMeters { get; set; } = 10.0;        // Comprimento da calha (b)
        public double RoofProjectionMeters { get; set; } = 6.0;    // Projeção horizontal da água (a)
        public double RoofHeightMeters { get; set; } = 1.5;        // Desnível vertical da cumeeira ao beiral (h)
        public double InterceptingWallAreaM2 { get; set; } = 0.0;  // Parede vertical que deságua no telhado

        // Configuração da calha
        public GutterShape Shape { get; set; } = GutterShape.Rectangular;
        public GutterMaterial Material { get; set; } = GutterMaterial.PvcOrMetal;
        public double GutterSlopePercent { get; set; } = 0.5;      // Declividade (%) - mínimo NBR 10844: 0,5%
        public double ManualWidthMm { get; set; } = 0.0;           // 0 = dimensionamento automático
        public double ManualHeightMm { get; set; } = 0.0;          // 0 = dimensionamento automático

        // Configuração dos condutores verticais
        public int DownspoutCount { get; set; } = 1;
        public double DownspoutHeightMeters { get; set; } = 3.0;
        public double WaterDepthAtExitMm { get; set; } = 50.0;
        public DownspoutExitType ExitType { get; set; } = DownspoutExitType.SharpEdge;

        /// <summary>Mudança de direção da calha próxima à saída (Tabela 1 da NBR 10844).</summary>
        public GutterOutletBendCondition OutletBend { get; set; } = GutterOutletBendCondition.Nenhuma;

        /// <summary>Declividade do condutor horizontal (%). Zero = não dimensionar condutor horizontal.</summary>
        public double HorizontalConductorSlopePercent { get; set; } = 0.0;

        /// <summary>Material do condutor horizontal (coeficiente de Manning).</summary>
        public GutterMaterial HorizontalConductorMaterial { get; set; } = GutterMaterial.PvcOrMetal;
    }

    public class RainwaterResult
    {
        public string RegionName { get; init; } = "";
        public double IntensityMmPerHour { get; init; }
        public double ContributionAreaM2 { get; init; }
        public double DesignFlowLitersPerMinute { get; init; }
        public double DesignFlowLitersPerSecond { get; init; }

        // Resultados da Calha
        public double ManningRoughnessN { get; init; }
        public string SelectedGutterDescription { get; init; } = "";
        public double GutterMaxCapacityLitersPerMinute { get; init; }
        public double GutterOccupancyPercentage { get; init; }
        public double GutterVelocityMetersPerSecond { get; init; }
        public bool GutterMeetsRequirement { get; init; }

        // Resultados dos Condutores Verticais
        public int DownspoutCount { get; init; }
        public double FlowPerDownspoutLitersPerMinute { get; init; }
        public int RequiredDownspoutDiameterMm { get; init; }
        public double DownspoutMaxCapacityLitersPerMinute { get; init; }

        // Coeficiente da Tabela 1 e vazão efetivamente usada para a calha
        public double GutterOutletBendFactor { get; init; } = 1.0;
        public double GutterDesignFlowLitersPerMinute { get; init; }

        // Condutor horizontal (NBR 10844, 5.7.2 — lâmina de 2/3 do diâmetro interno)
        public int? HorizontalConductorInternalDiameterMm { get; init; }
        public double? HorizontalConductorCapacityLitersPerMinute { get; init; }
    }

    public static class RainwaterCalculator
    {
        private static readonly (double WidthMm, double HeightMm)[] CommercialRectangularGutters =
        {
            (100, 75),
            (125, 80),
            (150, 100),
            (200, 100),
            (200, 150),
            (250, 150),
            (300, 150),
            (300, 200),
            (400, 200),
            (500, 250),
            (600, 300)
        };

        private static readonly double[] CommercialSemicircularDiametersMm =
        {
            100, 125, 150, 200, 250, 300, 400
        };

        private static readonly int[] CommercialDownspoutDiametersMm =
        {
            75, 100, 150, 200, 250, 300
        };

        public static RainwaterResult Calculate(RainwaterInput input)
        {
            if (input.IntensityMmPerHour <= 0)
                throw new ArgumentException("A intensidade pluviométrica deve ser maior que zero.");
            if (input.RoofWidthMeters <= 0 || input.RoofProjectionMeters <= 0)
                throw new ArgumentException("As dimensões da cobertura devem ser maiores que zero.");
            if (input.GutterSlopePercent <= 0)
                throw new ArgumentException("A declividade da calha deve ser maior que zero.");

            int downspouts = Math.Max(1, input.DownspoutCount);
            double n = GetManningN(input.Material);
            double slope = input.GutterSlopePercent / 100.0; // Converte % para m/m

            // 1. Área de Contribuição (ABNT NBR 10844 - Item 5.3)
            double roofArea = (input.RoofProjectionMeters + (Math.Max(0, input.RoofHeightMeters) / 2.0)) * input.RoofWidthMeters;
            double wallContribution = 0.5 * Math.Max(0, input.InterceptingWallAreaM2);
            double totalAreaM2 = roofArea + wallContribution;

            // 2. Vazão de Projeto (Q = I * A / 60 em L/min)
            double flowLpm = (input.IntensityMmPerHour * totalAreaM2) / 60.0;
            double flowLps = flowLpm / 60.0;

            // 3. Dimensionamento / Verificação da Calha (Manning-Strickler)
            // NBR 10844, 5.5.6: saída a menos de 4 m de mudança de direção → multiplicar a vazão pela Tabela 1
            double bendFactor = GetOutletBendFactor(input.OutletBend);
            double gutterFlowLpm = flowLpm * bendFactor;
            string gutterDesc;
            double gutterCapLpm;
            double gutterVelocity;

            if (input.Shape == GutterShape.Rectangular)
            {
                if (input.ManualWidthMm > 0 && input.ManualHeightMm > 0)
                {
                    (gutterCapLpm, gutterVelocity) = ComputeRectangularCapacity(input.ManualWidthMm, input.ManualHeightMm, n, slope);
                    gutterDesc = $"Retangular {input.ManualWidthMm:F0} × {input.ManualHeightMm:F0} mm";
                }
                else
                {
                    (double w, double h) chosen = CommercialRectangularGutters[^1];
                    gutterCapLpm = 0;
                    gutterVelocity = 0;

                    foreach (var option in CommercialRectangularGutters)
                    {
                        var (cap, vel) = ComputeRectangularCapacity(option.WidthMm, option.HeightMm, n, slope);
                        chosen = option;
                        gutterCapLpm = cap;
                        gutterVelocity = vel;
                        if (cap >= gutterFlowLpm) break;
                    }

                    gutterDesc = $"Retangular {chosen.w:F0} × {chosen.h:F0} mm";
                }
            }
            else
            {
                if (input.ManualWidthMm > 0)
                {
                    (gutterCapLpm, gutterVelocity) = ComputeSemicircularCapacity(input.ManualWidthMm, n, slope);
                    gutterDesc = $"Semicircular DN {input.ManualWidthMm:F0} mm";
                }
                else
                {
                    double chosenD = CommercialSemicircularDiametersMm[^1];
                    gutterCapLpm = 0;
                    gutterVelocity = 0;

                    foreach (double d in CommercialSemicircularDiametersMm)
                    {
                        var (cap, vel) = ComputeSemicircularCapacity(d, n, slope);
                        chosenD = d;
                        gutterCapLpm = cap;
                        gutterVelocity = vel;
                        if (cap >= gutterFlowLpm) break;
                    }

                    gutterDesc = $"Semicircular DN {chosenD:F0} mm";
                }
            }

            double occupancy = gutterCapLpm > 0 ? (gutterFlowLpm / gutterCapLpm) * 100.0 : 100.0;
            bool meetsGutter = gutterCapLpm >= gutterFlowLpm;

            // 4. Dimensionamento dos Condutores Verticais (ABNT NBR 10844 - Mínimo DN 75)
            double flowPerDownspout = flowLpm / downspouts;
            int chosenDn = CommercialDownspoutDiametersMm[^1];
            double downspoutCap = 0;

            foreach (int dn in CommercialDownspoutDiametersMm)
            {
                double cap = ComputeDownspoutCapacity(dn, input.WaterDepthAtExitMm, input.DownspoutHeightMeters, input.ExitType);
                chosenDn = dn;
                downspoutCap = cap;
                if (cap >= flowPerDownspout) break;
            }

            // 5. Condutor horizontal (opcional) — NBR 10844, 5.7
            int? horizDn = null;
            double? horizCap = null;
            if (input.HorizontalConductorSlopePercent > 0)
            {
                var horiz = DimensionarCondutorHorizontal(flowLpm, GetManningN(input.HorizontalConductorMaterial), input.HorizontalConductorSlopePercent);
                horizDn = horiz.DiametroInternoMm;
                horizCap = horiz.CapacidadeLpm;
            }

            return new RainwaterResult
            {
                RegionName = input.RegionName,
                IntensityMmPerHour = input.IntensityMmPerHour,
                ContributionAreaM2 = totalAreaM2,
                DesignFlowLitersPerMinute = flowLpm,
                DesignFlowLitersPerSecond = flowLps,
                ManningRoughnessN = n,
                SelectedGutterDescription = gutterDesc,
                GutterMaxCapacityLitersPerMinute = gutterCapLpm,
                GutterOccupancyPercentage = occupancy,
                GutterVelocityMetersPerSecond = gutterVelocity,
                GutterMeetsRequirement = meetsGutter,
                DownspoutCount = downspouts,
                FlowPerDownspoutLitersPerMinute = flowPerDownspout,
                RequiredDownspoutDiameterMm = chosenDn,
                DownspoutMaxCapacityLitersPerMinute = downspoutCap,
                GutterOutletBendFactor = bendFactor,
                GutterDesignFlowLitersPerMinute = gutterFlowLpm,
                HorizontalConductorInternalDiameterMm = horizDn,
                HorizontalConductorCapacityLitersPerMinute = horizCap
            };
        }

        private static (double CapacityLpm, double VelocityMs) ComputeRectangularCapacity(
            double widthMm, double totalHeightMm, double n, double slope)
        {
            // Lâmina d'água útil = 75% da altura total (25% de borda livre de segurança)
            double b = widthMm / 1000.0;
            double y = (totalHeightMm * 0.75) / 1000.0;

            double areaS = b * y;
            double perimeterP = b + (2.0 * y);
            double hydraulicRadius = areaS / perimeterP;

            double velocityMs = (1.0 / n) * Math.Pow(hydraulicRadius, 2.0 / 3.0) * Math.Sqrt(slope);
            double capacityLpm = 60000.0 * areaS * velocityMs;

            return (capacityLpm, velocityMs);
        }

        private static (double CapacityLpm, double VelocityMs) ComputeSemicircularCapacity(
            double diameterMm, double n, double slope)
        {
            // Meia seção plena (padrão NBR 10844 para calhas semicirculares)
            double d = diameterMm / 1000.0;
            double areaS = (Math.PI * d * d) / 8.0;
            double perimeterP = (Math.PI * d) / 2.0;
            double hydraulicRadius = d / 4.0;

            double velocityMs = (1.0 / n) * Math.Pow(hydraulicRadius, 2.0 / 3.0) * Math.Sqrt(slope);
            double capacityLpm = 60000.0 * areaS * velocityMs;

            return (capacityLpm, velocityMs);
        }

        private static double ComputeDownspoutCapacity(
            int diameterMm, double waterDepthMm, double heightMeters, DownspoutExitType exitType)
        {
            double hWater = Math.Max(15.0, waterDepthMm);
            double hPipe = Math.Max(1.0, heightMeters);

            // Formulação calibrada pelos ábacos da ABNT NBR 10844 (Figuras 3 e 4)
            double baseCapacity = 0.000377 * Math.Pow(diameterMm, 2.5) * Math.Sqrt(hWater) * Math.Pow(hPipe / 3.0, 0.15);
            return exitType == DownspoutExitType.Funnel ? baseCapacity * 1.28 : baseCapacity;
        }

        /// <summary>Coeficientes multiplicativos da vazão de projeto (NBR 10844, Tabela 1).</summary>
        public static double GetOutletBendFactor(GutterOutletBendCondition condicao) => condicao switch
        {
            GutterOutletBendCondition.CantoRetoAMenosDe2m => 1.20,
            GutterOutletBendCondition.CantoRetoEntre2e4m => 1.10,
            GutterOutletBendCondition.CantoArredondadoAMenosDe2m => 1.10,
            GutterOutletBendCondition.CantoArredondadoEntre2e4m => 1.05,
            _ => 1.0
        };

        /// <summary>Diâmetros internos da Tabela 4 da NBR 10844 (mm).</summary>
        public static readonly int[] DiametrosCondutorHorizontalMm = { 50, 75, 100, 125, 150, 200, 250, 300 };

        /// <summary>
        /// Capacidade de condutor horizontal circular com lâmina de 2/3 do diâmetro interno (NBR 10844, 5.7.2),
        /// pela fórmula de Manning-Strickler com K = 60.000 — reproduz a Tabela 4 da norma.
        /// </summary>
        public static double CapacidadeCondutorHorizontalLpm(double diametroInternoMm, double n, double declividadePercent)
        {
            double d = diametroInternoMm / 1000.0;
            double y = 2.0 * d / 3.0;
            double theta = 2.0 * Math.Acos(1.0 - 2.0 * y / d);               // ângulo central molhado (rad)
            double area = d * d / 8.0 * (theta - Math.Sin(theta));
            double perimetro = d * theta / 2.0;
            double rh = area / perimetro;
            return 60000.0 * area / n * Math.Pow(rh, 2.0 / 3.0) * Math.Sqrt(declividadePercent / 100.0);
        }

        /// <summary>
        /// Menor diâmetro da Tabela 4 que atende à vazão. Declividade mínima de 0,5% (5.7.1).
        /// </summary>
        public static (int DiametroInternoMm, double CapacidadeLpm) DimensionarCondutorHorizontal(double vazaoLpm, double n, double declividadePercent)
        {
            if (declividadePercent < 0.5)
                throw new ArgumentException("NBR 10844 (5.7.1): a declividade mínima dos condutores horizontais é 0,5%.");

            foreach (int dn in DiametrosCondutorHorizontalMm)
            {
                double cap = CapacidadeCondutorHorizontalLpm(dn, n, declividadePercent);
                if (cap >= vazaoLpm) return (dn, cap);
            }

            throw new InvalidOperationException(
                $"Vazão de {vazaoLpm:F0} L/min excede o maior condutor horizontal tabelado (DI 300 mm) a {declividadePercent:F1}%: dividir a área de contribuição.");
        }

        public static double GetManningN(GutterMaterial material) => material switch
        {
            GutterMaterial.PvcOrMetal => 0.011,
            GutterMaterial.CastIronOrSmoothConcrete => 0.012,
            GutterMaterial.CeramicOrRoughConcrete => 0.013,
            GutterMaterial.UnplasteredBrick => 0.015,
            _ => 0.011
        };
    }
}