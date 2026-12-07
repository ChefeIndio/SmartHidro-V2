using System;
using System.IO;
using BahrHidro.Core.Reporting;
using ClosedXML.Excel;
using Xunit;

namespace BahrHidro.Tests
{
    public class SinapiOfficialPriceImporterTests : IDisposable
    {
        private readonly string _pasta = Path.Combine(Path.GetTempPath(), "bahrhidro_sinapi_" + Guid.NewGuid().ToString("N"));

        public SinapiOfficialPriceImporterTests() => Directory.CreateDirectory(_pasta);

        public void Dispose()
        {
            try { Directory.Delete(_pasta, true); } catch { }
        }

        private string Csv(string conteudo, string nome = "sinapi_SP.csv")
        {
            string caminho = Path.Combine(_pasta, nome);
            File.WriteAllText(caminho, conteudo);
            return caminho;
        }

        [Theory]
        [InlineData("1.234,56", 1234.56)]   // formato brasileiro com milhar
        [InlineData("1234,56", 1234.56)]
        [InlineData("1.234", 1234)]         // só ponto de milhar: antes virava 1,234
        [InlineData("12.345.678", 12345678)]
        [InlineData("12,5", 12.5)]
        [InlineData("R$ 7,5", 7.5)]
        [InlineData("1,234.56", 1234.56)]   // formato americano
        [InlineData("0.75", 0.75)]          // ponto decimal comum (não é milhar)
        [InlineData("12.50", 12.5)]
        public void Preco_Em_Texto_E_Lido_Com_O_Valor_Correto(string textoDoPreco, double esperado)
        {
            string arquivo = Csv($"Codigo;Descricao;Preco Mediano\n12345;Tubo PVC;\"{textoDoPreco}\"\n");
            var r = SinapiOfficialPriceImporter.ImportFromFile(arquivo);
            Assert.Equal((decimal)esperado, r.PricesByNormalizedCode["12345"]);
        }

        [Fact]
        public void Arredonda_Para_Cima_No_Meio_Do_Centavo()
        {
            string arquivo = Csv("Codigo;Descricao;Preco Mediano\n111;Tubo;\"12,345\"\n");
            var r = SinapiOfficialPriceImporter.ImportFromFile(arquivo);
            Assert.Equal(12.35m, r.PricesByNormalizedCode["111"]);   // arredondamento bancário daria 12,34
        }

        [Fact]
        public void Detecta_Uf_E_Ignora_Linhas_Sem_Preco_Valido()
        {
            string arquivo = Csv("Codigo;Descricao;Preco Mediano\n100;Joelho;\"3,50\"\n200;Sem preco;\"-\"\n300;Zero;\"0,00\"\n");
            var r = SinapiOfficialPriceImporter.ImportFromFile(arquivo);
            Assert.Equal("SP", r.StateUf);
            Assert.Single(r.PricesByNormalizedCode);
            Assert.Equal(3.5m, r.PricesByNormalizedCode["100"]);
        }

        [Fact]
        public void Codigo_Com_Zeros_A_Esquerda_E_Normalizado()
        {
            Assert.Equal("1234", SinapiOfficialPriceImporter.NormalizeSinapiCode("00.1234"));
        }

        [Fact]
        public void Planilha_Xlsx_Le_Celula_Numerica_E_Celula_De_Texto()
        {
            string caminho = Path.Combine(_pasta, "precos_MG.xlsx");
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("Precos");
                ws.Cell(1, 1).Value = "Código";
                ws.Cell(1, 2).Value = "Preço Mediano";
                ws.Cell(2, 1).Value = "4001";
                ws.Cell(2, 2).Value = 1234.5;            // número
                ws.Cell(3, 1).Value = "4002";
                ws.Cell(3, 2).Value = "2.345,60";        // texto em formato BR
                wb.SaveAs(caminho);
            }
            var r = SinapiOfficialPriceImporter.ImportFromFile(caminho);
            Assert.Equal(1234.5m, r.PricesByNormalizedCode["4001"]);
            Assert.Equal(2345.6m, r.PricesByNormalizedCode["4002"]);
            Assert.Equal("MG", r.StateUf);
        }

        [Fact]
        public void Arquivo_Sem_Colunas_Reconheciveis_Gera_Erro_Claro()
        {
            string arquivo = Csv("Nada;Util\nabc;def\n");
            Assert.Throws<InvalidOperationException>(() => SinapiOfficialPriceImporter.ImportFromFile(arquivo));
        }
    }
}
