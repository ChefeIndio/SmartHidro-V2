using System;

namespace BahrHidro.Core.Hydraulic.Sewer
{
    public sealed record SewerSizingResult(
        int TotalUhc,
        int RequiredDiameterMm,
        double MinimumSlopePercentage,
        string ComponentType, // Ramal de Esgoto ou Subcoletor / Coletor Predial
        double TotalUhcExact = 0
    );

    public static class SewerCalculator
    {
        /// <summary>
        /// Dimensiona um trecho horizontal pela soma de UHC (ABNT NBR 8160:1999).
        ///
        /// Auditoria C10: até 160 UHC usa a Tabela 5 (ramais de esgoto); acima disso, a Tabela 7
        /// (subcoletores e coletor predial) na declividade informada. A versão anterior aplicava
        /// limites inexistentes na norma ("≤ 620 UHC → DN 150") e devolvia DN 200 para qualquer carga
        /// maior — agora o excesso gera NormativeLimitException.
        /// </summary>
        /// <param name="totalUhc">Soma das UHC (aceita frações, ex.: bebedouro = 0,5).</param>
        /// <param name="minimumFixtureDiameter">Maior DN mínimo de ramal de descarga entre os aparelhos ligados.</param>
        /// <param name="subcollectorSlopePercent">Declividade adotada caso o trecho caia na Tabela 7.</param>
        public static SewerSizingResult CalculateBranch(double totalUhc, int minimumFixtureDiameter, double subcollectorSlopePercent = 1.0)
        {
            if (!double.IsFinite(totalUhc) || totalUhc <= 0)
                throw new ArgumentException("A UHC total deve ser maior que zero.");

            int dnMinimo = Math.Max(40, minimumFixtureDiameter);
            int diameter;
            double slope;
            string tipo;

            if (totalUhc <= 160)
            {
                diameter = Nbr8160Tabelas.DnRamalDeEsgoto(totalUhc, dnMinimo);
                slope = Nbr8160Tabelas.DeclividadeMinimaPercent(diameter);
                tipo = "Ramal de Esgoto (NBR 8160, Tabela 5)";
            }
            else
            {
                double declividade = Math.Max(subcollectorSlopePercent, 1.0); // DN 100/150 não admitem 0,5%
                diameter = Math.Max(Nbr8160Tabelas.DnSubcoletor(totalUhc, declividade), dnMinimo);
                slope = declividade;
                tipo = $"Subcoletor / Coletor Predial (NBR 8160, Tabela 7, i = {declividade:0.##}%)";
            }

            return new SewerSizingResult((int)Math.Ceiling(totalUhc), diameter, slope, tipo, totalUhc);
        }
    }
}
