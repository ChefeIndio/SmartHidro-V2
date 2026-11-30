using System;
using System.Collections.Generic;
using System.Linq;
using BahrHidro.Core.Hydraulic.Network;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// "Tubo 01, Tubo 02…" para cada tubo que o Construtor vai criar (uma perna de polilinha = um tubo), na ordem dos segmentos do plano,
    /// que já é a ordem de fluxo (caixa → barrilete → colunas → pavimentos). Mesma regra de corte do construtor: pernas &lt; 2 cm não viram tubo.
    /// </summary>
    public static class NomesTuboPlano
    {
        public const double PernaMinimaDeTuboM = 0.02;

        public static IReadOnlyList<IReadOnlyList<string>> Atribuir(PlanoDeTracado plano, int numeroInicial = 1, int? totalDoProjeto = null)
        {
            ArgumentNullException.ThrowIfNull(plano);
            var contagens = plano.Segmentos.Select(s =>
            {
                int n = 0;
                for (int i = 1; i < s.Pontos.Count; i++)
                    if (ComprimentoMinimoTrecho.Comprimento(s.Pontos[i - 1], s.Pontos[i]) >= PernaMinimaDeTuboM) n++;
                return n;
            }).ToList();
            int total = totalDoProjeto ?? (numeroInicial - 1 + contagens.Sum());

            var resultado = new List<IReadOnlyList<string>>();
            int numero = numeroInicial;
            foreach (int n in contagens)
            {
                var nomes = new List<string>();
                for (int i = 0; i < n; i++) nomes.Add(NomesTubo.Formatar(numero++, total));
                resultado.Add(nomes);
            }
            return resultado;
        }
    }
}
