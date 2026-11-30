using System;
using System.Collections.Generic;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Comprimento mínimo de 0,15 m entre conexões. Quando o diâmetro cresce (25 → 40/50 mm) as peças ocupam mais do tubo e
    /// um trecho curto vira "Line is too short" no Revit. Aqui o trecho curto é alongado deslocando o restante da polilinha
    /// (ortogonal) ao longo do seu próprio eixo; as extremidades (aparelho, origem) nunca se movem.
    /// </summary>
    public static class ComprimentoMinimoTrecho
    {
        public const double MinimoM = 0.15;
        /// <summary>Perna junto ao conector do aparelho: só há joelho de um lado, então 0,10 m basta.</summary>
        public const double MinimoPontaAparelhoM = 0.10;

        public static double Comprimento(Ponto3 a, Ponto3 b)
            => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));

        /// <summary>Índices das pernas (i → i+1) mais curtas que o mínimo.</summary>
        public static List<int> Violacoes(IReadOnlyList<Ponto3> pontos, double minM = MinimoM)
        {
            var v = new List<int>();
            for (int i = 0; i + 1 < pontos.Count; i++)
                if (Comprimento(pontos[i], pontos[i + 1]) < minM - 1e-9) v.Add(i);
            return v;
        }

        /// <summary>Como <see cref="Violacoes(IReadOnlyList{Ponto3}, double)"/>, mas a 1ª perna (junto ao conector do aparelho) só precisa de <see cref="MinimoPontaAparelhoM"/>.</summary>
        public static List<int> ViolacoesComPontaDeAparelho(IReadOnlyList<Ponto3> pontos, bool iniciaNoAparelho, double minM = MinimoM)
        {
            var v = Violacoes(pontos, minM);
            if (iniciaNoAparelho && pontos.Count > 2 && v.Contains(0) && Comprimento(pontos[0], pontos[1]) >= MinimoPontaAparelhoM - 1e-9) v.Remove(0);
            return v;
        }

        public static List<Ponto3> Garantir(IReadOnlyList<Ponto3> entrada, double minM = MinimoM)
        {
            var p = new List<Ponto3>();
            foreach (var q in entrada)
                if (p.Count == 0 || Comprimento(p[^1], q) > 1e-6) p.Add(q);

            for (int guarda = 0; guarda < 200; guarda++)
            {
                var viol = Violacoes(p, minM);
                bool mudou = false;
                foreach (int k in viol)
                {
                    if (TentarAlongar(p, k, minM)) { mudou = true; break; }
                }
                if (!mudou) break;
            }
            return p;
        }

        private static (double X, double Y, double Z) Dir(Ponto3 a, Ponto3 b)
        {
            double l = Comprimento(a, b);
            return l < 1e-12 ? (0, 0, 0) : ((b.X - a.X) / l, (b.Y - a.Y) / l, (b.Z - a.Z) / l);
        }

        private static bool TentarAlongar(List<Ponto3> p, int k, double minM)
        {
            var v = Dir(p[k], p[k + 1]);
            double delta = minM - Comprimento(p[k], p[k + 1]);
            if (delta <= 1e-9) return false;

            // Opção A: desloca p[k+1..m] por +delta·v; a perna (m → m+1) paralela a v absorve a diferença.
            for (int m = k + 1; m + 1 < p.Count; m++)
            {
                var d = Dir(p[m], p[m + 1]);
                double dot = d.X * v.X + d.Y * v.Y + d.Z * v.Z;
                if (Math.Abs(Math.Abs(dot) - 1.0) > 1e-6) continue;
                double len = Comprimento(p[m], p[m + 1]);
                double novo = dot > 0 ? len - delta : len + delta;
                if (novo < minM - 1e-9) continue;
                for (int i = k + 1; i <= m; i++) p[i] = Mover(p[i], v, delta);
                return true;
            }

            // Opção B: desloca p[m'+1..k] por −delta·v; a perna (m' → m'+1) paralela a v absorve.
            for (int m = k - 1; m >= 0; m--)
            {
                var d = Dir(p[m], p[m + 1]);
                double dot = d.X * v.X + d.Y * v.Y + d.Z * v.Z;
                if (Math.Abs(Math.Abs(dot) - 1.0) > 1e-6) continue;
                double len = Comprimento(p[m], p[m + 1]);
                // p[m+1] anda −delta·v: a perna (m → m+1) muda de len para len − delta·dot... com dot = ±1
                double novo = dot > 0 ? len - delta : len + delta;
                if (novo < minM - 1e-9) continue;
                for (int i = m + 1; i <= k; i++) p[i] = Mover(p[i], v, -delta);
                return true;
            }
            return false;
        }

        private static Ponto3 Mover(Ponto3 q, (double X, double Y, double Z) v, double d)
            => new(q.X + v.X * d, q.Y + v.Y * d, q.Z + v.Z * d);
    }
}
