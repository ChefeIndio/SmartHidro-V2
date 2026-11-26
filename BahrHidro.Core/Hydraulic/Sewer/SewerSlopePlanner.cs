using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Sewer
{
    /// <summary>Junção da rede de esgoto (conexão, emenda tubo-tubo, saída de aparelho ou ponta livre).</summary>
    public sealed record JuncaoEsgoto(string Id, double CotaAtualM, bool Fixa = false);

    /// <summary>Trecho entre duas junções. Verticais preservam o desnível original; horizontais recebem caimento.</summary>
    public sealed record TrechoEsgoto(string Id, string JuncaoA, string JuncaoB, double ComprimentoHorizontalM, double DeclividadeMinimaPercent, bool Vertical = false);

    public sealed record TrechoPlanejado(string Id, string JuncaoMontante, string JuncaoJusante, double CotaMontanteM, double CotaJusanteM, double DeclividadeResultantePercent);

    public sealed record PlanoCaimento(
        IReadOnlyDictionary<string, double> CotaAlvoPorJuncao,
        IReadOnlyDictionary<string, double> DeslocamentoPorJuncao,
        IReadOnlyList<TrechoPlanejado> Trechos,
        IReadOnlyList<string> Alertas);

    /// <summary>
    /// Planejamento de caimento da rede de esgoto (NBR 8160 4.2.3.2: 2% até DN 75, 1% a partir de DN 100).
    ///
    /// Auditoria C11: a rotina anterior baixava sempre a extremidade "b" de cada tubo isoladamente —
    /// sentido arbitrário (podia dar caimento contra o fluxo), trechos a jusante sem acompanhar (degraus)
    /// e conexões desfeitas. Aqui:
    ///   1) o sentido do fluxo é obtido por busca em largura a partir da SAÍDA (coletor / caixa de inspeção);
    ///   2) as cotas-alvo são calculadas de montante para jusante: cada junção fica, no máximo, na cota da
    ///      junção a montante menos i·L (horizontais) ou menos o desnível original (verticais);
    ///   3) nenhuma junção sobe (a cota existente só é mantida ou rebaixada);
    ///   4) junções fixas (saída de aparelho) não são movidas; conflitos são relatados.
    /// O resultado é aplicado no Revit movendo cada junção como um todo, o que preserva as ligações.
    /// </summary>
    public static class SewerSlopePlanner
    {
        public static PlanoCaimento Planejar(
            IReadOnlyList<JuncaoEsgoto> juncoes,
            IReadOnlyList<TrechoEsgoto> trechos,
            string juncaoSaida,
            double rebaixamentoMaximoM = 1.50)
        {
            var porId = juncoes.ToDictionary(j => j.Id);
            if (!porId.ContainsKey(juncaoSaida))
                throw new ArgumentException($"Junção de saída '{juncaoSaida}' não existe na rede.");

            var alertas = new List<string>();
            var vizinhos = juncoes.ToDictionary(j => j.Id, _ => new List<TrechoEsgoto>());
            foreach (var t in trechos)
            {
                if (!porId.ContainsKey(t.JuncaoA) || !porId.ContainsKey(t.JuncaoB))
                    throw new ArgumentException($"Trecho '{t.Id}' referencia junção inexistente.");
                vizinhos[t.JuncaoA].Add(t);
                vizinhos[t.JuncaoB].Add(t);
            }

            // 1) Orientação: BFS a partir da saída. O pai de cada junção é a junção a jusante.
            var jusanteDe = new Dictionary<string, (string Junta, TrechoEsgoto Trecho)>();
            var ordem = new List<string> { juncaoSaida };
            var visitados = new HashSet<string> { juncaoSaida };
            var fila = new Queue<string>();
            fila.Enqueue(juncaoSaida);
            var trechosArvore = new HashSet<string>();

            while (fila.Count > 0)
            {
                string atual = fila.Dequeue();
                foreach (var t in vizinhos[atual])
                {
                    string outra = t.JuncaoA == atual ? t.JuncaoB : t.JuncaoA;
                    if (visitados.Add(outra))
                    {
                        jusanteDe[outra] = (atual, t);
                        trechosArvore.Add(t.Id);
                        ordem.Add(outra);
                        fila.Enqueue(outra);
                    }
                }
            }

            foreach (var t in trechos.Where(t => !trechosArvore.Contains(t.Id)))
            {
                bool ligado = visitados.Contains(t.JuncaoA) && visitados.Contains(t.JuncaoB);
                alertas.Add(ligado
                    ? $"Trecho '{t.Id}' fecha um anel na rede: caimento não planejado (redes de esgoto devem ser ramificadas)."
                    : $"Trecho '{t.Id}' não está ligado à saída '{juncaoSaida}': verifique conexões desfeitas.");
            }

            // 2) Cotas-alvo de montante para jusante (ordem BFS invertida = mais distantes primeiro)
            var montantesDe = jusanteDe.GroupBy(kv => kv.Value.Junta).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList());
            var cotaAlvo = new Dictionary<string, double>();

            for (int i = ordem.Count - 1; i >= 0; i--)
            {
                string id = ordem[i];
                double cota = porId[id].CotaAtualM;

                if (montantesDe.TryGetValue(id, out var montantes))
                {
                    foreach (string m in montantes)
                    {
                        var trecho = jusanteDe[m].Trecho;
                        double exigida = trecho.Vertical
                            ? cotaAlvo[m] - Math.Abs(porId[m].CotaAtualM - porId[id].CotaAtualM)
                            : cotaAlvo[m] - trecho.ComprimentoHorizontalM * trecho.DeclividadeMinimaPercent / 100.0;
                        cota = Math.Min(cota, exigida);
                    }
                }

                if (porId[id].Fixa && cota < porId[id].CotaAtualM - 0.001)
                {
                    alertas.Add($"Junção fixa '{id}' precisaria baixar {(porId[id].CotaAtualM - cota) * 100:F1} cm para manter o caimento a montante: mantida, revise o traçado.");
                    cota = porId[id].CotaAtualM;
                }
                cotaAlvo[id] = Math.Round(cota, 4);
            }

            foreach (string id in juncoes.Select(j => j.Id).Where(id => !cotaAlvo.ContainsKey(id)))
                cotaAlvo[id] = porId[id].CotaAtualM; // desconectadas: não mexer

            var deslocamento = cotaAlvo.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value - porId[kv.Key].CotaAtualM, 4));

            foreach (var kv in deslocamento.Where(kv => -kv.Value > rebaixamentoMaximoM))
                alertas.Add($"Junção '{kv.Key}' rebaixada {-kv.Value:F2} m (acima do limite de {rebaixamentoMaximoM:F2} m): verifique entreforro, laje e cota da caixa de inspeção.");

            // 3) Verificação final por trecho
            var planejados = new List<TrechoPlanejado>();
            foreach (var t in trechos.Where(t => trechosArvore.Contains(t.Id)))
            {
                bool aJusante = jusanteDe.TryGetValue(t.JuncaoA, out var ja) && ja.Trecho.Id == t.Id;
                string mont = aJusante ? t.JuncaoA : t.JuncaoB;
                string jus = aJusante ? t.JuncaoB : t.JuncaoA;
                double zm = cotaAlvo[mont], zj = cotaAlvo[jus];
                double dec = t.Vertical || t.ComprimentoHorizontalM < 1e-6 ? 0.0 : (zm - zj) / t.ComprimentoHorizontalM * 100.0;
                planejados.Add(new TrechoPlanejado(t.Id, mont, jus, zm, zj, Math.Round(dec, 3)));

                if (!t.Vertical && dec + 1e-6 < t.DeclividadeMinimaPercent)
                    alertas.Add($"Trecho '{t.Id}' ficou com {dec:F2}% (mínimo {t.DeclividadeMinimaPercent:F1}%) por causa de junção fixa a jusante.");
            }

            return new PlanoCaimento(cotaAlvo, deslocamento, planejados, alertas);
        }
    }
}
