using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    /// <param name="Perpendicular">false quando o ponto está além da ponta da parede (projeção presa à ponta, não perpendicular).</param>
    /// <param name="LadoNoAmbiente">false quando há ambientes na cena e o lado da parede onde o ponto fica NÃO cai num ambiente interno (parede externa, ou lado de fora).</param>
    public sealed record ProjecaoParede(string ParedeId, double X, double Y, double NormalX, double NormalY, double DistanciaM, bool Perpendicular, bool LadoNoAmbiente = true);

    /// <summary>
    /// Snapping: projeta um ponto PERPENDICULARMENTE no eixo da parede hidráulica mais próxima. Escolhe entre as paredes
    /// cuja faixa de cotas contém o ponto (com folga) e cuja projeção cai dentro do comprimento da parede; só se nenhuma
    /// servir usa a ponta de uma parede (e marca Perpendicular = false).
    /// Com <c>ambientes</c> (Rooms), o lado da parede onde o ponto fica tem de cair num ambiente INTERNO: uma parede cujo lado do
    /// aparelho dá para fora (ou para uma área externa) só é usada se nenhuma outra servir. A normal aponta da parede para o ambiente.
    /// </summary>
    public static class ProjetorParede
    {
        /// <summary>Distância além da face da parede onde se testa "este lado está dentro de um ambiente".</summary>
        private const double SondaAlemDaFaceM = 0.10;

        public static ProjecaoParede? Projetar(
            double x, double y, double z, IReadOnlyList<ParedeCena> paredes,
            double distanciaMaximaM = 0.85, double folgaZM = 0.46, bool naFace = false,
            (double X, double Y)? direcaoPreferida = null,
            IReadOnlyList<AmbienteCena>? ambientes = null)
        {
            bool temAmbientes = ambientes != null && GeometriaAmbiente.NaCota(ambientes, z).Any();
            ProjecaoParede? melhor = null;
            double dMelhor = double.MaxValue, cMelhor = 0;
            int rMelhor = int.MaxValue;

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

                bool LadoValido(double ux, double uy) => !temAmbientes ||
                    GeometriaAmbiente.Classificar(ambientes!, px + ux * (w.EspessuraM * 0.5 + SondaAlemDaFaceM), py + uy * (w.EspessuraM * 0.5 + SondaAlemDaFaceM), z, 0.0)
                        == GeometriaAmbiente.Situacao.Valido;

                // normal unitária apontando da parede para o ponto
                double nx, ny;
                if (d >= 0.015) { nx = (x - px) / d; ny = (y - py) / d; }
                else
                {
                    // ponto sobre o eixo da parede: o sinal não sai da geometria. Primeiro decide o ambiente (o lado que cai
                    // num ambiente interno); empate ou sem ambientes, a direção preferida do aparelho (parede → ambiente).
                    nx = -dy / len; ny = dx / len;
                    bool mais = LadoValido(nx, ny), menos = LadoValido(-nx, -ny);
                    if (temAmbientes && mais != menos) { if (menos) { nx = -nx; ny = -ny; } }
                    else if (direcaoPreferida is { } dp && nx * dp.X + ny * dp.Y < 0) { nx = -nx; ny = -ny; }
                }
                bool ladoOk = LadoValido(nx, ny);

                double fx = px, fy = py;
                if (naFace) { fx += nx * w.EspessuraM * 0.5; fy += ny * w.EspessuraM * 0.5; }
                var cand = new ProjecaoParede(w.Id, fx, fy, nx, ny, d, dentro, ladoOk);

                // ordem: lado no ambiente > projeção dentro da parede > menor distância; empate (1 cm): a parede mais longa é a "hidráulica"
                int rank = (ladoOk ? 0 : 2) + (dentro ? 0 : 1);
                if (rank < rMelhor || (rank == rMelhor && (d < dMelhor - 0.01 || (Math.Abs(d - dMelhor) <= 0.01 && w.Comprimento > cMelhor))))
                { melhor = cand; rMelhor = rank; dMelhor = d; cMelhor = w.Comprimento; }
            }
            return melhor;
        }
    }
}
