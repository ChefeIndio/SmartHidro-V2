using System;
using System.Collections.Generic;
using System.Linq;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Pós-processamento das polilinhas planas (U,V): alinha trechos quase colineares, remove desvios em "U" e deixa só
    /// os vértices das curvas. As extremidades (aparelho, origem) nunca se movem.
    /// </summary>
    public static class PosProcessadorTracado
    {
        /// <summary>
        /// Valores de U (e de V) que diferem menos que <paramref name="tolM"/> passam a ser iguais, de modo que dois trechos
        /// quase colineares (ex.: V = 1,000 e V = 1,015) viram um só. Valores "fixos" (aparelhos, origem) prevalecem.
        /// </summary>
        public static List<List<Ponto2>> AlinharCoordenadas(IReadOnlyList<IReadOnlyList<Ponto2>> polis, double tolM, IEnumerable<double>? fixasU = null, IEnumerable<double>? fixasV = null)
        {
            var mapU = MapaDeAlinhamento(polis.SelectMany(p => p.Select(q => q.U)), tolM, fixasU ?? Array.Empty<double>());
            var mapV = MapaDeAlinhamento(polis.SelectMany(p => p.Select(q => q.V)), tolM, fixasV ?? Array.Empty<double>());
            return polis.Select(p => p.Select(q => new Ponto2(mapU(q.U), mapV(q.V))).ToList()).ToList();
        }

        private static Func<double, double> MapaDeAlinhamento(IEnumerable<double> valores, double tol, IEnumerable<double> fixos)
        {
            var v = valores.OrderBy(x => x).ToList();
            var f = fixos.ToList();
            var representantes = new List<(double Min, double Max, double Rep)>();
            int i = 0;
            while (i < v.Count)
            {
                int j = i;
                while (j + 1 < v.Count && v[j + 1] - v[j] <= tol) j++;
                double media = v.Skip(i).Take(j - i + 1).Average();
                double rep = media;
                var fixoNoGrupo = f.Where(x => x >= v[i] - tol && x <= v[j] + tol).OrderBy(x => Math.Abs(x - media)).ToList();
                if (fixoNoGrupo.Count > 0) rep = fixoNoGrupo[0];
                // dois valores fixos distintos no grupo (ex.: pés de prumada a 4 mm um do outro): fundir moveria um pé e a prumada
                // sairia inclinada; o grupo fica como está
                if (fixoNoGrupo.Select(x => Math.Round(x, 6)).Distinct().Count() > 1) rep = double.NaN;
                // um grupo só se funde se TODO o grupo cabe na tolerância em torno do representante
                representantes.Add((v[i], v[j], (v[j] - v[i] <= 2 * tol) && !double.IsNaN(rep) ? rep : double.NaN));
                i = j + 1;
            }
            return x =>
            {
                foreach (var (min, max, rep) in representantes)
                    if (x >= min - 1e-12 && x <= max + 1e-12) return double.IsNaN(rep) ? x : rep;
                return x;
            };
        }

        /// <summary>
        /// Remove "U": ida, deslocamento curto e volta (primeiro e terceiro trechos opostos). O trecho é refeito como um "L"
        /// entre as pontas; <paramref name="livre"/> (opcional) diz se um segmento atravessa obstáculo.
        /// </summary>
        public static List<Ponto2> RemoverU(IReadOnlyList<Ponto2> poli, double larguraMaximaM = 0.35, Func<Ponto2, Ponto2, bool>? livre = null)
        {
            var p = poli.ToList();
            bool mudou = true;
            int guarda = 0;
            while (mudou && guarda++ < 200)
            {
                mudou = false;
                for (int i = 0; i + 3 < p.Count; i++)
                {
                    var a = p[i]; var b = p[i + 1]; var c = p[i + 2]; var d = p[i + 3];
                    if (!Ortogonal(a, b) || !Ortogonal(b, c) || !Ortogonal(c, d)) continue;
                    bool l1U = Math.Abs(b.U - a.U) > Math.Abs(b.V - a.V);
                    bool l3U = Math.Abs(d.U - c.U) > Math.Abs(d.V - c.V);
                    if (l1U != l3U) continue;
                    double l1 = l1U ? b.U - a.U : b.V - a.V;
                    double l3 = l3U ? d.U - c.U : d.V - c.V;
                    if (l1 * l3 >= 0) continue; // não é retorno
                    double largura = l1U ? Math.Abs(c.V - b.V) : Math.Abs(c.U - b.U);
                    if (largura > larguraMaximaM) continue;

                    var opcoes = new[] { new Ponto2(d.U, a.V), new Ponto2(a.U, d.V) };
                    if (!l1U) opcoes = new[] { opcoes[1], opcoes[0] };
                    foreach (var x in opcoes)
                    {
                        if (livre == null || (livre(a, x) && livre(x, d)))
                        {
                            p.RemoveRange(i + 1, 2);
                            p.Insert(i + 1, x);
                            mudou = true;
                            break;
                        }
                    }
                    if (mudou) break;
                }
                p = Limpar(p);
            }
            return p;
        }

        /// <summary>
        /// Garante 0,15 m entre conexões (evita "Line is too short" quando o diâmetro aumenta). Pontas nunca se movem.
        /// </summary>
        public static List<Ponto3> GarantirComprimentoMinimo(IReadOnlyList<Ponto3> pontos, double minM = ComprimentoMinimoTrecho.MinimoM)
            => ComprimentoMinimoTrecho.Garantir(pontos, minM);

        /// <summary>Remove duplicados, pontos colineares e retornos sobre o mesmo eixo.</summary>
        public static List<Ponto2> Limpar(IReadOnlyList<Ponto2> poli)
        {
            var v = poli.Select(q => new Vetor3(q.U, q.V, 0)).ToList();
            return GeometriaPolilinha.RemoverColineares(v, removerRetornos: true).Select(q => new Ponto2(q.X, q.Y)).ToList();
        }

        private static bool Ortogonal(Ponto2 a, Ponto2 b)
            => Math.Min(Math.Abs(b.U - a.U), Math.Abs(b.V - a.V)) < 1e-6 && (Math.Abs(b.U - a.U) > 1e-9 || Math.Abs(b.V - a.V) > 1e-9);
    }
}
