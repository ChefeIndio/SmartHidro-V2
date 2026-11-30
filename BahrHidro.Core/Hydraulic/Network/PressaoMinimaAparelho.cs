using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Network
{
    /// <summary>
    /// Pressão dinâmica mínima (m.c.a.) por tipo de ponto. A NBR 5626 fixa 10 kPa (≈ 1,0 m.c.a.) como mínimo geral; pontos como válvula de
    /// descarga e aquecedor/chuveiro com misturador costumam exigir mais, conforme o fabricante. Valores aqui são os ADOTADOS pelo plugin
    /// (conservadores) e devem ser substituídos pelo dado do fabricante do aparelho quando houver.
    /// Antes o dimensionamento usava um único mínimo para todos os pontos, ainda que o memorial falasse em 2,0 m.c.a. para chuveiros.
    /// </summary>
    public static class PressaoMinimaAparelho
    {
        public const double GeralMca = 1.0;
        public const double ValvulaDescargaMca = 1.5;   // ≈ 15 kPa
        public const double ChuveiroAquecedorMca = 2.0; // adotado no memorial do plugin

        public static double Mca(string? nomePonto)
        {
            var ap = CatalogoAparelhosAguaFria.Classificar(nomePonto);
            if (ap == null) return GeralMca;
            if (ReferenceEquals(ap, CatalogoAparelhosAguaFria.BaciaValvula) || ReferenceEquals(ap, CatalogoAparelhosAguaFria.MictorioValvula))
                return ValvulaDescargaMca;
            if (ReferenceEquals(ap, CatalogoAparelhosAguaFria.Chuveiro) || ReferenceEquals(ap, CatalogoAparelhosAguaFria.ChuveiroEletrico))
                return ChuveiroAquecedorMca;
            return GeralMca;
        }

        /// <summary>Mínimos específicos por nó de consumo (só os que superam o geral), prontos para <see cref="CriteriosRedeAgua.PressaoMinimaPorNo"/>.</summary>
        public static IReadOnlyDictionary<Guid, double> PorNos(IEnumerable<HydraulicNode> nos)
        {
            var d = new Dictionary<Guid, double>();
            foreach (var n in nos.Where(n => n.Type == HydraulicNodeType.ConsumptionPoint))
            {
                double p = Mca(n.Name);
                if (p > GeralMca) d[n.Id] = p;
            }
            return d;
        }
    }
}
