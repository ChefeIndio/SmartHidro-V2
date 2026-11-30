using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Routing
{
    /// <summary>Continuidade das prumadas do traçado multi-pavimento e o esquema vertical (diagrama) gerado do Core.</summary>
    public static class EsquemaVertical
    {
        private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;


        private static bool Vertical(SegmentoTracado s)
            => s.Pontos.Count >= 2 && s.Pontos.All(p => Math.Abs(p.X - s.Pontos[0].X) < 1e-6 && Math.Abs(p.Y - s.Pontos[0].Y) < 1e-6);

        /// <summary>
        /// Valida a continuidade vertical: cada coluna é realmente vertical; o topo encosta no barrilete ou em outra peça; o pé encosta em um
        /// trecho do pavimento servido; duas colunas não ocupam o mesmo eixo com trechos sobrepostos. Devolve mensagens (lista vazia = ok).
        /// </summary>
        public static IReadOnlyList<string> ValidarContinuidade(ResultadoMultiPiso r)
        {
            ArgumentNullException.ThrowIfNull(r);
            var msgs = new List<string>();
            var segs = r.Plano.Segmentos;
            var colunas = segs.Where(s => s.Rotulo.StartsWith("Coluna", StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var c in colunas)
            {
                if (!Vertical(c)) { msgs.Add($"'{c.Rotulo}' não é vertical (X/Y mudam ao longo da coluna)."); continue; }
                var topo = c.Pontos.OrderByDescending(p => p.Z).First(); var pe = c.Pontos.OrderBy(p => p.Z).First();
                if (!Toca(segs, c, topo)) msgs.Add($"'{c.Rotulo}': o topo ({Fmt(topo)}) não encosta em nenhum trecho do barrilete ou da coluna acima.");
                if (!Toca(segs, c, pe)) msgs.Add($"'{c.Rotulo}': o pé ({Fmt(pe)}) não encosta em nenhum trecho do pavimento servido.");
            }

            for (int i = 0; i < colunas.Count; i++)
                for (int j = i + 1; j < colunas.Count; j++)
                {
                    if (!Vertical(colunas[i]) || !Vertical(colunas[j])) continue;
                    var a = colunas[i].Pontos[0]; var b = colunas[j].Pontos[0];
                    if (Math.Abs(a.X - b.X) > 0.01 || Math.Abs(a.Y - b.Y) > 0.01) continue;
                    double lo = Math.Max(colunas[i].Pontos.Min(p => p.Z), colunas[j].Pontos.Min(p => p.Z));
                    double hi = Math.Min(colunas[i].Pontos.Max(p => p.Z), colunas[j].Pontos.Max(p => p.Z));
                    if (hi - lo > 0.01) msgs.Add($"'{colunas[i].Rotulo}' e '{colunas[j].Rotulo}' ocupam o mesmo eixo vertical e se sobrepõem em {(hi - lo).ToString("F2", Pt)} m.");
                }
            return msgs;
        }

        private static string Fmt(Ponto3 p) => $"{p.X.ToString("F2", Pt)}; {p.Y.ToString("F2", Pt)}; {p.Z.ToString("F2", Pt)}";

        private static bool Toca(IReadOnlyList<SegmentoTracado> segs, SegmentoTracado exceto, Ponto3 p)
        {
            foreach (var s in segs)
            {
                if (ReferenceEquals(s, exceto)) continue;
                for (int i = 1; i < s.Pontos.Count; i++)
                    if (VerificadorColisoes.DistanciaSegmentos(p, p, s.Pontos[i - 1], s.Pontos[i], out _) < 0.01) return true;
            }
            return false;
        }

        /// <summary>
        /// Esquema vertical em SVG: pavimentos (cota do piso e do ramal), barrilete na cota da caixa e uma linha por coluna
        /// (azul = compartilhada, vermelha = descarga exclusiva), com DN e cotas. Não é desenho de obra: serve para conferir a distribuição.
        /// </summary>
        public static string GerarSvg(ResultadoMultiPiso r)
        {
            ArgumentNullException.ThrowIfNull(r);
            var colunas = r.Plano.Segmentos.Where(s => Vertical(s) && s.Pontos.Count >= 2 && (s.Rotulo.StartsWith("Coluna", StringComparison.OrdinalIgnoreCase) || s.Rotulo.Contains("exclusiva", StringComparison.OrdinalIgnoreCase))).ToList();
            double zMin = Math.Min(r.Pavimentos.Min(p => p.CotaPisoM), colunas.Count > 0 ? colunas.Min(c => c.Pontos.Min(p => p.Z)) : double.MaxValue) - 0.3;
            double zMax = r.CotaBarrileteM + 0.8;
            const double W = 760, margemE = 150, margemD = 40, topo = 40, escala = 90; // px por metro
            double H = topo + (zMax - zMin) * escala + 30;
            double Y(double z) => topo + (zMax - z) * escala;
            double larguraCol = colunas.Count > 0 ? (W - margemE - margemD) / (colunas.Count + 1) : 100;

            var sb = new StringBuilder();
            sb.Append(string.Format(Inv, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{0:F0}\" height=\"{1:F0}\" viewBox=\"0 0 {0:F0} {1:F0}\" font-family=\"sans-serif\" font-size=\"11\">", W, H));
            sb.Append(string.Format(Inv, "<rect width=\"{0:F0}\" height=\"{1:F0}\" fill=\"white\"/>", W, H));
            sb.Append("<text x=\"10\" y=\"20\" font-size=\"14\" font-weight=\"bold\">Esquema vertical - Smart Hidro</text>");

            foreach (var p in r.Pavimentos.OrderBy(p => p.CotaPisoM))
            {
                sb.Append(string.Format(Inv, "<line x1=\"{0:F0}\" y1=\"{1:F1}\" x2=\"{2:F0}\" y2=\"{1:F1}\" stroke=\"#999\" stroke-dasharray=\"6 4\"/>", margemE - 20, Y(p.CotaPisoM), W - margemD));
                sb.Append(string.Format(Inv, "<text x=\"10\" y=\"{0:F1}\">{1} - piso {2}</text>", Y(p.CotaPisoM) - 3, Esc(p.Nome), p.CotaPisoM.ToString("F2", Pt)));
                sb.Append(string.Format(Inv, "<line x1=\"{0:F0}\" y1=\"{1:F1}\" x2=\"{2:F0}\" y2=\"{1:F1}\" stroke=\"#4a8\" stroke-dasharray=\"2 3\"/>", margemE - 20, Y(p.CotaRamalM), W - margemD));
                sb.Append(string.Format(Inv, "<text x=\"10\" y=\"{0:F1}\" fill=\"#285\">ramal {1}</text>", Y(p.CotaRamalM) + 11, p.CotaRamalM.ToString("F2", Pt)));
            }

            sb.Append(string.Format(Inv, "<line x1=\"{0:F0}\" y1=\"{1:F1}\" x2=\"{2:F0}\" y2=\"{1:F1}\" stroke=\"#06c\" stroke-width=\"4\"/>", margemE, Y(r.CotaBarrileteM), W - margemD));
            sb.Append(string.Format(Inv, "<text x=\"{0:F0}\" y=\"{1:F1}\">Barrilete {2} (caixa d'água em {3}; {4})</text>", margemE, Y(r.CotaBarrileteM) - 8, r.CotaBarrileteM.ToString("F2", Pt), Esc(r.Caixa.Origem.ToString()), Esc(r.ModoAdotado.ToString())));

            for (int i = 0; i < colunas.Count; i++)
            {
                var c = colunas[i];
                double x = margemE + larguraCol * (i + 1);
                bool vd = c.Rotulo.Contains("exclusiva", StringComparison.OrdinalIgnoreCase);
                double z1 = c.Pontos.Max(p => p.Z), z0 = c.Pontos.Min(p => p.Z);
                sb.Append(string.Format(Inv, "<line x1=\"{0:F1}\" y1=\"{1:F1}\" x2=\"{0:F1}\" y2=\"{2:F1}\" stroke=\"{3}\" stroke-width=\"3\"/>", x, Y(z1), Y(z0), vd ? "#c22" : "#06c"));
                sb.Append(string.Format(Inv, "<text x=\"{0:F1}\" y=\"{1:F1}\" text-anchor=\"middle\">{2}</text>", x, Y(z1) + 14, Esc($"DN {c.DiametroMm.ToString("F0", Pt)}")));
                sb.Append(string.Format(Inv, "<text x=\"{0:F1}\" y=\"{1:F1}\" text-anchor=\"middle\" font-size=\"9\">{2}</text>", x, Y(z0) + 12, Esc(c.Rotulo.Length > 26 ? c.Rotulo[..26] : c.Rotulo)));
            }

            var msgs = ValidarContinuidade(r);
            sb.Append(string.Format(Inv, "<text x=\"10\" y=\"{0:F1}\" fill=\"{1}\">{2}</text>", H - 8, msgs.Count == 0 ? "#285" : "#c22",
                Esc(msgs.Count == 0 ? "Continuidade vertical: ok" : $"Continuidade vertical: {msgs.Count} ocorrência(s)")));
            sb.Append("</svg>");
            return sb.ToString();
        }

        private static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
    }
}
