using System;
using BahrHidro.Core.Routing;

namespace BahrHidro.Core.Hydraulic
{
    /// <summary>
    /// Rugosidade absoluta típica por material (mm), para Darcy-Weisbach. Valores usuais de literatura
    /// (PVC/CPVC/cobre ≈ 0,0015; PPR/PEX/PEAD ≈ 0,007; aço galvanizado novo ≈ 0,15). Dado do fabricante prevalece.
    /// Antes todo trecho extraído do Revit recebia 0,001 mm, qualquer que fosse o material.
    /// </summary>
    public static class RugosidadeMaterial
    {
        public const double PadraoMm = 0.0015;

        public static double Mm(params string?[] nomes)
        {
            string n = ClassificadorRegistro.Normalizar(string.Join(" ", nomes));
            if (n.Length == 0) return PadraoMm;
            if (n.Contains("galvaniz") || n.Contains("ferro") || n.Contains("aco carbono") || n.Contains("steel")) return 0.15;
            if (n.Contains("cpvc")) return 0.0015;
            if (n.Contains("ppr") || n.Contains("pex") || n.Contains("pead") || n.Contains("polipropileno") || n.Contains("polietileno") || n.Contains("multicamada")) return 0.007;
            if (n.Contains("cobre") || n.Contains("copper") || n.Contains("latao") || n.Contains("brass")) return 0.0015;
            return PadraoMm; // PVC e desconhecido
        }

        /// <summary>Material para a fórmula de Fair-Whipple-Hsiao.</summary>
        public static MaterialFwh MaterialParaFwh(params string?[] nomes)
        {
            string n = ClassificadorRegistro.Normalizar(string.Join(" ", nomes));
            if (n.Contains("galvaniz") || n.Contains("ferro") || n.Contains("steel")) return MaterialFwh.AcoGalvanizado;
            if (n.Contains("cobre") || n.Contains("copper") || n.Contains("latao") || n.Contains("brass")) return MaterialFwh.CobreLatao;
            return MaterialFwh.Plastico;
        }
    }
}
