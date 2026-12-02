using System;
using BahrHidro.Core.Hydraulic.Sewer;
using Xunit;

namespace BahrHidro.Tests
{
    public class FinalidadeTuboEsgotoTests
    {
        [Fact]
        public void Catalogo_DevePossuirTodasAs7FinalidadesNbr8160()
        {
            var todas = CatalogoFinalidadesEsgoto.ObterTodas();
            Assert.Equal(7, todas.Count);
        }

        [Fact]
        public void RamalVasoSanitario_DeveExigirDn100ENaoExigirCaixaSifonada()
        {
            var spec = CatalogoFinalidadesEsgoto.ObterEspecificacao(FinalidadeTuboEsgoto.RamalVasoSanitario);

            Assert.Equal(100, spec.DnMinimoMm);
            Assert.False(spec.ExigeCaixaSifonada);
            Assert.True(spec.SomaUhc);
            Assert.Equal(6, spec.UhcPadraoManual);
        }

        [Fact]
        public void RamalVentilacao_NaoDeveSomarUhc()
        {
            var spec = CatalogoFinalidadesEsgoto.ObterEspecificacao(FinalidadeTuboEsgoto.RamalOuColunaVentilacao);

            Assert.True(spec.EhVentilacao);
            Assert.False(spec.SomaUhc);
            Assert.Equal(0, spec.UhcPadraoManual);

            var pontos = new[]
            {
                new PontoManualEsgoto(Guid.NewGuid(), FinalidadeTuboEsgoto.RamalOuColunaVentilacao, "Coluna Vent", 101, 0, 0, 0)
            };
            var resumo = CatalogoFinalidadesEsgoto.ConsolidarPontos(pontos);
            Assert.Equal(0, resumo.TotalUhcAdicional);
        }

        [Fact]
        public void RamalCozinhaPia_DeveExigirCaixaDeGorduraEInclinacao2PorCento()
        {
            var spec = CatalogoFinalidadesEsgoto.ObterEspecificacao(FinalidadeTuboEsgoto.RamalCozinhaPia);

            Assert.True(spec.ExigeCaixaGordura);
            Assert.Equal(2.0, spec.DeclividadeMinimaPercent);
            Assert.Equal(50, spec.DnMinimoMm);
        }

        [Fact]
        public void ConsolidarPontos_DeveCombinarRegrasDeMultiplasFinalidades()
        {
            var pontos = new[]
            {
                new PontoManualEsgoto(Guid.NewGuid(), FinalidadeTuboEsgoto.RamalCozinhaPia, "Pia Cozinha", 10, 1, 2, 0),
                new PontoManualEsgoto(Guid.NewGuid(), FinalidadeTuboEsgoto.RamalMaquinaLavar, "Maq Lavar", 11, 2, 2, 0),
                new PontoManualEsgoto(Guid.NewGuid(), FinalidadeTuboEsgoto.RamalVasoSanitario, "Vaso Suite", 12, 3, 2, 0),
                new PontoManualEsgoto(Guid.NewGuid(), FinalidadeTuboEsgoto.RamalOuColunaVentilacao, "Ventilação", 13, 4, 2, 0)
            };

            var resumo = CatalogoFinalidadesEsgoto.ConsolidarPontos(pontos);

            Assert.Equal(4, resumo.TotalPontos);
            Assert.Equal(12, resumo.TotalUhcAdicional); // 3 + 3 + 6 + 0
            Assert.Equal(100, resumo.DnMinimoObrigatorioMm);
            Assert.Equal(2.0, resumo.DeclividadeMinimaObrigatoriaPercent);
            Assert.True(resumo.ExigeCaixaGordura);
            Assert.True(resumo.ExigeCaixaSifonada);
            Assert.True(resumo.TemRamalMaquinaLavar);
        }
    }
}
