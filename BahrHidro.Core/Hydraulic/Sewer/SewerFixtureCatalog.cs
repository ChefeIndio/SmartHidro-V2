using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Sewer
{
    public sealed record SewerFixture(string Name, double UhcValue, int MinimumDiameterMm);

    public static class SewerFixtureCatalog
    {
        /// <summary>
        /// Aparelhos da Tabela 3 da NBR 8160:1999 (fonte única: <see cref="Nbr8160Tabelas.Tabela3"/>).
        /// Auditoria C10: "Mictório (Válvula)" estava com 3 UHC / DN 50; a norma dá 6 UHC / DN 75.
        /// "Ralo Sifonado" não é aparelho da Tabela 3 — a caixa/ralo sifonado recebe as UHC dos aparelhos
        /// ligados a ele (ver Nbr8160Tabelas.DnCaixaSifonada).
        /// </summary>
        public static IReadOnlyList<SewerFixture> GetStandardFixtures()
        {
            return Nbr8160Tabelas.Tabela3
                .Select(a => new SewerFixture(a.Nome, a.Uhc, a.DnMinimoRamalDescarga))
                .ToList()
                .AsReadOnly();
        }
    }
}
