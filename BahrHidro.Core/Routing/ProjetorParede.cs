using System;
using System.Collections.Generic;

namespace BahrHidro.Core.Routing
{
    /// <param name="Perpendicular">false quando o ponto está além da ponta da parede (projeção presa à ponta, não perpendicular).</param>
    public sealed record ProjecaoParede(string ParedeId, double X, double Y, double NormalX, double NormalY, double DistanciaM, bool Perpendicular);

    /// <summary>
    /// Snapping: projeta um ponto PERPENDICULARMENTE no eixo da parede hidráulica mais próxima. Escolhe entre as paredes
    /// cuja faixa de cotas contém o ponto (com folga) e cuja projeção cai dentro do comprimento da parede; só se nenhuma
    /// servir usa a ponta de uma parede (e marca Perpendicular = false).
    /// </summary>
    public static class ProjetorParede
    {
        public static ProjecaoParede? Projetar(
            double x, double y, double z, IReadOnlyList<ParedeCena> paredes,
            double distanciaMaximaM = 0.85, double folgaZM = 0.46, bool naFace = false,
            (double X, double Y)? direcaoPreferida = null)
        {
            ProjecaoParede? melhor = null, melhorPreso = null;
            double dMelhor = double.MaxValue, dPreso = double.MaxValue;
            double cMelhor = 0, cPreso = 0;

            foreach (var w in paredes)
            {
                if (z < w.ZMinM - folgaZM || z > w.ZMaxM + folgaZM) continue;
                double dx = w.X2 - w.X1, dy = w.Y2 - w.Y1;
                double len2 = dx * dx + dy * dy;
                if (len2 < 1e-6) continue;
                double len = Math.Sqrt(len2);

                double tBruto = ((x - w.X1) * dx + (y - w.Y1) * dy) / len2;
                double tol = Math.Max(w.EspessuraM * 0.5, 0.02) / len;
                bool dentro = tBruto >= -tol && tBruto <= 1.0 + tol;
                double t = Math.Clamp(tBruto, 0.0, 1.0);
                double px = w.X1 + t * dx, py = w.Y1 + t * dy;
                double d = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                if (d > distanciaMaximaM) continue;

                // normal unitária apontando da parede para o ponto
                double nx, ny;
                if (d >= 0.015) { nx = (x - px) / d; ny = (y - py) / d; }
                else
                {
                    nx = -dy / len; ny = dx / len;
                    if (direcaoPreferida is { } dp && nx * dp.X + ny * dp.Y < 0) { nx = -nx; ny = -ny; }
                }

                double fx = px, fy = py;
                if (naFace) { fx += nx * w.EspessuraM * 0.5; fy += ny * w.EspessuraM * 0.5; }
                var cand = new ProjecaoParede(w.Id, fx, fy, nx, ny, d, dentro);

                // empate (1 cm): a parede mais longa é a "hidráulica" (a parede curta costuma ser um canto/pilar)
                if (dentro)
                {
                    if (d < dMelhor - 0.01 || (Math.Abs(d - dMelhor) <= 0.01 && w.Comprimento > cMelhor))
                    { melhor = cand; dMelhor = d; cMelhor = w.Comprimento; }
                }
                else if (d < dPreso - 0.01 || (Math.Abs(d - dPreso) <= 0.01 && w.Comprimento > cPreso))
                { melhorPreso = cand; dPreso = d; cPreso = w.Comprimento; }
            }
            return melhor ?? melhorPreso;
        }
    }
}
