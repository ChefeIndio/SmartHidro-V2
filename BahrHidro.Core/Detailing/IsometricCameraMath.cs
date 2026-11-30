using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Detailing
{
    /// <summary>
    /// Vetor 3D mínimo, sem dependência da API do Revit, para permitir testes unitários
    /// da orientação de câmera fora do Revit.
    /// </summary>
    public readonly record struct Vetor3(double X, double Y, double Z)
    {
        public double Comprimento => Math.Sqrt(X * X + Y * Y + Z * Z);

        public Vetor3 Normalizar()
        {
            double c = Comprimento;
            if (c < 1e-12) throw new InvalidOperationException("Vetor nulo não pode ser normalizado.");
            return new Vetor3(X / c, Y / c, Z / c);
        }

        public double Produto(Vetor3 o) => X * o.X + Y * o.Y + Z * o.Z;

        public Vetor3 Vetorial(Vetor3 o) => new(
            Y * o.Z - Z * o.Y,
            Z * o.X - X * o.Z,
            X * o.Y - Y * o.X);
    }

    /// <summary>
    /// Calcula uma orientação de câmera VÁLIDA para View3D/ViewOrientation3D.
    ///
    /// Contexto do bug corrigido: o código anterior usava forward = (-1, 1, -0,85) e
    /// up = (-1, 1, 1,35), que formam 74,7° entre si. O construtor ViewOrientation3D
    /// exige vetores perpendiculares e lança ArgumentsInconsistentException; a exceção
    /// era engolida por catch {}, a vista nunca era travada e nenhuma tag 3D era inserida.
    /// </summary>
    public static class IsometricCameraMath
    {
        /// <summary>Direção padrão: observador a sudeste olhando para noroeste e para baixo.</summary>
        public static readonly Vetor3 ForwardPadrao = new(-1.0, 1.0, -0.85);

        /// <summary>
        /// Retorna (forward, up) unitários e ortogonais, com up apontando para cima (Z &gt; 0).
        /// </summary>
        public static (Vetor3 Forward, Vetor3 Up) Calcular(Vetor3 forwardDesejado)
        {
            Vetor3 f = forwardDesejado.Normalizar();

            // Câmera olhando exatamente na vertical não tem "direita" definida por Z;
            // nesse caso usamos o eixo Y global como referência.
            Vetor3 referencia = Math.Abs(f.Z) > 0.999 ? new Vetor3(0, 1, 0) : new Vetor3(0, 0, 1);

            Vetor3 direita = f.Vetorial(referencia).Normalizar();
            Vetor3 up = direita.Vetorial(f).Normalizar();

            if (up.Z < 0) up = new Vetor3(-up.X, -up.Y, -up.Z);
            return (f, up);
        }

        /// <summary>Posição do olho recuada a partir do centro do setor ao longo de forward.</summary>
        public static Vetor3 PosicaoOlho(Vetor3 centro, Vetor3 forwardUnitario, double distancia)
            => new(centro.X - forwardUnitario.X * distancia,
                   centro.Y - forwardUnitario.Y * distancia,
                   centro.Z - forwardUnitario.Z * distancia);
    }

    public enum QuadranteIso { SE, SW, NE, NW }

    /// <summary>Resultado da escolha: câmera ortogonal válida, o quadrante e as notas que a justificam.</summary>
    public sealed record CameraEscolhida(QuadranteIso Quadrante, Vetor3 Forward, Vetor3 Up, double Bloqueio, int Sobreposicoes);

    public static class IsometricCameraSelector
    {
        public const double InclinacaoPadrao = 0.85;

        /// <summary>Direção de olhar (observador no quadrante, olhando para o centro e para baixo).</summary>
        public static Vetor3 ForwardDoQuadrante(QuadranteIso q, double inclinacao = InclinacaoPadrao) => q switch
        {
            QuadranteIso.SE => new Vetor3(-1, 1, -inclinacao),
            QuadranteIso.SW => new Vetor3(1, 1, -inclinacao),
            QuadranteIso.NE => new Vetor3(-1, -1, -inclinacao),
            _ => new Vetor3(1, -1, -inclinacao)
        };

        /// <summary>
        /// Avalia os 4 quadrantes. Uma parede TAMPA o traçado quando a normal dela (que aponta para o lado do tubo) fica de costas para a câmera:
        /// a parede está entre o olho e o tubo. Vence o quadrante sem paredes à frente; empate: menor sobreposição visual entre trechos;
        /// novo empate: ordem SE, SW, NE, NW (SE é a vista tradicional).
        /// </summary>
        public static CameraEscolhida Escolher(IReadOnlyList<TrechoIso> trechos, double inclinacao = InclinacaoPadrao)
        {
            ArgumentNullException.ThrowIfNull(trechos);
            CameraEscolhida? melhor = null;
            foreach (var q in new[] { QuadranteIso.SE, QuadranteIso.SW, QuadranteIso.NE, QuadranteIso.NW })
            {
                var (f, u) = IsometricCameraMath.Calcular(ForwardDoQuadrante(q, inclinacao));
                double bloqueio = Bloqueio(trechos, f);
                int sobre = Sobreposicoes(trechos, f, u);
                var c = new CameraEscolhida(q, f, u, bloqueio, sobre);
                if (melhor == null || bloqueio < melhor.Bloqueio - 1e-6 ||
                    (Math.Abs(bloqueio - melhor.Bloqueio) <= 1e-6 && sobre < melhor.Sobreposicoes))
                    melhor = c;
            }
            return melhor!;
        }

        /// <summary>Soma, por trecho hospedado em parede, do comprimento × quanto a parede está entre o olho e o tubo.</summary>
        public static double Bloqueio(IReadOnlyList<TrechoIso> trechos, Vetor3 forward)
        {
            double ex = -forward.X, ey = -forward.Y, l = Math.Sqrt(ex * ex + ey * ey);
            if (l < 1e-9) return 0;
            ex /= l; ey /= l;
            double total = 0;
            foreach (var t in trechos)
            {
                if (t.ParedeNormalX is not double nx || t.ParedeNormalY is not double ny) continue;
                double dot = nx * ex + ny * ey;       // < 0: a normal olha para longe da câmera => parede à frente do tubo
                if (dot < 0) total += t.Comprimento * -dot;
            }
            return total;
        }

        /// <summary>Quantos pares de trechos se cruzam/sobrepõem na projeção da vista (trechos que se tocam numa ponta não contam).</summary>
        public static int Sobreposicoes(IReadOnlyList<TrechoIso> trechos, Vetor3 forward, Vetor3 up, int limite = 500)
        {
            if (trechos.Count < 2 || trechos.Count > limite) return 0;
            var dir = forward.Vetorial(up).Normalizar();
            (double X, double Y) P(Vetor3 v) => (v.Produto(dir), v.Produto(up));
            var seg = trechos.Select(t => (A: P(t.A), B: P(t.B), T: t)).ToList();
            int n = 0;
            for (int i = 0; i < seg.Count; i++)
                for (int j = i + 1; j < seg.Count; j++)
                {
                    if (CompartilhaPonta(seg[i].T, seg[j].T)) continue;
                    if (Cruzam(seg[i].A, seg[i].B, seg[j].A, seg[j].B)) n++;
                }
            return n;
        }

        private static bool CompartilhaPonta(TrechoIso a, TrechoIso b)
            => Perto(a.A, b.A) || Perto(a.A, b.B) || Perto(a.B, b.A) || Perto(a.B, b.B);

        private static bool Perto(Vetor3 p, Vetor3 q) => Math.Abs(p.X - q.X) < 1e-3 && Math.Abs(p.Y - q.Y) < 1e-3 && Math.Abs(p.Z - q.Z) < 1e-3;

        /// <summary>Interseção própria de segmentos 2D (ou sobreposição colinear de comprimento relevante).</summary>
        internal static bool Cruzam((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
        {
            double Cross((double X, double Y) o, (double X, double Y) p, (double X, double Y) q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
            double d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
            const double e = 1e-9;
            if (((d1 > e && d2 < -e) || (d1 < -e && d2 > e)) && ((d3 > e && d4 < -e) || (d3 < -e && d4 > e))) return true;
            if (Math.Abs(d1) < e && Math.Abs(d2) < e)       // colineares: sobreposição com comprimento
            {
                double ax = a.X, bx = b.X, cx = c.X, dx = d.X;
                bool usaX = Math.Abs(a.X - b.X) > Math.Abs(a.Y - b.Y);
                double a0 = usaX ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y), a1 = usaX ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                double c0 = usaX ? Math.Min(c.X, d.X) : Math.Min(c.Y, d.Y), c1 = usaX ? Math.Max(c.X, d.X) : Math.Max(c.Y, d.Y);
                return Math.Min(a1, c1) - Math.Max(a0, c0) > 0.01;
            }
            return false;
        }
    }
}
