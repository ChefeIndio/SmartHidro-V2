using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Routing
{
    /// <summary>Tipo de tubo (PipeType) do template, sem tipos do Revit. <c>PronoParaRotear</c> = tem joelho e tê nas Preferências de Roteamento.</summary>
    public sealed record TipoTuboTemplate(long Id, string? Nome, bool PronoParaRotear);

    /// <summary>Sistema de tubulação (PipingSystemType) do template. <c>Disciplina</c> vem da classificação do Revit; Indefinida = decidir pelo nome.</summary>
    public sealed record TipoSistemaTemplate(long Id, string? Nome, DisciplinaHidraulica Disciplina);

    /// <param name="TipoTuboId">Tipo de tubo a usar; null = o template não tem nenhum (ver <c>Erro</c>).</param>
    /// <param name="SistemaId">Sistema a usar; null = nenhum compatível: criar um (<c>CriarSistema</c>).</param>
    /// <param name="PrepararTipoTubo">O tipo escolhido ainda não tem joelho/tê: o Revit deve configurar as Preferências de Roteamento.</param>
    public sealed record ResolucaoTemplate(long? TipoTuboId, long? SistemaId, bool CriarSistema, bool PrepararTipoTubo, IReadOnlyList<string> Avisos, string? Erro, bool DuplicarBase = false)
    {
        public bool Ok => Erro == null && TipoTuboId != null;
    }

    /// <summary>
    /// Escolhe o tipo de tubo e o sistema do template para a disciplina pedida, em qualquer idioma de template (PT/EN/ES), sem falso erro:
    /// pedido do usuário válido é mantido; pedido ausente, vazio, "Default", de outra disciplina ou sem joelho/tê é substituído por um
    /// compatível, com aviso. Só dá erro quando o template não tem NENHUM tipo de tubo. Nunca escolhe tipo/sistema de outra disciplina em silêncio.
    /// </summary>
    public static class ResolvedorTemplate
    {
        public static ResolucaoTemplate Resolver(
            DisciplinaHidraulica disciplina, long? tuboPedidoId, long? sistemaPedidoId,
            IReadOnlyList<TipoTuboTemplate>? tubos, IReadOnlyList<TipoSistemaTemplate>? sistemas)
        {
            var avisos = new List<string>();
            var tubosL = Unicos(tubos?.Where(t => t != null), t => t.Nome, t => t.Id);
            var sistL = Unicos(sistemas?.Where(s => s != null), s => s.Nome, s => s.Id);
            var alvo = Alvo(disciplina);

            // ---------- sistema
            long? sistemaId = null; bool criar = false;
            var pedidoS = sistemaPedidoId == null ? null : sistL.FirstOrDefault(s => s.Id == sistemaPedidoId);
            if (pedidoS != null && Compativel(ClasseDoSistema(pedidoS), alvo)) sistemaId = pedidoS.Id;
            else
            {
                var candidato = sistL.Where(s => ClasseDoSistema(s) == alvo)
                    .OrderBy(s => TemSmartHidro(s.Nome) ? 0 : 1).ThenBy(s => s.Id).FirstOrDefault();
                if (candidato != null)
                {
                    sistemaId = candidato.Id;
                    avisos.Add(pedidoS != null
                        ? $"O sistema '{pedidoS.Nome}' não é de {NomeDisciplina(alvo)}: usado '{candidato.Nome}'."
                        : $"Sistema de {NomeDisciplina(alvo)} não selecionado/ausente: usado '{candidato.Nome}'.");
                }
                else if (pedidoS != null && ClasseDoSistema(pedidoS) == DisciplinaHidraulica.Indefinida)
                {
                    sistemaId = pedidoS.Id;   // nome sem pista de disciplina: respeita a escolha do usuário
                    avisos.Add($"O sistema '{pedidoS.Nome}' não indica a disciplina; mantido como escolhido.");
                }
                else
                {
                    criar = true;
                    avisos.Add($"O template não tem sistema de tubulação de {NomeDisciplina(alvo)}: será criado um.");
                }
            }

            // ---------- tipo de tubo
            if (tubosL.Count == 0)
                return new ResolucaoTemplate(null, sistemaId, criar, false, avisos,
                    "O template não tem nenhum Tipo de Tubo (PipeType). Carregue um template hidrossanitário ou importe um tipo de tubo (ex.: PVC Soldável) e tente de novo.");

            var pedidoT = tuboPedidoId == null ? null : tubosL.FirstOrDefault(t => t.Id == tuboPedidoId);
            long tuboId; bool preparar = false, duplicar = false;
            if (pedidoT != null && !EhDefault(pedidoT.Nome))
            {
                // O usuário indicou este tipo de tubo (e as famílias dele): é usado, sempre. Sem peça pronta → o Revit configura ESTE tipo;
                // nome que lembra outra disciplina só gera aviso. Substituir a escolha explícita por outro tipo era o que ignorava a família dele.
                tuboId = pedidoT.Id; preparar = !pedidoT.PronoParaRotear;
                if (EhDeOutraDisciplina(pedidoT.Nome, alvo)) avisos.Add($"O tipo '{pedidoT.Nome}' lembra outra disciplina que não {NomeDisciplina(alvo)}; mantido porque foi escolhido por você.");
                if (preparar) avisos.Add($"O tipo '{pedidoT.Nome}' ainda não tem joelho/tê nas Preferências de Roteamento: serão vinculados.");
            }
            else
            {
                var prontos = tubosL.Where(t => t.PronoParaRotear && !EhDefault(t.Nome)).ToList();
                var escolhido = Melhor(prontos, alvo);
                if (escolhido != null)
                {
                    tuboId = escolhido.Id;
                    avisos.Add(pedidoT == null ? $"Tipo de tubo não selecionado/ausente: usado '{escolhido.Nome}'." : $"O tipo 'Default' não serve para traçar: usado '{escolhido.Nome}'.");
                }
                else
                {
                    // nenhum tipo pronto: configura o tipo do template que o usuário trouxe (nunca cria um tipo genérico a partir do "Default")
                    var base_ = Melhor(tubosL.Where(t => !EhDefault(t.Nome)).ToList(), alvo) ?? tubosL.Where(t => !EhDefault(t.Nome)).OrderBy(t => t.Id).FirstOrDefault();
                    if (base_ == null)
                        return new ResolucaoTemplate(null, sistemaId, criar, false, avisos,
                            "O template só tem o tipo de tubo 'Default'. Carregue a família do fabricante (botão 'Carregar famílias (.rfa)…') e selecione o tipo de tubo dela; o Smart Hidro não cria tipo genérico nem copia peças para o 'Default'.");
                    tuboId = base_.Id; preparar = true;
                    avisos.Add($"Nenhum tipo de tubo do template tem joelho/tê prontos: serão vinculados os de '{base_.Nome}'.");
                }
            }
            return new ResolucaoTemplate(tuboId, sistemaId, criar, preparar, avisos, null, duplicar);
        }

        // ---------------------------------------------------------------- regras de nome

        /// <summary>Disciplina do sistema: a do Revit quando definida; senão pelo nome (PT/EN/ES).</summary>
        public static DisciplinaHidraulica ClasseDoSistema(TipoSistemaTemplate s)
        {
            var d = s.Disciplina != DisciplinaHidraulica.Indefinida ? s.Disciplina : SistemaHidraulicoClassifier.ClassificarPorNome(s.Nome);
            return d == DisciplinaHidraulica.Pluvial ? DisciplinaHidraulica.Esgoto : d;
        }

        private static DisciplinaHidraulica Alvo(DisciplinaHidraulica d) => d == DisciplinaHidraulica.Pluvial ? DisciplinaHidraulica.Esgoto : d == DisciplinaHidraulica.Indefinida ? DisciplinaHidraulica.AguaFria : d;

        private static bool Compativel(DisciplinaHidraulica classe, DisciplinaHidraulica alvo) => classe == alvo;

        private static bool EhDeOutraDisciplina(string? nome, DisciplinaHidraulica alvo)
        {
            var d = SistemaHidraulicoClassifier.ClassificarPorNome(nome);
            if (d == DisciplinaHidraulica.Pluvial) d = DisciplinaHidraulica.Esgoto;
            return d != DisciplinaHidraulica.Indefinida && d != alvo;
        }

        private static TipoTuboTemplate? Melhor(List<TipoTuboTemplate> tubos, DisciplinaHidraulica alvo)
        {
            if (tubos.Count == 0) return null;
            // 1º: nome indica a disciplina pedida; 2º: nome sem pista de disciplina (genérico); nunca o de outra disciplina
            return tubos.Where(t => ClasseDoNome(t.Nome) == alvo).OrderBy(t => TemSmartHidro(t.Nome) ? 0 : 1).ThenBy(t => t.Id).FirstOrDefault()
                ?? tubos.Where(t => ClasseDoNome(t.Nome) == DisciplinaHidraulica.Indefinida && !TokensOutraDisciplina(t.Nome, alvo)).OrderBy(t => TemSmartHidro(t.Nome) ? 0 : 1).ThenBy(t => t.Id).FirstOrDefault();
        }

        private static DisciplinaHidraulica ClasseDoNome(string? nome)
        {
            var d = SistemaHidraulicoClassifier.ClassificarPorNome(nome);
            if (d == DisciplinaHidraulica.Indefinida) d = PorMaterial(nome);
            return d == DisciplinaHidraulica.Pluvial ? DisciplinaHidraulica.Esgoto : d;
        }

        // materiais/linhas comerciais que só existem em uma disciplina (nome do tipo de tubo sem a palavra "fria/quente/esgoto")
        private static DisciplinaHidraulica PorMaterial(string? nome)
        {
            var w = SistemaHidraulicoClassifier.Tokenizar(nome);
            if (w.Any(p => p is "cpvc" or "ppr" or "aquatherm" or "pex")) return DisciplinaHidraulica.AguaQuente;
            if (w.Any(p => p is "sn" or "sr" or "serie" or "dwv")) return DisciplinaHidraulica.Esgoto;
            if (w.Any(p => p is "sold" or "soldavel" or "amanco" or "tigre" or "sch" or "pvc") && !w.Any(p => p is "esgoto" or "sanit")) return DisciplinaHidraulica.AguaFria;
            return DisciplinaHidraulica.Indefinida;
        }

        private static bool TokensOutraDisciplina(string? nome, DisciplinaHidraulica alvo) => EhDeOutraDisciplina(nome, alvo);

        private static bool EhDefault(string? nome) => string.IsNullOrWhiteSpace(nome) || string.Equals(nome.Trim(), "Default", StringComparison.OrdinalIgnoreCase);
        private static bool TemSmartHidro(string? nome) => nome != null && nome.Contains("Smart Hidro", StringComparison.OrdinalIgnoreCase);

        private static string NomeDisciplina(DisciplinaHidraulica d) => d switch
        {
            DisciplinaHidraulica.AguaQuente => "água quente",
            DisciplinaHidraulica.Esgoto => "esgoto/pluvial",
            DisciplinaHidraulica.Ventilacao => "ventilação",
            _ => "água fria"
        };

        /// <summary>Remove duplicados pelo nome (acento/caixa ignorados), mantendo o de menor Id; itens com Id repetido também saem.</summary>
        private static List<T> Unicos<T>(IEnumerable<T>? itens, Func<T, string?> nome, Func<T, long> id)
        {
            if (itens == null) return new List<T>();
            var porId = itens.GroupBy(id).Select(g => g.First());
            return porId.GroupBy(i => string.Join("", SistemaHidraulicoClassifier.Tokenizar(nome(i))) is { Length: > 0 } k ? k : "#" + id(i))
                .Select(g => g.OrderBy(id).First()).OrderBy(id).ToList();
        }
    }
}
