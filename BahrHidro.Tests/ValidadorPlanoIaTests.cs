using System.Collections.Generic;
using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests
{
    public class ValidadorPlanoIaTests
    {
        private static SpatialPoint3D P(double x, double y, double z) => new(x, y, z);

        private static AutoRoutingPlanJson Plano(string sistema, double dn, double slope, params SpatialPoint3D[] pts)
            => new("teste", new List<AutoRouteSegmentSpec> { new(sistema, dn, slope, new List<SpatialPoint3D>(pts)) });

        [Fact]
        public void Plano_Ortogonal_De_Agua_Fria_E_Aceito()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", 25, 0, P(0, 0, 0.6), P(1, 0, 0.6), P(1, 2, 0.6), P(1, 2, 2.1)));
            Assert.Empty(erros);
        }

        [Fact]
        public void Esgoto_E_Recusado_Porque_O_Caimento_Nao_E_Aplicado()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Esgoto Sanitário", 100, 1.0, P(0, 0, 0), P(2, 0, 0)));
            Assert.Contains(erros, e => e.Contains("esgoto"));
        }

        [Fact]
        public void Caimento_Em_Outro_Sistema_Tambem_E_Recusado()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", 25, 2.0, P(0, 0, 0), P(2, 0, 0)));
            Assert.Contains(erros, e => e.Contains("caimento"));
        }

        [Fact]
        public void Perna_Mais_Curta_Que_O_Minimo_E_Recusada()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", 25, 0, P(0, 0, 0), P(0.05, 0, 0)));
            Assert.Contains(erros, e => e.Contains("menor que o mínimo"));
        }

        [Fact]
        public void Perna_Diagonal_Nao_E_Ortogonal()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", 25, 0, P(0, 0, 0), P(1, 1, 0)));
            Assert.Contains(erros, e => e.Contains("ortogonal"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData(5000)]
        [InlineData(double.NaN)]
        public void Diametro_Fora_Da_Faixa_E_Recusado(double dn)
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", dn, 0, P(0, 0, 0), P(1, 0, 0)));
            Assert.Contains(erros, e => e.Contains("diâmetro"));
        }

        [Fact]
        public void Coordenada_Absurda_E_Recusada()
        {
            var erros = ValidadorPlanoIa.Validar(Plano("Água Fria", 25, 0, P(0, 0, 0), P(900000, 0, 0)));
            Assert.Contains(erros, e => e.Contains("coordenada"));
        }

        [Fact]
        public void Plano_Vazio_Ou_Nulo_E_Recusado()
        {
            Assert.NotEmpty(ValidadorPlanoIa.Validar(null));
            Assert.NotEmpty(ValidadorPlanoIa.Validar(new AutoRoutingPlanJson("x", new List<AutoRouteSegmentSpec>())));
        }

        [Theory]
        [InlineData("Água Fria", "AguaFria")]
        [InlineData("Água Quente", "AguaQuente")]
        [InlineData("Ventilação", "Esgoto")]
        [InlineData("Esgoto Sanitário", "Esgoto")]
        [InlineData(null, "AguaFria")]
        public void Cada_Sistema_Usa_O_Seu_Perfil_De_Tubo(string? sistema, string esperado)
            => Assert.Equal(esperado, ValidadorPlanoIa.PerfilDeTubo(sistema));
    }
}
