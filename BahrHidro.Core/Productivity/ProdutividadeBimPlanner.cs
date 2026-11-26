using System;
using System.Collections.Generic;
using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Productivity
{
    public sealed class ProdutividadeBimOpcoes
    {
        public bool CortarTubosComerciais { get; set; } = true;
        /// <summary>Desativado por padrão (auditoria E10): luvas são simétricas; girar conexões ligadas desfaz ligações.</summary>
        public bool InverterLuvasFluxo { get; set; } = false;
        /// <summary>Desconto da bolsa no comprimento útil de cada barra (m) — ajustar conforme o fabricante.</summary>
        public double DescontoBolsaMetros { get; set; } = 0.05;
        /// <summary>Com tubos selecionados no Revit, cortar só a seleção (padrão); sem seleção, o modelo inteiro.</summary>
        public bool CortarSomenteSelecao { get; set; } = true;
        public bool AdicionarBuchaLatao { get; set; } = true;
        public bool NumerarPecasEConexoes { get; set; } = true;
        public bool NumerarColunasVerticais { get; set; } = true;
        public bool NumerarCaixasEPocosCX { get; set; } = true;
        public bool TracejarTubosVistaAtual { get; set; } = false;
        public bool UnificarParametrosETabelas { get; set; } = true;
        public bool GerarRamaisPorAmbiente { get; set; } = false;
    }

    public static class ProdutividadeBimPlanner
    {
        // Callback registrado pelo BahrHidro.Revit na inicialização do Revit 2026
        public static Func<ProdutividadeBimOpcoes, string>? ExecutarProdutividadeCallback { get; set; }

        /// <summary>
        /// Retorna o comprimento comercial padrão da barra (em metros) conforme o material do tubo:
        /// PVC = 6,0 m | Cobre = 5,0 m | CPVC / PPR = 3,0 m.
        /// </summary>
        public static (double ComprimentoMetros, string MaterialNormalizado) ObterBarraComercialMetros(string? nomeTipoOuMaterial)
        {
            string s = (nomeTipoOuMaterial ?? string.Empty).ToLowerInvariant();

            if (s.Contains("cpvc") || s.Contains("aquatherm") || s.Contains("ppr") || s.Contains("termofus"))
                return (3.0, "CPVC/PPR (3,0 m)");

            if (s.Contains("cobre") || s.Contains("copper") || s.Contains("eluma"))
                return (5.0, "Cobre (5,0 m)");

            // Padrão PVC Soldável / Esgoto / Série R
            return (6.0, "PVC (6,0 m)");
        }

        public static string ObterPrefixoColuna(string? nomeSistema)
        {
            // Classificação por palavras inteiras (antes: Contains("es") numerava colunas
            // de "Domestic Cold Water" como TQ e Contains("ve") numerava "AF Nível 1" como CV).
            return ObterPrefixoColuna(SistemaHidraulicoClassifier.ClassificarPorNome(nomeSistema));
        }

        /// <summary>Sobrecarga preferencial com a disciplina já resolvida pela camada Revit.</summary>
        public static string ObterPrefixoColuna(DisciplinaHidraulica disciplina)
            => SistemaHidraulicoClassifier.PrefixoColuna(disciplina);
    }
}
