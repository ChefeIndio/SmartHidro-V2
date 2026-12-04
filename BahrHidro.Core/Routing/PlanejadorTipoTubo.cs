using System.Globalization;
using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Routing
{
    public enum ClasseConexao { Desconhecida, Joelho, Te, Reducao, Uniao, Tampao }

    /// <summary>Peça de conexão (FamilySymbol da categoria Pipe Fitting) carregada no projeto, sem tipos do Revit.
    /// <c>Classe</c> = a do parâmetro "Part Type" da família, quando existe; Desconhecida = decidir pelo nome.</summary>
    public sealed record ConexaoTemplate(long Id, string? Familia, string? Tipo, ClasseConexao Classe, long FamiliaId = 0);

    public enum GrupoConexao { Joelho, Juncao }

    /// <summary>
    /// Regras puras (testáveis) para montar um tipo de tubo utilizável quando o projeto só tem "Default" ou o tipo não tem peça para o
    /// diâmetro: quais famílias carregadas são candidatas a joelho/tê, em que ordem testá-las, como nomear o tipo novo e o que dizer
    /// ao usuário quando não há como seguir. Carregar uma família (.rfa) só traz PEÇAS; o PipeType e a vinculação nas Preferências
    /// de Roteamento são do tipo de tubo, e é aqui que se decide como criá-los.
    /// </summary>
    public static class PlanejadorTipoTubo
    {
        public const string NomePadraoNovoTipo = "PVC - Smart Hidro";

        // ---------------------------------------------------------------- peças inválidas e linhas incompatíveis
        /// <summary>Família/peça auxiliar que o fabricante ou o escritório marcou para NÃO uso ("ZNãoUsar", "Z Nao Usar", "Do Not Use").</summary>
        public static bool Bloqueada(string? familia, string? tipo = null)
        {
            string j = string.Join("", SistemaHidraulicoClassifier.Tokenizar((familia ?? "") + " " + (tipo ?? "")));
            return j.Contains("naousar") || j.Contains("naousa") || j.Contains("donotuse");
        }

        public enum LinhaConexao { Soldavel, Roscavel, JuntaElastica }

        /// <summary>Linhas citadas no nome ("Soldável", "Roscável", "Junta Elástica"). Vazio = o nome não diz (não restringe).</summary>
        public static HashSet<LinhaConexao> Linhas(string? nome)
        {
            var r = new HashSet<LinhaConexao>();
            var w = SistemaHidraulicoClassifier.Tokenizar(nome);
            if (w.Any(p => p is "soldavel" or "sold" or "soldable" or "soldaveis")) r.Add(LinhaConexao.Soldavel);
            if (w.Any(p => p is "roscavel" or "rosca" or "rosc" or "rosqueavel" or "threaded" or "bsp" or "npt" or "roscaveis")) r.Add(LinhaConexao.Roscavel);
            if (w.Any(p => p is "elastica" or "jei" or "elastico")) r.Add(LinhaConexao.JuntaElastica);
            return r;
        }

        /// <summary>Nunca mistura linhas: conexão Roscável em tubo Soldável (ou o inverso) é recusada. Se um dos lados não cita a linha, aceita.</summary>
        public static bool LinhasCompativeis(string? nomeTipoTubo, string? nomeConexao)
        {
            var a = Linhas(nomeTipoTubo); var b = Linhas(nomeConexao);
            return a.Count == 0 || b.Count == 0 || a.Overlaps(b);
        }

        /// <summary>Peça que pode entrar nas Preferências de Roteamento do tipo de tubo: não bloqueada e da mesma linha.</summary>
        public static bool Permitida(string? familia, string? tipoConexao, string? nomeTipoTubo)
            => !Bloqueada(familia, tipoConexao) && LinhasCompativeis(nomeTipoTubo, (familia ?? "") + " " + (tipoConexao ?? ""));

        /// <summary>Nome do tipo de tubo criado para as famílias do usuário: o da própria família (ou o prefixo comum quando há mais de uma). Null = nada a nomear.</summary>
        public static string? NomeTipoDaFamilia(IEnumerable<string?>? familias)
        {
            var nomes = (familias ?? Array.Empty<string?>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (nomes.Count == 0) return null;
            if (nomes.Count == 1) return nomes[0];
            var partes = nomes.Select(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
            var comum = new List<string>();
            for (int i = 0; i < partes.Min(x => x.Length); i++)
            {
                if (partes.All(x => string.Equals(x[i], partes[0][i], StringComparison.OrdinalIgnoreCase))) comum.Add(partes[0][i]); else break;
            }
            return comum.Count > 0 ? string.Join(" ", comum) : nomes.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).First();
        }

        public static ClasseConexao ClassePorNome(string? familia, string? tipo)
        {
            var w = SistemaHidraulicoClassifier.Tokenizar((familia ?? "") + " " + (tipo ?? ""));
            if (w.Any(p => p.StartsWith("joelho") || p.StartsWith("cotovelo") || p.StartsWith("elbow") || p.StartsWith("codo") || p == "curva")) return ClasseConexao.Joelho;
            if (w.Any(p => p is "te" or "tee" or "wye" or "derivacao" or "juncao" or "junction" or "ye" or "y")) return ClasseConexao.Te;
            if (w.Any(p => p.StartsWith("reduc") || p.StartsWith("transition") || p.StartsWith("transicao"))) return ClasseConexao.Reducao;
            if (w.Any(p => p.StartsWith("luva") || p.StartsWith("union") || p.StartsWith("coupling") || p.StartsWith("uniao"))) return ClasseConexao.Uniao;
            if (w.Any(p => p.StartsWith("cap") || p.StartsWith("tampao"))) return ClasseConexao.Tampao;
            return ClasseConexao.Desconhecida;
        }

        public static ClasseConexao ClasseEfetiva(ConexaoTemplate c)
            => c.Classe != ClasseConexao.Desconhecida ? c.Classe : ClassePorNome(c.Familia, c.Tipo);

        private static bool Serve(ClasseConexao c, GrupoConexao g) => g == GrupoConexao.Joelho ? c == ClasseConexao.Joelho : c == ClasseConexao.Te;

        /// <summary>Candidatas do grupo, na ordem em que devem ser testadas: nome que cita o diâmetro primeiro, "aninhada" por último, Id como desempate.</summary>
        /// <param name="familiasIndicadas">Ids das famílias que o USUÁRIO indicou (as que acabou de carregar): vêm antes de qualquer outra.</param>
        /// <param name="somenteIndicadas">Com indicadas existentes para o grupo, só elas são candidatas: o plugin não troca por outra família.</param>
        public static List<ConexaoTemplate> Candidatas(IEnumerable<ConexaoTemplate>? conexoes, GrupoConexao grupo, double diametroMm,
            IReadOnlySet<long>? familiasIndicadas = null, bool somenteIndicadas = false, string? nomeTipoTubo = null)
        {
            if (conexoes == null) return new List<ConexaoTemplate>();
            bool Ind(ConexaoTemplate c) => familiasIndicadas != null && c.FamiliaId != 0 && familiasIndicadas.Contains(c.FamiliaId);
            var todas = conexoes.Where(c => c != null && Serve(ClasseEfetiva(c), grupo) && !Bloqueada(c.Familia, c.Tipo) && (nomeTipoTubo == null || LinhasCompativeis(nomeTipoTubo, (c.Familia ?? "") + " " + (c.Tipo ?? "")))).GroupBy(c => c.Id).Select(g => g.First()).ToList();
            if (somenteIndicadas && todas.Any(Ind)) todas = todas.Where(Ind).ToList();
            return todas.OrderBy(c => Ind(c) ? 0 : 1).ThenBy(c => Pontuar(c, diametroMm)).ThenBy(c => c.Id).ToList();
        }

        /// <summary>Há peça do grupo entre as famílias indicadas pelo usuário?</summary>
        public static bool TemIndicadas(IEnumerable<ConexaoTemplate>? conexoes, GrupoConexao grupo, IReadOnlySet<long>? familiasIndicadas)
            => familiasIndicadas != null && familiasIndicadas.Count > 0 && Candidatas(conexoes, grupo, 0, familiasIndicadas, true).Any(c => c.FamiliaId != 0 && familiasIndicadas.Contains(c.FamiliaId));

        /// <summary>A família que o usuário escolheu/carregou não tem peça compatível neste diâmetro: diz qual família, qual peça e qual diâmetro.</summary>
        public static string MensagemFamiliaSemPeca(string? tipoTubo, double diametroMm, string peca, IEnumerable<string?> familias, string? detalhe)
        {
            var nomes = (familias ?? Array.Empty<string?>()).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToList();
            string fam = nomes.Count == 0 ? "(nenhuma)" : string.Join(", ", nomes.Select(f => $"'{f}'"));
            string o = $"A família de {peca} {fam}, usada pelo tipo de tubo '{tipoTubo}', não tem peça compatível em Ø {diametroMm:F0} mm.";
            if (!string.IsNullOrWhiteSpace(detalhe)) o += $" ({detalhe})";
            o += $"\nO Smart Hidro não trocou a sua família por outra. Carregue o {peca} Ø {diametroMm:F0} mm dessa família (ou um tipo dela com esse diâmetro), ou escolha outro diâmetro.";
            return o;
        }

        private static int Pontuar(ConexaoTemplate c, double dnMm)
        {
            string nome = (c.Familia ?? "") + " " + (c.Tipo ?? "");
            int p = 0;
            if (dnMm > 0 && CitaDiametro(nome, dnMm)) p -= 10;
            if (nome.Contains("aninhad", StringComparison.OrdinalIgnoreCase)) p += 5;
            return p;
        }

        /// <summary>O nome contém o diâmetro como número inteiro isolado ("25", "Ø25", "DN 25", "25mm"), sem casar "125" ou "250".</summary>
        public static bool CitaDiametro(string? nome, double dnMm)
        {
            if (string.IsNullOrWhiteSpace(nome) || dnMm <= 0) return false;
            string alvo = Math.Round(dnMm).ToString(CultureInfo.InvariantCulture);
            // número isolado: não casa "125", "250" nem "1,25"; aceita "25", "DN 25", "Ø25", "25mm"
            return System.Text.RegularExpressions.Regex.IsMatch(nome, $@"(?<![\d.,]){alvo}(?!\d|[.,]\d)");
        }

        /// <summary>Nome livre para o tipo novo: "PVC - Smart Hidro", "PVC - Smart Hidro (2)"… (acento e caixa ignorados).</summary>
        public static string NomeUnico(string? baseNome, IEnumerable<string?> existentes)
        {
            string b = string.IsNullOrWhiteSpace(baseNome) ? NomePadraoNovoTipo : baseNome.Trim();
            var usados = new HashSet<string>((existentes ?? Array.Empty<string?>()).Select(Norm));
            if (!usados.Contains(Norm(b))) return b;
            for (int i = 2; i < 10_000; i++) { string n = $"{b} ({i})"; if (!usados.Contains(Norm(n))) return n; }
            return b + " (novo)";
        }

        private static string Norm(string? s) => string.Join("", SistemaHidraulicoClassifier.Tokenizar(s));

        /// <summary>Mensagem acionável quando nenhuma peça passou no teste de conexão.</summary>
        public static string MensagemSemConexao(string? nomeTipo, double diametroMm, IReadOnlyCollection<ConexaoTemplate>? conexoes, bool joelhoOk, bool teOk, string? detalhe)
        {
            var lista = conexoes ?? Array.Empty<ConexaoTemplate>();
            int nj = lista.Count(c => ClasseEfetiva(c) == ClasseConexao.Joelho), nt = lista.Count(c => ClasseEfetiva(c) == ClasseConexao.Te);
            var faltam = new List<string>();
            if (!joelhoOk) faltam.Add("joelho");
            if (!teOk) faltam.Add("tê");
            string o = $"O tipo de tubo '{nomeTipo}' não tem {string.Join(" e ", faltam)} que o Revit consiga inserir em Ø {diametroMm:F0} mm.";
            if (!string.IsNullOrWhiteSpace(detalhe)) o += $" ({detalhe})";
            o += $"\nO projeto tem {nj} família(s) de joelho e {nt} de tê/derivação carregadas.\n";
            o += nj == 0 || nt == 0
                ? "Carregue (botão 'Carregar famílias (.rfa)…') famílias de joelho 90° e de tê da categoria Conexões de Tubulação. O Smart Hidro cria o tipo de tubo e vincula as peças sozinho."
                : $"As famílias carregadas não atendem Ø {diametroMm:F0} mm. Carregue joelho e tê que tenham esse diâmetro, ou escolha outro diâmetro/tipo de tubo.";
            return o;
        }
    }

    /// <summary>Arquivos CAD importados que são só referência (cobertura, telhado, moldura) e não trazem aparelhos: não entram na detecção.</summary>
    public static class FiltroOrigemCad
    {
        public static bool Ignorar(string? nomeArquivoOuCategoria)
        {
            var w = SistemaHidraulicoClassifier.Tokenizar(nomeArquivoOuCategoria);
            return w.Any(p => p is "cobertura" or "telhado" or "roof" or "carimbo" or "moldura" or "folha");
        }
    }
}
