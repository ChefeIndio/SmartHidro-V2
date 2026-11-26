using System;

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
}
