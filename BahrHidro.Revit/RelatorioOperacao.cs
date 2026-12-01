using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Relatório de falhas e avisos de UMA operação do Smart Hidro no Revit.
    ///
    /// Auditoria C13: o código tinha 158 "catch {}" vazios e nenhuma coleta de falhas do Revit;
    /// conexões não criadas, tubos soltos e transações revertidas passavam despercebidos e as
    /// mensagens finais informavam apenas quantidades criadas. Agora:
    ///   • cada operação abre um escopo (RelatorioOperacao.Iniciar);
    ///   • exceções capturadas são registradas com arquivo, método e linha (Registrar);
    ///   • avisos e erros do Revit chegam pelo pré-processador de falhas (SmartHidroTransacoes);
    ///   • ao final, o usuário vê o resumo e pode selecionar os elementos envolvidos;
    ///   • fora de qualquer escopo, os registros vão para %APPDATA%\BahrHidro\Logs.
    /// Toda a execução acontece na thread da API do Revit (ExternalEvent/IExternalCommand).
    /// </summary>
    public sealed class RelatorioOperacao : IDisposable
    {
        private const int LimiteRegistros = 300;

        [ThreadStatic] private static Stack<RelatorioOperacao>? _pilha;

        public sealed record Entrada(string Tipo, string Mensagem, string Origem, IReadOnlyList<ElementId> Elementos);

        private readonly List<Entrada> _entradas = new();
        private readonly Dictionary<string, int> _repeticoes = new();

        public string NomeOperacao { get; }
        public IReadOnlyList<Entrada> Entradas => _entradas;
        public int TotalFalhas => _entradas.Count(e => e.Tipo == TipoFalha) + _repeticoes.Where(r => r.Key.StartsWith(TipoFalha)).Sum(r => r.Value);
        public int TotalAvisos => _entradas.Count(e => e.Tipo != TipoFalha);
        public bool TemRegistros => _entradas.Count > 0;
        public bool TransacaoRevertida { get; private set; }

        public const string TipoFalha = "Falha";
        public const string TipoAvisoRevit = "Aviso do Revit";
        public const string TipoErroRevit = "Erro do Revit";
        public const string TipoResolvido = "Resolvido automaticamente";
        public const string TipoNorma = "Verificação normativa";

        private RelatorioOperacao(string nome) => NomeOperacao = nome;

        public static RelatorioOperacao? Atual => _pilha != null && _pilha.Count > 0 ? _pilha.Peek() : null;

        /// <summary>Abre um escopo de relatório; use com "using".</summary>
        public static RelatorioOperacao Iniciar(string nomeOperacao)
        {
            _pilha ??= new Stack<RelatorioOperacao>();
            var r = new RelatorioOperacao(nomeOperacao);
            _pilha.Push(r);
            return r;
        }

        public void Dispose()
        {
            if (_pilha != null && _pilha.Count > 0 && ReferenceEquals(_pilha.Peek(), this))
                _pilha.Pop();

            // Escopo aninhado: repassa as entradas ao escopo externo para que nada se perca
            var externo = Atual;
            if (externo != null)
            {
                foreach (var e in _entradas) externo.Adicionar(e);
                if (TransacaoRevertida) externo.TransacaoRevertida = true;
            }
            else if (_entradas.Count > 0)
            {
                GravarEmArquivo(this);
            }
        }

        /// <summary>
        /// Registra uma exceção capturada. Substitui os antigos "catch {}" — a operação segue,
        /// mas a falha fica visível no resumo final.
        /// </summary>
        public static void Registrar(
            Exception ex,
            string? contexto = null,
            ElementId? elemento = null,
            [CallerMemberName] string membro = "",
            [CallerFilePath] string arquivo = "",
            [CallerLineNumber] int linha = 0)
        {
            string origem = $"{Path.GetFileNameWithoutExtension(arquivo)}.{membro}:{linha}";
            string msg = string.IsNullOrWhiteSpace(contexto) ? ex.Message : $"{contexto}: {ex.Message}";
            var entrada = new Entrada(TipoFalha, msg, origem, elemento != null ? new[] { elemento } : Array.Empty<ElementId>());
            AdicionarNoAtualOuArquivo(entrada);
        }

        /// <summary>Registra um aviso de verificação (ex.: limite de tabela normativa excedido).</summary>
        public static void RegistrarAviso(string mensagem, ElementId? elemento = null,
            [CallerMemberName] string membro = "", [CallerFilePath] string arquivo = "", [CallerLineNumber] int linha = 0)
        {
            var entrada = new Entrada(TipoNorma, mensagem, $"{Path.GetFileNameWithoutExtension(arquivo)}.{membro}:{linha}",
                elemento != null ? new[] { elemento } : Array.Empty<ElementId>());
            AdicionarNoAtualOuArquivo(entrada);
        }

        internal static void RegistrarFalhaRevit(string tipo, string mensagem, ICollection<ElementId> elementos, string transacao)
        {
            var entrada = new Entrada(tipo, mensagem, $"Transação \"{transacao}\"", elementos.ToList());
            AdicionarNoAtualOuArquivo(entrada);
        }

        internal static void MarcarTransacaoRevertida(string transacao)
        {
            var atual = Atual;
            var entrada = new Entrada(TipoErroRevit, "A transação foi REVERTIDA pelo Revit; nenhuma alteração desta etapa foi gravada.", $"Transação \"{transacao}\"", Array.Empty<ElementId>());
            if (atual != null) atual.TransacaoRevertida = true;
            AdicionarNoAtualOuArquivo(entrada);
        }

        /// <summary>Garante que a reversão apareça no relatório mesmo quando o preprocessador de falhas não chegou a registrá-la.</summary>
        internal static void RegistrarReversaSeAusente(string transacao)
        {
            var atual = Atual;
            if (atual != null && atual.TransacaoRevertida) return;
            MarcarTransacaoRevertida(transacao);
        }

        /// <summary>Depois que uma nova tentativa (modo tolerante) grava com sucesso, a reversão da 1ª tentativa deixa de ser o resultado final.</summary>
        internal static void RecuperadoPorNovaTentativa()
        {
            var atual = Atual;
            if (atual != null) atual.TransacaoRevertida = false;
        }

        private static void AdicionarNoAtualOuArquivo(Entrada entrada)
        {
            var atual = Atual;
            if (atual != null)
            {
                atual.Adicionar(entrada);
                return;
            }
            var avulso = new RelatorioOperacao("Fora de operação");
            avulso.Adicionar(entrada);
            GravarEmArquivo(avulso);
        }

        private void Adicionar(Entrada entrada)
        {
            // Agrupa repetições da mesma falha no mesmo ponto do código (ex.: dentro de laços)
            string chave = $"{entrada.Tipo}|{entrada.Origem}|{entrada.Mensagem}";
            var existente = _entradas.FirstOrDefault(e => $"{e.Tipo}|{e.Origem}|{e.Mensagem}" == chave);
            if (existente != null)
            {
                if (entrada.Elementos.Count > 0)
                {
                    int idx = _entradas.IndexOf(existente);
                    _entradas[idx] = existente with { Elementos = existente.Elementos.Concat(entrada.Elementos).Distinct().ToList() };
                }
                _repeticoes[chave] = _repeticoes.TryGetValue(chave, out int n) ? n + 1 : 1;
                return;
            }
            if (_entradas.Count >= LimiteRegistros)
            {
                _repeticoes["__excedente"] = _repeticoes.TryGetValue("__excedente", out int x) ? x + 1 : 1;
                return;
            }
            _entradas.Add(entrada);
        }

        public IReadOnlyList<ElementId> ElementosEnvolvidos()
            => _entradas.SelectMany(e => e.Elementos).Where(id => id != null && id != ElementId.InvalidElementId).Distinct().ToList();

        /// <summary>Texto para anexar às mensagens finais das operações.</summary>
        public string Resumo(int maximoLinhas = 12)
        {
            if (_entradas.Count == 0) return string.Empty;

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine(TransacaoRevertida
                ? "⚠ RELATÓRIO DA OPERAÇÃO — houve transação revertida:"
                : $"⚠ RELATÓRIO DA OPERAÇÃO — {_entradas.Count} ocorrência(s) a revisar:");

            foreach (var grupo in _entradas.GroupBy(e => e.Tipo).OrderByDescending(g => g.Key == TipoErroRevit || g.Key == TipoFalha))
            {
                sb.AppendLine($"[{grupo.Key}]");
                foreach (var e in grupo.Take(maximoLinhas))
                {
                    string chave = $"{e.Tipo}|{e.Origem}|{e.Mensagem}";
                    string rep = _repeticoes.TryGetValue(chave, out int n) ? $" (×{n + 1})" : "";
                    string ids = e.Elementos.Count > 0 ? $" — ids: {string.Join(", ", e.Elementos.Take(6).Select(i => i.Value))}" : "";
                    sb.AppendLine($"  • {e.Mensagem}{rep}{ids}");
                }
                if (grupo.Count() > maximoLinhas)
                    sb.AppendLine($"  … e mais {grupo.Count() - maximoLinhas}.");
            }
            if (_repeticoes.TryGetValue("__excedente", out int exc))
                sb.AppendLine($"  … {exc} registro(s) adicionais omitidos.");
            sb.Append($"Detalhes técnicos em: {PastaLogs()}");
            return sb.ToString();
        }

        /// <summary>
        /// Exibe o resumo ao usuário (se houver registros) com opção de selecionar os elementos envolvidos.
        /// Grava também o relatório completo em arquivo.
        /// </summary>
        public void MostrarSeNecessario(UIApplication? uiApp, string titulo = "Smart Hidro — Relatório da operação")
        {
            if (_entradas.Count == 0) return;
            GravarEmArquivo(this);

            var ids = ElementosEnvolvidos();
            var dlg = new TaskDialog(titulo)
            {
                MainInstruction = TransacaoRevertida ? "A operação foi revertida pelo Revit." : "A operação terminou com ocorrências.",
                MainContent = Resumo(10).Trim(),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            if (ids.Count > 0 && uiApp?.ActiveUIDocument != null)
                dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"Selecionar os {ids.Count} elemento(s) envolvido(s) no modelo");

            if (dlg.Show() == TaskDialogResult.CommandLink1 && uiApp?.ActiveUIDocument != null)
            {
                try
                {
                    var doc = uiApp.ActiveUIDocument.Document;
                    var validos = ids.Where(id => doc.GetElement(id) != null).ToList();
                    uiApp.ActiveUIDocument.Selection.SetElementIds(validos);
                }
                catch (Exception ex)
                {
                    GravarLinhaLog($"Falha ao selecionar elementos do relatório: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Mostra a mensagem final de uma operação acrescida do relatório do escopo atual (se houver),
        /// com opção de selecionar os elementos envolvidos. Substitui TaskDialog.Show nos handlers.
        /// </summary>
        public static void MostrarResultado(UIApplication? uiApp, string titulo, string conteudo)
        {
            var atual = Atual;
            if (atual == null || !atual.TemRegistros)
            {
                TaskDialog.Show(titulo, conteudo);
                return;
            }

            GravarEmArquivo(atual);
            var ids = atual.ElementosEnvolvidos();
            var dlg = new TaskDialog(titulo)
            {
                MainInstruction = atual.TransacaoRevertida ? "Atenção: parte da operação foi revertida pelo Revit." : "Operação concluída com ocorrências.",
                MainContent = (conteudo + atual.Resumo(8)).Trim(),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            if (ids.Count > 0 && uiApp?.ActiveUIDocument != null)
                dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"Selecionar os {ids.Count} elemento(s) envolvido(s) no modelo");

            if (dlg.Show() == TaskDialogResult.CommandLink1 && uiApp?.ActiveUIDocument != null)
            {
                try
                {
                    var doc = uiApp.ActiveUIDocument.Document;
                    uiApp.ActiveUIDocument.Selection.SetElementIds(ids.Where(id => doc.GetElement(id) != null).ToList());
                }
                catch (Exception ex)
                {
                    GravarLinhaLog($"Falha ao selecionar elementos do relatório: {ex.Message}");
                }
            }
            atual._entradas.Clear(); // já exibido; evita repetir no escopo externo
            atual._repeticoes.Clear();
        }

        public static string PastaLogs()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BahrHidro", "Logs");

        private static void GravarEmArquivo(RelatorioOperacao r)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} | {r.NomeOperacao} ===");
                foreach (var e in r._entradas)
                {
                    string ids = e.Elementos.Count > 0 ? $" | ids: {string.Join(",", e.Elementos.Select(i => i.Value))}" : "";
                    sb.AppendLine($"[{e.Tipo}] {e.Mensagem} | {e.Origem}{ids}");
                }
                GravarLinhaLog(sb.ToString());
            }
            catch
            {
                // Último recurso: falha ao gravar o próprio log não pode derrubar o Revit.
            }
        }

        private static void GravarLinhaLog(string texto)
        {
            try
            {
                string pasta = PastaLogs();
                Directory.CreateDirectory(pasta);
                File.AppendAllText(Path.Combine(pasta, $"smarthidro-{DateTime.Now:yyyyMMdd}.log"), texto + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Último recurso: falha ao gravar o próprio log não pode derrubar o Revit.
            }
        }
    }

    /// <summary>
    /// Pré-processador de falhas aplicado a todas as transações do Smart Hidro.
    ///   • avisos: removidos do diálogo modal e registrados no relatório;
    ///   • erros com resolução padrão: resolvidos (equivale ao botão padrão do Revit) e registrados;
    ///   • erros sem resolução: transação revertida e registrada — nunca mais "commit" silencioso.
    /// </summary>
    public sealed class ColetorDeFalhasSmartHidro : IFailuresPreprocessor
    {
        private readonly string _nomeTransacao;
        private readonly bool _resolverErros;
        private readonly Func<ElementId, bool>? _podeExcluir;

        /// <param name="podeExcluir">
        /// Modo tolerante (2ª tentativa de um traçado): se TODOS os elementos do erro foram criados nesta operação, aplica a resolução
        /// "excluir" em vez de reverter tudo. O elemento removido (em geral um tubo curto demais) vai para o relatório.
        /// </param>
        /// <param name="resolverErros">
        /// true: erros com resolução padrão são resolvidos (equivale ao botão padrão do Revit);
        /// false (modo estrito): qualquer erro reverte a transação — usado em operações geométricas
        /// em que a "resolução padrão" costuma ser excluir conexões.
        /// </param>
        /// <summary>Elementos apontados pelo Revit no erro que reverteu a última transação (para uma nova tentativa sem eles).</summary>
        public static readonly HashSet<long> IdsDoUltimoErro = new();

        public ColetorDeFalhasSmartHidro(string nomeTransacao, bool resolverErros = true, Func<ElementId, bool>? podeExcluir = null)
        {
            _nomeTransacao = nomeTransacao;
            _resolverErros = resolverErros;
            _podeExcluir = podeExcluir;
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            bool resolveuAlgo = false;
            foreach (FailureMessageAccessor f in fa.GetFailureMessages())
            {
                var ids = f.GetFailingElementIds();
                string texto = f.GetDescriptionText();

                if (f.GetSeverity() == FailureSeverity.Warning)
                {
                    RelatorioOperacao.RegistrarFalhaRevit(RelatorioOperacao.TipoAvisoRevit, texto, ids, _nomeTransacao);
                    fa.DeleteWarning(f);
                }
                else if (_resolverErros && f.HasResolutions() && !f.HasResolutionOfType(FailureResolutionType.DeleteElements))
                {
                    RelatorioOperacao.RegistrarFalhaRevit(RelatorioOperacao.TipoResolvido, texto, ids, _nomeTransacao);
                    fa.ResolveFailure(f);
                    resolveuAlgo = true;
                }
                else if (_podeExcluir != null && f.HasResolutions() && f.HasResolutionOfType(FailureResolutionType.DeleteElements)
                         && ids.Count > 0 && ids.All(_podeExcluir))
                {
                    RelatorioOperacao.RegistrarFalhaRevit(RelatorioOperacao.TipoResolvido,
                        texto + " — elemento criado por esta operação foi removido (trecho curto demais para as peças); ligue/ajuste esse ponto manualmente", ids, _nomeTransacao);
                    fa.ResolveFailure(f);
                    resolveuAlgo = true;
                }
                else
                {
                    // A resolução padrão de vários erros é EXCLUIR elementos: aplicá-la apagaria, em silêncio, conexões ou tubos
                    // gerados pelo plugin. Em vez disso a operação é revertida e o motivo é informado.
                    string detalheResolucao = string.Empty;
                    if (f.HasResolutions())
                    {
                        try { detalheResolucao = $" (o Revit só oferecia: \"{f.GetDefaultResolutionCaption()}\" — não aplicado para não excluir elementos gerados)"; }
                        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { detalheResolucao = " (o Revit só oferecia excluir elementos — não aplicado)"; }
                    }
                    RelatorioOperacao.RegistrarFalhaRevit(RelatorioOperacao.TipoErroRevit, texto + detalheResolucao, ids, _nomeTransacao);
                    foreach (var id in ids) IdsDoUltimoErro.Add(id.Value);
                    RelatorioOperacao.MarcarTransacaoRevertida(_nomeTransacao);
                    return FailureProcessingResult.ProceedWithRollBack;
                }
            }
            return resolveuAlgo ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
        }
    }

    /// <summary>Fábrica de transações do Smart Hidro, todas com o coletor de falhas configurado.</summary>
    public static class SmartHidroTransacoes
    {
        /// <summary>Transação em modo estrito: avisos registrados; qualquer erro reverte tudo e é registrado.</summary>
        public static Transaction CriarEstrita(Document doc, string nome)
        {
            var t = new Transaction(doc, nome);
            var opcoes = t.GetFailureHandlingOptions();
            opcoes.SetFailuresPreprocessor(new ColetorDeFalhasSmartHidro(nome, resolverErros: false));
            opcoes.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(opcoes);
            return t;
        }

        /// <summary>Transação tolerante: erros cuja única saída é excluir elementos recém-criados removem esses elementos em vez de reverter tudo.</summary>
        public static Transaction CriarTolerante(Document doc, string nome, Func<ElementId, bool> podeExcluir)
        {
            var t = new Transaction(doc, nome);
            var opcoes = t.GetFailureHandlingOptions();
            opcoes.SetFailuresPreprocessor(new ColetorDeFalhasSmartHidro(nome, true, podeExcluir));
            opcoes.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(opcoes);
            return t;
        }

        public static Transaction Criar(Document doc, string nome)
        {
            var t = new Transaction(doc, nome);
            var opcoes = t.GetFailureHandlingOptions();
            opcoes.SetFailuresPreprocessor(new ColetorDeFalhasSmartHidro(nome));
            opcoes.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(opcoes);
            return t;
        }
    }
}
