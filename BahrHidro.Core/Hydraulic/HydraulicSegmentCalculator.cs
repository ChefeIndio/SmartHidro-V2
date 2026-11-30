
using System;

namespace BahrHidro.Core.Hydraulic
{
    public sealed record HydraulicSegmentResult(
        double FlowLitersPerSecond,
        double VelocityMetersPerSecond,
        double ReynoldsNumber,
        FlowRegime Regime,
        double FrictionFactor,
        double HeadLossMeters,
        double LocalLossMeters,
        double TotalHeadLossMeters);

    public static class HydraulicSegmentCalculator
    {
        /// <summary>
        /// Calcula os parâmetros hidráulicos de um trecho.
        ///
        /// Vazão: L/s
        /// Comprimento: m
        /// Diâmetro interno: mm
        /// Rugosidade absoluta: mm
        /// Viscosidade cinemática: m²/s
        /// Coeficiente K total: adimensional
        ///
        /// Perdas: m.c.a.
        /// </summary>
        public static HydraulicSegmentResult Calculate(
            double flowLitersPerSecond,
            double lengthMeters,
            double internalDiameterMm,
            double absoluteRoughnessMm,
            double kinematicViscosityM2s,
            double totalLossCoefficientK = 0)
            => Calculate(flowLitersPerSecond, lengthMeters, internalDiameterMm, absoluteRoughnessMm, kinematicViscosityM2s,
                totalLossCoefficientK, MetodoPerdaCarga.DarcyWeisbach, MaterialFwh.Plastico);

        /// <summary>
        /// Como o cálculo padrão, mas permite escolher o método da perda distribuída: Darcy-Weisbach (rugosidade) ou
        /// Fair-Whipple-Hsiao (empírica da NBR 5626). Nos dois casos a perda localizada é ΣK·V²/2g e o diâmetro é o INTERNO.
        /// No método FWH o "fator de atrito" devolvido é o equivalente (J·D·2g/V²), só para exibição.
        /// </summary>
        public static HydraulicSegmentResult Calculate(
            double flowLitersPerSecond,
            double lengthMeters,
            double internalDiameterMm,
            double absoluteRoughnessMm,
            double kinematicViscosityM2s,
            double totalLossCoefficientK,
            MetodoPerdaCarga metodo,
            MaterialFwh materialFwh)
        {
            if (!double.IsFinite(flowLitersPerSecond) || flowLitersPerSecond <= 0)
                throw new ArgumentException("A vazão deve ser positiva.");
            if (!double.IsFinite(lengthMeters) || lengthMeters < 0)
                throw new ArgumentException("O comprimento deve ser positivo ou zero.");
            if (!double.IsFinite(internalDiameterMm) || internalDiameterMm <= 0)
                throw new ArgumentException("O diâmetro interno deve ser positivo.");
            if (!double.IsFinite(absoluteRoughnessMm) || absoluteRoughnessMm < 0)
                throw new ArgumentException("A rugosidade não pode ser negativa.");
            if (!double.IsFinite(kinematicViscosityM2s) || kinematicViscosityM2s <= 0)
                throw new ArgumentException("A viscosidade deve ser positiva.");
            if (!double.IsFinite(totalLossCoefficientK) || totalLossCoefficientK < 0)
                throw new ArgumentException("O coeficiente K total deve ser positivo ou zero.");

            double velocity = PipeDiameterSelector.CalculateActualVelocity(flowLitersPerSecond, internalDiameterMm);
            ReynoldsResult reynolds = ReynoldsCalculator.Calculate(velocity, internalDiameterMm, kinematicViscosityM2s);

            double frictionFactor, distributedHeadLoss;
            if (metodo == MetodoPerdaCarga.FairWhippleHsiao)
            {
                double j = FairWhippleHsiao.PerdaUnitariaMcaPorM(flowLitersPerSecond, internalDiameterMm, materialFwh);
                distributedHeadLoss = j * lengthMeters;
                frictionFactor = j * (internalDiameterMm / 1000.0) * 2.0 * 9.80665 / (velocity * velocity);
            }
            else
            {
                frictionFactor = FrictionFactorCalculator.Calculate(reynolds.ReynoldsNumber, internalDiameterMm, absoluteRoughnessMm);
                distributedHeadLoss = HeadLossCalculator.CalculateDarcyWeisbach(lengthMeters, internalDiameterMm, velocity, frictionFactor);
            }

            double localHeadLoss = LocalLossCalculator.CalculateTotal(totalLossCoefficientK, velocity);

            return new HydraulicSegmentResult(
                flowLitersPerSecond, velocity, reynolds.ReynoldsNumber, reynolds.Regime, frictionFactor,
                distributedHeadLoss, localHeadLoss, distributedHeadLoss + localHeadLoss);
        }
    }
}
