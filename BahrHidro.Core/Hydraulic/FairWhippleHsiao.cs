using System;

namespace BahrHidro.Core.Hydraulic
{
    public enum MetodoPerdaCarga { DarcyWeisbach = 0, FairWhippleHsiao = 1 }

    public enum MaterialFwh { Plastico = 0, CobreLatao = 1, AcoGalvanizado = 2 }

    /// <summary>
    /// Perda de carga unitária pela fórmula empírica de Fair-Whipple-Hsiao (a usada na prática de projeto de água predial no Brasil),
    /// com Q em L/s, D (diâmetro interno) em mm e J em kPa/m:
    ///   plásticos e cobre/latão: J = 8,69·10⁶ · Q^1,75 · D^-4,75
    ///   aço galvanizado:         J = 20,2·10⁶ · Q^1,88 · D^-4,88
    /// Constantes usuais da literatura (Macintyre) — conferir com o texto da NBR 5626 antes de uso em projeto legal.
    /// </summary>
    public static class FairWhippleHsiao
    {
        private const double Kpa = 9.80665; // 1 m.c.a. = 9,80665 kPa

        public static double PerdaUnitariaKpaPorM(double vazaoLs, double diametroInternoMm, MaterialFwh material = MaterialFwh.Plastico)
        {
            if (!double.IsFinite(vazaoLs) || vazaoLs <= 0) throw new ArgumentException("A vazão deve ser positiva.");
            if (!double.IsFinite(diametroInternoMm) || diametroInternoMm <= 0) throw new ArgumentException("O diâmetro interno deve ser positivo.");
            return material == MaterialFwh.AcoGalvanizado
                ? 20.2e6 * Math.Pow(vazaoLs, 1.88) * Math.Pow(diametroInternoMm, -4.88)
                : 8.69e6 * Math.Pow(vazaoLs, 1.75) * Math.Pow(diametroInternoMm, -4.75);
        }

        /// <summary>Perda unitária em m.c.a. por metro de tubo.</summary>
        public static double PerdaUnitariaMcaPorM(double vazaoLs, double diametroInternoMm, MaterialFwh material = MaterialFwh.Plastico)
            => PerdaUnitariaKpaPorM(vazaoLs, diametroInternoMm, material) / Kpa;
    }
}
