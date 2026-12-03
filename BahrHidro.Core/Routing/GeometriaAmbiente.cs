using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Routing
{
    /// <summary>Geometria em planta dos ambientes (Rooms) e regra de "área externa". Só Core: sem Revit.</summary>
    public static class GeometriaAmbiente
    {
        /// <summary>Palavras (sem acento) que marcam um ambiente como externo. Qualquer uma, como palavra inteira do nome.</summary>
        public static readonly string[] PalavrasExterno = { "projecao", "cobertura", "externo", "externa", "jardim", "quintal" };

        public static bool NomeIndicaExterno(string? nome)
        {
            if (string.IsNullOrWhiteSpace(nome)) return false;
            var palavras = SistemaHidraulicoClassifier.Tokenizar(nome);
            return palavras.Any(w => PalavrasExterno.Contains(w));
        }

        /// <summary>Ponto dentro do polígono (par-ímpar). Ponto exatamente na borda conta como dentro.</summary>
        public static bool Contem(IReadOnlyList<(double X, double Y)> poli, double x, double y)
        {
            if (poli.Count < 3) return false;
            if (DistanciaAoContorno(poli, x, y) < 1e-6) return true;
            bool dentro = false;
            for (int i = 0, j = poli.Count - 1; i < poli.Count; j = i++)
            {
                var (xi, yi) = poli[i]; var (xj, yj) = poli[j];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) dentro = !dentro;
            }
            return dentro;
        }

        public static double DistanciaAoContorno(IReadOnlyList<(double X, double Y)> poli, double x, double y)
        {
            double melhor = double.MaxValue;
            for (int i = 0, j = poli.Count - 1; i < poli.Count; j = i++)
            {
                double ax = poli[j].X, ay = poli[j].Y, bx = poli[i].X, by = poli[i].Y;
                double dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy;
                double t = l2 < 1e-12 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / l2, 0, 1);
                double ex = ax + t * dx - x, ey = ay + t * dy - y;
                melhor = Math.Min(melhor, Math.Sqrt(ex * ex + ey * ey));
            }
            return melhor;
        }

        /// <summary>Ambientes cuja faixa de cotas contém z (com folga).</summary>
        public static IEnumerable<AmbienteCena> NaCota(IEnumerable<AmbienteCena> ambientes, double z, double folgaM = 0.30)
            => ambientes.Where(a => z >= a.ZMinM - folgaM && z <= a.ZMaxM + folgaM);

        /// <summary>Tolerância única (m) para "junto de um ambiente": auditoria, shaft e marcação hidráulica.</summary>
        public const double ToleranciaPadraoM = 0.25;

        public enum Situacao { SemAmbienteNaCota, Valido, Externo, ForaDeTodos, NaoHidraulico }

        /// <summary>
        /// Classifica um ponto: dentro (ou a até <paramref name="toleranciaM"/> da borda) de um ambiente interno = Valido;
        /// dentro de externo e sem estar perto de um interno = Externo; nenhum ambiente = ForaDeTodos.
        /// Sem nenhum ambiente nessa cota (ex.: barrilete no forro/telhado) = SemAmbienteNaCota: não se julga.
        /// </summary>
        public static Situacao Classificar(IReadOnlyList<AmbienteCena> ambientes, double x, double y, double z, double toleranciaM)
        {
            var naCota = NaCota(ambientes, z).ToList();
            if (naCota.Count == 0) return Situacao.SemAmbienteNaCota;
            bool emNaoHidraulico = false;
            foreach (var a in naCota.Where(a => !a.Externo))
                if (Contem(a.Contorno, x, y) || DistanciaAoContorno(a.Contorno, x, y) <= toleranciaM)
                {
                    if (a.Hidraulico) return Situacao.Valido;
                    emNaoHidraulico = true;
                }
            foreach (var a in naCota.Where(a => a.Externo))
                if (Contem(a.Contorno, x, y)) return Situacao.Externo;
            return emNaoHidraulico ? Situacao.NaoHidraulico : Situacao.ForaDeTodos;
        }

        /// <summary>
        /// Marca como hidráulico o ambiente interno que contém (ou fica a até <paramref name="tolM"/> de) ao menos um aparelho do piso dele: piso igual ao do ambiente (±0,30 m) ou dentro da altura dele (base rebaixada ou deslocada).
        /// Circulação, dormitório e sacada sem aparelho ficam não hidráulicos: nenhuma coluna ou ramal deve passar por eles.
        /// Sem ambientes devolve a lista como veio.
        /// </summary>
        public static IReadOnlyList<AmbienteCena>? MarcarHidraulicos(IReadOnlyList<AmbienteCena>? ambientes, IEnumerable<AparelhoCena> aparelhos, double tolM = ToleranciaPadraoM)
        {
            if (ambientes == null || ambientes.Count == 0) return ambientes;
            var lista = aparelhos.ToList();
            return ambientes.Select(a => a.Externo ? a : a with
            {
                Hidraulico = lista.Any(f => (Math.Abs(f.CotaPisoM - a.ZMinM) <= 0.30 || (f.CotaPisoM >= a.ZMinM - 0.60 && f.CotaPisoM <= a.ZMaxM - 0.50))   // piso do ambiente (base rebaixada/deslocada incluída), não o pavimento de cima
                                            && (Contem(a.Contorno, f.X, f.Y) || DistanciaAoContorno(a.Contorno, f.X, f.Y) <= tolM))
            }).ToList();
        }

        /// <summary>Teto (cota máxima) do ambiente não hidráulico que contém o ponto; null se o ponto não está em um.</summary>
        public static double? TetoDeAmbienteNaoHidraulico(IReadOnlyList<AmbienteCena> ambientes, double x, double y, double z, double tolM)
        {
            double? teto = null;
            foreach (var a in NaCota(ambientes, z).Where(a => !a.Externo && !a.Hidraulico))
                if (Contem(a.Contorno, x, y) || DistanciaAoContorno(a.Contorno, x, y) <= tolM) teto = teto == null ? a.ZMaxM : Math.Min(teto.Value, a.ZMaxM);
            return teto;
        }

        /// <summary>Ponto do contorno mais próximo de (x, y).</summary>
        public static (double X, double Y) PontoMaisProximoDoContorno(IReadOnlyList<(double X, double Y)> poli, double x, double y)
        {
            double melhor = double.MaxValue; (double X, double Y) q = (x, y);
            for (int i = 0, j = poli.Count - 1; i < poli.Count; j = i++)
            {
                double ax = poli[j].X, ay = poli[j].Y, dx = poli[i].X - ax, dy = poli[i].Y - ay, l2 = dx * dx + dy * dy;
                double t = l2 < 1e-12 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / l2, 0, 1);
                double px = ax + t * dx, py = ay + t * dy, d = (px - x) * (px - x) + (py - y) * (py - y);
                if (d < melhor) { melhor = d; q = (px, py); }
            }
            return q;
        }
    }
}
