using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    public enum TipoConflito { SistemasDiferentes, Sobreposicao }

    /// <summary>Par de trechos em conflito: <see cref="DistanciaLivreM"/> é a folga entre as superfícies dos tubos (≤ 0 = interpenetram).</summary>
    public sealed record ConflitoTracado(TipoConflito Tipo, string RotuloA, string RotuloB, double DistanciaLivreM, Ponto3 Ponto);

    /// <summary>
    /// Verificação geométrica do plano ANTES de criar os tubos no Revit:
    ///  • sistemas diferentes (água fria × quente × esgoto...) com folga menor que a mínima entre as superfícies dos tubos;
    ///  • sobreposição colinear de tubos (um volta sobre o outro) — a causa típica de "tubo modificado para direção oposta".
    /// Pontas que se encostam (mesma conexão) não contam.
    /// </summary>
    public static class VerificadorColisoes
    {
        public static IReadOnlyList<ConflitoTracado> Verificar(IReadOnlyList<SegmentoTracado> segmentos, double folgaMinimaM = 0.02, double toleranciaEncostoM = 0.005)
        {
            ArgumentNullException.ThrowIfNull(segmentos);
            var itens = new List<(SegmentoTracado S, Ponto3 A, Ponto3 B, double R)>();
            foreach (var s in segmentos)
                for (int i = 1; i < s.Pontos.Count; i++)
                    itens.Add((s, s.Pontos[i - 1], s.Pontos[i], s.DiametroMm / 2000.0));

            var conflitos = new List<ConflitoTracado>();
            var vistos = new HashSet<(int, int)>();
            for (int i = 0; i < itens.Count; i++)
                for (int j = i + 1; j < itens.Count; j++)
                {
                    var a = itens[i]; var b = itens[j];
                    bool mesmoSegmento = ReferenceEquals(a.S, b.S);
                    bool mesmoSistema = string.Equals(a.S.Sistema, b.S.Sistema, StringComparison.OrdinalIgnoreCase);
                    if (mesmoSegmento && Math.Abs(i - j) <= 1) continue;

                    double d = DistanciaSegmentos(a.A, a.B, b.A, b.B, out var p);
                    double livre = d - a.R - b.R;

                    if (!mesmoSistema)
                    {
                        if (livre < folgaMinimaM - 1e-9 && vistos.Add((i, j)))
                            conflitos.Add(new(TipoConflito.SistemasDiferentes, a.S.Rotulo, b.S.Rotulo, Math.Round(livre, 4), p));
                    }
                    else if (SobrepoeColinear(a.A, a.B, b.A, b.B, toleranciaEncostoM) && vistos.Add((i, j)))
                        conflitos.Add(new(TipoConflito.Sobreposicao, a.S.Rotulo, b.S.Rotulo, 0.0, p));
                }
            return conflitos;
        }

        /// <summary>Dois trechos paralelos sobre a mesma reta que se sobrepõem por mais que o encosto de uma ponta.</summary>
        private static bool SobrepoeColinear(Ponto3 a0, Ponto3 a1, Ponto3 b0, Ponto3 b1, double tol)
        {
            double ax = a1.X - a0.X, ay = a1.Y - a0.Y, az = a1.Z - a0.Z;
            double la = Math.Sqrt(ax * ax + ay * ay + az * az);
            if (la < 1e-9) return false;
            double ux = ax / la, uy = ay / la, uz = az / la;
            // b precisa estar sobre a reta de a
            if (DistPontoReta(b0, a0, ux, uy, uz) > tol || DistPontoReta(b1, a0, ux, uy, uz) > tol) return false;
            double t0 = (b0.X - a0.X) * ux + (b0.Y - a0.Y) * uy + (b0.Z - a0.Z) * uz;
            double t1 = (b1.X - a0.X) * ux + (b1.Y - a0.Y) * uy + (b1.Z - a0.Z) * uz;
            double lo = Math.Max(0, Math.Min(t0, t1)), hi = Math.Min(la, Math.Max(t0, t1));
            return hi - lo > 2 * tol;
        }

        private static double DistPontoReta(Ponto3 p, Ponto3 o, double ux, double uy, double uz)
        {
            double vx = p.X - o.X, vy = p.Y - o.Y, vz = p.Z - o.Z;
            double t = vx * ux + vy * uy + vz * uz;
            double ex = vx - t * ux, ey = vy - t * uy, ez = vz - t * uz;
            return Math.Sqrt(ex * ex + ey * ey + ez * ez);
        }

        /// <summary>Menor distância entre dois segmentos 3D (Ericson, Real-Time Collision Detection). Devolve também o ponto médio do par mais próximo.</summary>
        public static double DistanciaSegmentos(Ponto3 p1, Ponto3 q1, Ponto3 p2, Ponto3 q2, out Ponto3 ponto)
        {
            double d1x = q1.X - p1.X, d1y = q1.Y - p1.Y, d1z = q1.Z - p1.Z;
            double d2x = q2.X - p2.X, d2y = q2.Y - p2.Y, d2z = q2.Z - p2.Z;
            double rx = p1.X - p2.X, ry = p1.Y - p2.Y, rz = p1.Z - p2.Z;
            double a = d1x * d1x + d1y * d1y + d1z * d1z, e = d2x * d2x + d2y * d2y + d2z * d2z;
            double f = d2x * rx + d2y * ry + d2z * rz;
            double s, t;
            const double eps = 1e-12;
            if (a <= eps && e <= eps) { s = t = 0; }
            else if (a <= eps) { s = 0; t = Math.Clamp(f / e, 0, 1); }
            else
            {
                double c = d1x * rx + d1y * ry + d1z * rz;
                if (e <= eps) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else
                {
                    double b = d1x * d2x + d1y * d2y + d1z * d2z;
                    double den = a * e - b * b;
                    s = den > eps ? Math.Clamp((b * f - c * e) / den, 0, 1) : 0;
                    t = (b * s + f) / e;
                    if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                    else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
                }
            }
            double c1x = p1.X + d1x * s, c1y = p1.Y + d1y * s, c1z = p1.Z + d1z * s;
            double c2x = p2.X + d2x * t, c2y = p2.Y + d2y * t, c2z = p2.Z + d2z * t;
            ponto = new Ponto3((c1x + c2x) / 2, (c1y + c2y) / 2, (c1z + c2z) / 2);
            double dx = c1x - c2x, dy = c1y - c2y, dz = c1z - c2z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
