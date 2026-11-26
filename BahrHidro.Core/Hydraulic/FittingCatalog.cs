using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic
{
    public sealed record Fitting(string Name, double KValue);

    public static class FittingCatalog
    {
        public static IReadOnlyList<Fitting> GetStandardFittings()
        {
            return new List<Fitting>
            {
                new("Joelho 90°", 1.2),
                new("Joelho 45°", 0.4),
                new("Curva 90°", 0.4),
                new("Curva 45°", 0.2),
                new("Tê (Passagem Direta)", 0.9),
                new("Tê (Saída Lateral)", 1.3),
                new("Tê (Bilateral)", 1.8),
                new("Registro de Gaveta (Aberto)", 0.2),
                new("Registro de Pressão (Aberto)", 10.0),
                new("Válvula de Retenção", 2.5),
                new("Registro de Esfera (Aberto)", 0.1),
                new("Redução", 0.3),
                new("Entrada de Borda", 1.0),
                new("Saída de Tubulação", 1.0)
            }.AsReadOnly();
        }

        /// <summary>
        /// K da peça pelo nome (aceita o início do nome, ex.: "Registro de Gaveta"). Fonte única para a
        /// extração da rede no Revit (auditoria E4).
        /// </summary>
        public static double ObterK(string nome, double padrao)
            => GetStandardFittings().FirstOrDefault(f => f.Name.StartsWith(nome, StringComparison.OrdinalIgnoreCase))?.KValue ?? padrao;
    }
}