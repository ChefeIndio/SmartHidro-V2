using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Classification
{
    /// <summary>
    /// Disciplina hidrossanitária resolvida de forma inequívoca.
    /// A camada Revit deve resolver primeiro pela MEPSystemClassification e
    /// usar a classificação por nome apenas como fallback.
    /// </summary>
    public enum DisciplinaHidraulica
    {
        Indefinida = 0,
        AguaFria,
        AguaQuente,
        Esgoto,
        Ventilacao,
        Pluvial
    }

    /// <summary>
    /// Classificação de sistemas por NOME baseada em palavras inteiras (tokens),
    /// e não em substrings soltas. Corrige o bug em que "Domestic Cold Water",
    /// "Água Fria Residencial" ou "Água Fria - Pressurizada" eram classificados
    /// como esgoto por conterem as letras "es", e "AF Nível 1" como ventilação
    /// por conter "ve" (em "nível").
    /// </summary>
    public static class SistemaHidraulicoClassifier
    {
        // Prefixos: casam com o INÍCIO de uma palavra (ex.: "sanit" casa "sanitário" e "sanitary").
        // Palavras exatas: só casam com a palavra inteira (ex.: "af", "es", "ve" como códigos).
        private sealed record Regra(DisciplinaHidraulica Disciplina, string[] Prefixos, string[] PalavrasExatas);

        // A ORDEM define a prioridade quando um nome contém termos de mais de uma disciplina:
        // "Ventilação Sanitária" deve ser Ventilação; "Storm Drain" deve ser Pluvial.
        private static readonly Regra[] Regras =
        {
            new(DisciplinaHidraulica.AguaQuente,
                new[] { "quente", "hot", "aquec", "boiler", "recircul", "calient" },
                new[] { "aq", "caq", "dhw", "hw", "hwr" }),

            new(DisciplinaHidraulica.Ventilacao,
                new[] { "ventil", "vent" },
                new[] { "ve", "cv", "vtl" }),

            new(DisciplinaHidraulica.Pluvial,
                new[] { "pluvia", "chuva", "storm", "rain" },
                new[] { "ap", "apl", "cp" }),

            new(DisciplinaHidraulica.Esgoto,
                new[] { "esgoto", "sanit", "waste", "servida", "cloac", "soil", "desag", "sewer", "sewag" },
                new[] { "es", "esg", "tq", "eg", "sw", "drain" }),

            new(DisciplinaHidraulica.AguaFria,
                new[] { "fria", "frio", "cold", "potavel", "potable", "barrilete", "alimentador" },
                new[] { "af", "caf", "dcw", "cw" })
        };

        /// <summary>
        /// Classifica uma ou mais strings (nome do sistema, nome do tipo, abreviação...).
        /// Retorna <see cref="DisciplinaHidraulica.Indefinida"/> quando nada casa —
        /// o chamador decide o que fazer, em vez de assumir Água Fria silenciosamente.
        /// </summary>
        public static DisciplinaHidraulica ClassificarPorNome(params string?[] textos)
        {
            var palavras = Tokenizar(string.Join(" ", textos.Where(t => !string.IsNullOrWhiteSpace(t))));
            if (palavras.Count == 0) return DisciplinaHidraulica.Indefinida;

            foreach (var regra in Regras)
            {
                if (palavras.Any(p => regra.PalavrasExatas.Contains(p, StringComparer.Ordinal)))
                    return regra.Disciplina;

                if (palavras.Any(p => regra.Prefixos.Any(pref => p.StartsWith(pref, StringComparison.Ordinal))))
                    return regra.Disciplina;
            }

            return DisciplinaHidraulica.Indefinida;
        }

        /// <summary>Código curto de disciplina usado nas cores e legendas (AF, AQ, ES, VE, AP).</summary>
        public static string CodigoDisciplina(DisciplinaHidraulica d) => d switch
        {
            DisciplinaHidraulica.AguaQuente => "AQ",
            DisciplinaHidraulica.Esgoto => "ES",
            DisciplinaHidraulica.Ventilacao => "VE",
            DisciplinaHidraulica.Pluvial => "AP",
            _ => "AF"
        };

        /// <summary>Prefixo de coluna/prumada (CAF, CAQ, TQ, CV, AP).</summary>
        public static string PrefixoColuna(DisciplinaHidraulica d) => d switch
        {
            DisciplinaHidraulica.AguaQuente => "CAQ",
            DisciplinaHidraulica.Esgoto => "TQ",
            DisciplinaHidraulica.Ventilacao => "CV",
            DisciplinaHidraulica.Pluvial => "AP",
            _ => "CAF"
        };

        /// <summary>
        /// Normaliza (sem acentos, minúsculas) e quebra em palavras alfanuméricas.
        /// "Água Fria - Nível 1" → ["agua", "fria", "nivel", "1"].
        /// </summary>
        public static List<string> Tokenizar(string? texto)
        {
            var resultado = new List<string>();
            if (string.IsNullOrWhiteSpace(texto)) return resultado;

            string semAcento = RemoverAcentos(texto).ToLowerInvariant();
            var atual = new StringBuilder();
            foreach (char c in semAcento)
            {
                if (char.IsLetterOrDigit(c))
                {
                    atual.Append(c);
                }
                else if (atual.Length > 0)
                {
                    resultado.Add(atual.ToString());
                    atual.Clear();
                }
            }
            if (atual.Length > 0) resultado.Add(atual.ToString());
            return resultado;
        }

        public static string RemoverAcentos(string texto)
        {
            var normalized = texto.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
    }
}
