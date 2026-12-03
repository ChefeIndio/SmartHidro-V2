using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BahrHidro.Core.Routing;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Verificações do plano ANTES de criar tubos: colisões/sobreposições, quantitativo previsto e (multi-pavimento) continuidade e esquema vertical.
    /// Só lê o plano do Core e escreve arquivos na pasta de logs; nunca altera o modelo.
    /// </summary>
    internal static class AnalisePlanoTracado
    {
        /// <returns>Quantidade de falhas de ambiente (área externa, fora de ambiente, ambiente sem aparelho).</returns>
        public static int Executar(PlanoDeTracado plano, ResultadoMultiPiso? multi, List<string> logs, IReadOnlyList<AmbienteCena>? ambientes = null)
        {
            int foraDoAmbiente = 0;
            string carimbo = DateTime.Now.ToString("yyyyMMdd-HHmmss");

            try
            {
                var conflitos = VerificadorColisoes.Verificar(plano.Segmentos);
                foreach (var c in conflitos.Take(10))
                {
                    string msg = c.Tipo == TipoConflito.Sobreposicao
                        ? $"Tubos sobrepostos no plano: '{c.RotuloA}' e '{c.RotuloB}' (um volta sobre o outro). O Revit pode recusar a ligação."
                        : $"Folga insuficiente entre sistemas: '{c.RotuloA}' x '{c.RotuloB}' ({c.DistanciaLivreM * 100:F1} cm entre as superfícies; mínimo 2 cm).";
                    logs.Add("[Colisão] " + msg);
                    RelatorioOperacao.RegistrarAviso(msg);
                }
                if (conflitos.Count > 10) logs.Add($"[Colisão] … e mais {conflitos.Count - 10} ocorrência(s).");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Verificação de colisões do plano falhou"); }

            try
            {
                // auditoria topológica: pontas soltas, tês sem corrida reta, mais de 3 tubos num ponto, cruzamentos e pedaços curtos
                var falhas = AuditorPlanoTracado.Auditar(plano, ambientes: ambientes);
                foraDoAmbiente = falhas.Count(f => f.Tipo is TipoFalhaPlano.ForaDoAmbiente or TipoFalhaPlano.AreaNaoHidraulica);
                foreach (var f in falhas.Take(12))
                {
                    logs.Add($"[Auditoria do traçado] {f.Mensagem}");
                    RelatorioOperacao.RegistrarAviso("[Auditoria do traçado] " + f.Mensagem);
                }
                if (falhas.Count > 12) logs.Add($"[Auditoria do traçado] … e mais {falhas.Count - 12} ocorrência(s).");
                if (falhas.Count == 0) logs.Add("[Auditoria do traçado] Plano íntegro antes da criação: todas as pontas ligadas, tês com corrida reta, sem cruzamentos.");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Auditoria do traçado falhou"); }

            try
            {
                var q = QuantitativoRede.Calcular(plano);
                logs.Add($"[Quantitativo previsto] {q.ComprimentoTotalM:F2} m de tubo: " +
                         string.Join("; ", q.Tubos.Select(t => $"{t.Sistema} DN {t.DiametroMm:F0}: {t.ComprimentoM:F2} m")) +
                         (q.Conexoes.Count > 0 ? " | Conexões: " + string.Join(", ", q.Conexoes.Select(c => $"{c.Quantidade} {c.Descricao}")) : ""));
                string? arq = Gravar($"smarthidro-quantitativo-{carimbo}.csv", q.ParaCsv(), new UTF8Encoding(true));
                if (arq != null) logs.Add($"[Quantitativo previsto] Planilha salva em {arq}");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Quantitativo do plano falhou"); }

            if (multi == null) return foraDoAmbiente;
            try
            {
                foreach (var m in EsquemaVertical.ValidarContinuidade(multi))
                {
                    logs.Add("[Continuidade vertical] " + m);
                    RelatorioOperacao.RegistrarAviso(m);
                }
                string? arq = Gravar($"smarthidro-esquema-vertical-{carimbo}.svg", EsquemaVertical.GerarSvg(multi), new UTF8Encoding(false));
                if (arq != null) logs.Add($"[Esquema vertical] Diagrama salvo em {arq} (abra no navegador).");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Esquema vertical falhou"); }
            return foraDoAmbiente;
        }

        private static string? Gravar(string nome, string conteudo, Encoding enc)
        {
            try
            {
                string pasta = RelatorioOperacao.PastaLogs();
                Directory.CreateDirectory(pasta);
                string caminho = Path.Combine(pasta, nome);
                File.WriteAllText(caminho, conteudo, enc);
                return caminho;
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, $"Arquivo '{nome}' não gravado");
                return null;
            }
        }
    }
}
