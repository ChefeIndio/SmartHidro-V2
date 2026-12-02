using System;
using System.Linq;
using BahrHidro.Core.Hydraulic.Pumping;
using Xunit;

namespace BahrHidro.Tests
{
    public class CatalogoBombasTests
    {
        [Fact]
        public void Catalogo_DeveConterMarcasComerciaisDePressurizadorERecalque()
        {
            var pressurizadores = CatalogoBombas.ObterPorFuncao(FuncaoBomba.PressurizadorRede);
            var recalques = CatalogoBombas.ObterPorFuncao(FuncaoBomba.BombaRecalque);

            Assert.Contains(pressurizadores, b => b.Marca == "Grundfos" && b.Modelo.Contains("Scala2"));
            Assert.Contains(pressurizadores, b => b.Marca == "Rowa");
            Assert.Contains(pressurizadores, b => b.Marca == "Komeco");
            Assert.Contains(pressurizadores, b => b.Marca == "Syllent");
            Assert.Contains(pressurizadores, b => b.Marca == "Texius");
            Assert.Contains(pressurizadores, b => b.Marca == "Lorenzetti");

            Assert.Contains(recalques, b => b.Marca == "Schneider");
            Assert.Contains(recalques, b => b.Marca == "Dancor");
            Assert.Contains(recalques, b => b.Marca == "Thebe");

            Assert.Contains(recalques, b => Math.Abs(b.PotenciaCv - 0.50) < 0.01);
            Assert.Contains(recalques, b => Math.Abs(b.PotenciaCv - 0.75) < 0.01);
            Assert.Contains(recalques, b => Math.Abs(b.PotenciaCv - 1.00) < 0.01);
            Assert.Contains(recalques, b => Math.Abs(b.PotenciaCv - 1.50) < 0.01);
        }

        [Fact]
        public void AvaliarAtendimento_DeveRetornarAtendeComFolgaOuAtende_QuandoModeloSuporta()
        {
            var scala2 = CatalogoBombas.ObterPorFuncao(FuncaoBomba.PressurizadorRede)
                .Single(b => b.Id == "GRUNDFOS_SCALA2");

            var folga = CatalogoBombas.AvaliarAtendimento(scala2, vazaoProjetoLps: 0.50, amtExigidaMca: 15.0);
            Assert.Equal(StatusAtendimentoBomba.AtendeComFolga, folga.Status);
            Assert.Equal("ATENDE COM FOLGA", folga.BadgeTexto);
            Assert.Equal(scala2.RendimentoPercent, folga.RendimentoAplicadoPercent);

            var limite = CatalogoBombas.AvaliarAtendimento(scala2, vazaoProjetoLps: 0.95, amtExigidaMca: 30.0);
            Assert.Equal(StatusAtendimentoBomba.Atende, limite.Status);
            Assert.Equal("ATENDE", limite.BadgeTexto);
        }

        [Fact]
        public void AvaliarAtendimento_DeveRetornarSubdimensionada_QuandoVazaoOuAmtNaoAtende()
        {
            var pl20 = CatalogoBombas.ObterPorFuncao(FuncaoBomba.PressurizadorRede)
                .Single(b => b.Id == "LORENZETTI_PL20");

            var res = CatalogoBombas.AvaliarAtendimento(pl20, vazaoProjetoLps: 1.50, amtExigidaMca: 25.0);

            Assert.Equal(StatusAtendimentoBomba.Subdimensionada, res.Status);
            Assert.Equal("SUBDIMENSIONADA", res.BadgeTexto);
            Assert.Contains("NÃO atende", res.MensagemDetalhada);
        }

        [Fact]
        public void ModoManual_DeveValidarCamposEAvaliarComRendimentoReal()
        {
            var manual = CatalogoBombas.CriarManual(
                FuncaoBomba.BombaRecalque,
                potenciaCv: 1.0,
                tensao: "220V",
                vazaoNominalLps: 1.80,
                amtMaximaMca: 30.0,
                rendimentoPercent: 70.0);

            Assert.True(manual.EhManual);
            var avaliacao = CatalogoBombas.AvaliarAtendimento(manual, vazaoProjetoLps: 1.20, amtExigidaMca: 18.0);
            Assert.Equal(StatusAtendimentoBomba.AtendeComFolga, avaliacao.Status);
            Assert.Equal(70.0, avaliacao.RendimentoAplicadoPercent);

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                CatalogoBombas.CriarManual(FuncaoBomba.BombaRecalque, 0, "220V", 1.0, 20.0, 60.0));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                CatalogoBombas.CriarManual(FuncaoBomba.BombaRecalque, 1.0, "220V", 1.0, 20.0, 120.0));
        }
    }
}
