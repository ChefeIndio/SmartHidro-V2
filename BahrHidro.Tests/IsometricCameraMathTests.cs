using BahrHidro.Core.Detailing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// Auditoria C7 — ViewOrientation3D exige up ⟂ forward. O par antigo formava 74,7°,
/// lançava exceção (engolida) e a vista nunca era travada, logo nenhuma tag 3D era inserida.
/// </summary>
public class IsometricCameraMathTests
{
    private const double Tol = 1e-9;

    [Fact]
    public void ParAntigo_NaoEraPerpendicular_ReproduzBug()
    {
        var forwardAntigo = new Vetor3(-1.0, 1.0, -0.85).Normalizar();
        var upAntigo = new Vetor3(-1.0, 1.0, 1.35).Normalizar();

        double angulo = Math.Acos(forwardAntigo.Produto(upAntigo)) * 180.0 / Math.PI;
        Assert.InRange(angulo, 74.0, 75.5); // ≠ 90° → ArgumentsInconsistentException no Revit
    }

    [Fact]
    public void Calcular_ForwardPadrao_GeraParOrtonormalComUpParaCima()
    {
        var (f, u) = IsometricCameraMath.Calcular(IsometricCameraMath.ForwardPadrao);

        Assert.Equal(1.0, f.Comprimento, 9);
        Assert.Equal(1.0, u.Comprimento, 9);
        Assert.True(Math.Abs(f.Produto(u)) < Tol, "up deve ser perpendicular a forward");
        Assert.True(u.Z > 0, "up deve apontar para cima");
        Assert.True(f.Z < 0, "a câmera isométrica olha para baixo");
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 1, -1)]
    [InlineData(-0.3, 0.2, -2)]
    [InlineData(0, 0, -1)]   // olhando exatamente para baixo (caso degenerado)
    [InlineData(0, 0, 1)]    // olhando exatamente para cima (caso degenerado)
    public void Calcular_QualquerDirecao_SempreOrtogonal(double x, double y, double z)
    {
        var (f, u) = IsometricCameraMath.Calcular(new Vetor3(x, y, z));
        Assert.True(Math.Abs(f.Produto(u)) < Tol);
        Assert.Equal(1.0, u.Comprimento, 9);
        Assert.True(u.Z >= 0);
    }

    [Fact]
    public void Calcular_VetorNulo_Lanca()
    {
        Assert.Throws<InvalidOperationException>(() => IsometricCameraMath.Calcular(new Vetor3(0, 0, 0)));
    }
}
