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

        /// <summary>Tolerância única (m) de borda de ambiente usada na classificação, no auditor e no shaft.</summary>
        public const double ToleranciaPadraoM = 0.25;

        /// <summary>
        /// Marca como hidráulico o ambiente que tem aparelho no MESMO pavimento: aparelho dentro do contorno (ou a até a tolerância da borda) e
        /// com o piso na faixa do ambiente. A base do ambiente pode estar rebaixada até 1,00 m abaixo do piso do aparelho; o aparelho precisa
        /// estar ao menos 0,50 m abaixo do topo do ambiente (aparelho no nível de cima não marca o ambiente de baixo). Sem ambientes devolve como veio.
        /// </summary>
        public static IReadOnlyList<AmbienteCena>? MarcarHidraulicos(IReadOnlyList<AmbienteCena>? ambientes, IReadOnlyList<AparelhoCena> aparelhos)
        {
            if (ambientes == null || ambientes.Count == 0) return ambientes;
            return ambientes.Select(a => a with { Hidraulico = a.Externo ? false : aparelhos.Any(f => AparelhoNoAmbiente(a, f)) }).ToList();
        }

        internal static bool AparelhoNoAmbiente(AmbienteCena a, AparelhoCena f)
            => f.CotaPisoM >= a.ZMinM - 1.0 && f.CotaPisoM <= a.ZMaxM - 0.5
               && (Contem(a.Contorno, f.X, f.Y) || DistanciaAoContorno(a.Contorno, f.X, f.Y) <= ToleranciaPadraoM);

        public enum Situacao { SemAmbienteNaCota, Valido, Externo, ForaDeTodos }

        /// <summary>
        /// Classifica um ponto: dentro (ou a até <paramref name="toleranciaM"/> da borda) de um ambiente interno = Valido;
        /// dentro de externo e sem estar perto de um interno = Externo; nenhum ambiente = ForaDeTodos.
        /// Sem nenhum ambiente nessa cota (ex.: barrilete no forro/telhado) = SemAmbienteNaCota: não se julga.
        /// </summary>
        public static Situacao Classificar(IReadOnlyList<AmbienteCena> ambientes, double x, double y, double z, double toleranciaM)
        {
            var naCota = NaCota(ambientes, z).ToList();
            if (naCota.Count == 0) return Situacao.SemAmbienteNaCota;
            foreach (var a in naCota.Where(a => !a.Externo))
                if (Contem(a.Contorno, x, y) || DistanciaAoContorno(a.Contorno, x, y) <= toleranciaM) return Situacao.Valido;
            foreach (var a in naCota.Where(a => a.Externo))
                if (Contem(a.Contorno, x, y)) return Situacao.Externo;
            return Situacao.ForaDeTodos;
        }
    }
}
