using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace BahrHidro.Core.Recognition
{
    /// <summary>
    /// Assinatura geométrica de uma forma (bloco, grupo, elemento ou desenho explodido). Independe da API do Revit.
    /// O reconhecimento usa o PADRÃO (normalizado por translação e escala do próprio conjunto): proporção, composição relativa
    /// de linhas/arcos/círculos, posição normalizada, direção das linhas, círculo relativo e relação com a parede.
    /// As dimensões absolutas (mm) são apenas referência e NÃO entram na similaridade.
    /// </summary>
    /// <summary>
    /// Primitiva da prévia vetorial NORMALIZADA (origem no centro da caixa orientada, maior eixo em X, unidade = meia-diagonal da caixa).
    /// T = "L" (linha: V = x1,y1,x2,y2), "C" (círculo: V = cx,cy,r) ou "A" (arco/curva: V = x,y,x,y,... pontos da curva).
    /// </summary>
    public sealed class PrimitivaNorm
    {
        public string T { get; set; } = "L";
        public double[] V { get; set; } = Array.Empty<double>();

        public static PrimitivaNorm Linha(double x1, double y1, double x2, double y2) => new() { T = "L", V = new[] { x1, y1, x2, y2 } };
        public static PrimitivaNorm Circulo(double cx, double cy, double r) => new() { T = "C", V = new[] { cx, cy, r } };
        public static PrimitivaNorm Arco(IEnumerable<(double X, double Y)> pontos)
        {
            var v = new List<double>();
            foreach (var (x, y) in pontos) { v.Add(x); v.Add(y); }
            return new PrimitivaNorm { T = "A", V = v.ToArray() };
        }
    }

    public sealed class DescritorGeometrico
    {
        public const int BinsRadial = 6;

        /// <summary>Desenho vetorial normalizado (linhas, arcos e círculos) para a prévia na janela de revisão. Não entra na similaridade.</summary>
        public List<PrimitivaNorm> Previa { get; set; } = new();

        /// <summary>Maior lado do retângulo orientado mínimo (mm) — referência, não influencia o reconhecimento.</summary>
        public double LadoMaiorMm { get; set; }
        /// <summary>Menor lado do retângulo orientado mínimo (mm) — referência.</summary>
        public double LadoMenorMm { get; set; }
        /// <summary>LadoMaior / LadoMenor (≥ 1). Invariante de escala.</summary>
        public double RazaoAspecto => LadoMenorMm > 0.001 ? LadoMaiorMm / LadoMenorMm : 1.0;
        public int Linhas { get; set; }
        public int Arcos { get; set; }
        public int Circulos { get; set; }
        /// <summary>Distância do centro à parede mais próxima (mm); 0 = sem parede por perto. Referência.</summary>
        public double DistParedeMm { get; set; }

        /// <summary>Distribuição (soma 1) do comprimento das curvas por distância normalizada ao centro (0 = centro, 1 = canto da caixa).</summary>
        public double[] PerfilRadial { get; set; } = new double[BinsRadial];
        /// <summary>Distribuição (soma 1) do comprimento das linhas: [paralelas ao maior eixo, perpendiculares, diagonais].</summary>
        public double[] PerfilDirecao { get; set; } = new double[3];
        /// <summary>Raio médio normalizado (0–1) das linhas; -1 = não há linhas.</summary>
        public double RaioMedioLinhas { get; set; } = -1;
        /// <summary>Raio médio normalizado (0–1) dos arcos/círculos; -1 = não há.</summary>
        public double RaioMedioCurvas { get; set; } = -1;
        /// <summary>Diâmetro do maior círculo / lado maior; -1 = não há círculo.</summary>
        public double RazaoCirculoMaior { get; set; } = -1;
        /// <summary>Fração (0–1) do COMPRIMENTO do desenho que é arco/círculo; independe da quantidade de primitivas. -1 = não calculada.</summary>
        public double FracCurvas { get; set; } = -1;
        /// <summary>Distância à parede / lado maior; -1 = sem parede por perto.</summary>
        public double DistParedeRel { get; set; } = -1;
        /// <summary>Ângulo entre o maior eixo e a parede (0–90°); -1 = sem parede.</summary>
        public double AnguloParedeGraus { get; set; } = -1;

        public int TotalPrimitivas => Linhas + Arcos + Circulos;
    }

    /// <summary>Forma aprendida pelo usuário ("Ensinar"); os valores são a média das amostras.</summary>
    public sealed class FormaAprendida
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Nome { get; set; } = string.Empty;
        /// <summary>O que a forma é (ex.: "Bocal de parede", "Aparelho sanitário").</summary>
        public string Tipo { get; set; } = string.Empty;
        /// <summary>O usuário marcou "Validada / Está certo".</summary>
        public bool Validada { get; set; }
        public DateTime? ValidadaEm { get; set; }

        // referência (não entram na similaridade)
        public double LadoMaiorMm { get; set; }
        public double LadoMenorMm { get; set; }
        public double DistParedeMm { get; set; }

        public double Linhas { get; set; }
        public double Arcos { get; set; }
        public double Circulos { get; set; }

        // padrão normalizado (vazio em memórias antigas: nesse caso só proporção, composição e quantidade são usadas)
        public double[] PerfilRadial { get; set; } = Array.Empty<double>();
        public double[] PerfilDirecao { get; set; } = Array.Empty<double>();
        public double RaioMedioLinhas { get; set; } = -1;
        public double RaioMedioCurvas { get; set; } = -1;
        public double RazaoCirculoMaior { get; set; } = -1;
        /// <summary>Fração do comprimento que é arco/círculo (memórias antigas: -1 = usa a composição por contagem).</summary>
        public double FracCurvas { get; set; } = -1;
        public double DistParedeRel { get; set; } = -1;
        public double AnguloParedeGraus { get; set; } = -1;
        public int AmostrasPadrao { get; set; }

        /// <summary>Desenho normalizado da última amostra (ou do padrão de referência da base inicial), para a prévia.</summary>
        public List<PrimitivaNorm> Previa { get; set; } = new();
        /// <summary>Padrão de referência distribuído com o plugin (sem amostra real). Vira forma comum ao receber a primeira amostra.</summary>
        public bool BaseInicial { get; set; }

        public int Amostras { get; set; }
        /// <summary>Como as amostras foram lidas: "agrupado" (bloco/grupo/família) e/ou "explodido" (linhas soltas).</summary>
        public List<string> Tratamentos { get; set; } = new();
        public List<string> Origens { get; set; } = new();
        public DateTime CriadaEm { get; set; } = DateTime.Now;
        public DateTime AtualizadaEm { get; set; } = DateTime.Now;

        public bool TemPadrao => PerfilRadial.Length == DescritorGeometrico.BinsRadial && PerfilRadial.Sum() > 0.0001 && PerfilDirecao.Length == 3;
    }

    public sealed class MemoriaFormasDados
    {
        public int Versao { get; set; } = 4;
        /// <summary>A base inicial (Vaso Sanitario, Pia ou Cuba, Chuveiro) já foi criada uma vez; formas removidas não voltam.</summary>
        public bool BaseInicialAplicada { get; set; }
        /// <summary>O padrão de referência "Parede" já foi criado uma vez; se o usuário removê-lo, não volta.</summary>
        public bool BaseParedeAplicada { get; set; }
        public List<FormaAprendida> Formas { get; set; } = new();
    }

    /// <summary>Um critério da comparação de padrão (nome, valor 0–1, peso e explicação).</summary>
    public sealed record ItemSimilaridade(string Nome, double Valor, double Peso, string Detalhe);

    public sealed record AvaliacaoSimilaridade(double Total, IReadOnlyList<ItemSimilaridade> Itens);

    public sealed record ResultadoMatchForma(FormaAprendida Forma, double Similaridade, AvaliacaoSimilaridade? Avaliacao = null);

    /// <summary>
    /// Persistência (JSON local) e reconhecimento por padrão geométrico da memória de formas aprendível.
    /// A gravação é atômica (arquivo temporário + substituição).
    /// </summary>
    public sealed class MemoriaFormasStore
    {
        public const double LimiarPadrao = 0.85;
        /// <summary>Tipo/nome reservado: "Parede" é um padrão alongado/paralelo (sem tamanho rígido), não um bocal.</summary>
        public const string TipoParede = "Parede";
        /// <summary>Similaridade mínima de um par de linhas paralelas com o padrão "Parede".</summary>
        public const double LimiarParede = 0.75;
        private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        private readonly object _lock = new();
        private MemoriaFormasDados _dados = new();

        public string Caminho { get; }

        public MemoriaFormasStore(string caminho)
        {
            if (string.IsNullOrWhiteSpace(caminho)) throw new ArgumentException("Caminho da memória de formas vazio.", nameof(caminho));
            Caminho = caminho;
        }

        /// <summary>%APPDATA%\BahrHidro\MemoriaFormas\memoria_formas.json</summary>
        public static string CaminhoPadrao() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BahrHidro", "MemoriaFormas", "memoria_formas.json");

        public IReadOnlyList<FormaAprendida> Formas { get { lock (_lock) return _dados.Formas.ToList(); } }

        /// <summary>
        /// Carrega a memória. Se o arquivo não existir, cria a pasta e o arquivo vazio (ou copia <paramref name="arquivoSemente"/>,
        /// se informado e existente). Arquivo ilegível é preservado como .corrompido e a memória recomeça vazia.
        /// </summary>
        public void Carregar(string? arquivoSemente = null)
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Caminho)!);
                bool novoArquivo = false;
                if (!File.Exists(Caminho) && !string.IsNullOrWhiteSpace(arquivoSemente) && File.Exists(arquivoSemente))
                {
                    try { File.Copy(arquivoSemente, Caminho, false); } catch (IOException) { /* corrida com outra instância */ }
                }
                if (!File.Exists(Caminho)) { _dados = new MemoriaFormasDados(); novoArquivo = true; }
                else
                {
                    try
                    {
                        _dados = JsonSerializer.Deserialize<MemoriaFormasDados>(File.ReadAllText(Caminho), Json) ?? new MemoriaFormasDados();
                        foreach (var f in _dados.Formas)
                        {
                            f.PerfilRadial ??= Array.Empty<double>();
                            f.PerfilDirecao ??= Array.Empty<double>();
                            f.Tratamentos ??= new List<string>();
                            f.Origens ??= new List<string>();
                            f.Previa ??= new List<PrimitivaNorm>();
                        }
                    }
                    catch (JsonException)
                    {
                        string bak = Caminho + ".corrompido-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        try { File.Move(Caminho, bak); } catch (IOException) { }
                        _dados = new MemoriaFormasDados();
                        novoArquivo = true;
                    }
                }
                bool baseCriada = AplicarBaseInicial();
                bool paredeCriada = AplicarBaseParede();
                if (novoArquivo || baseCriada || paredeCriada) SalvarInterno();
            }
        }

        /// <summary>Cria (uma única vez por arquivo de memória) as formas de referência Vaso Sanitario, Pia ou Cuba e Chuveiro.</summary>
        private bool AplicarBaseInicial()
        {
            if (_dados.BaseInicialAplicada) return false;
            foreach (var f in BaseInicialFormas.Criar())
                if (!_dados.Formas.Any(x => string.Equals(x.Nome, f.Nome, StringComparison.OrdinalIgnoreCase)))
                    _dados.Formas.Add(f);
            _dados.BaseInicialAplicada = true;
            _dados.Versao = 4;
            return true;
        }

        /// <summary>Cria (uma única vez por arquivo de memória) o padrão de referência "Parede" (duas linhas paralelas alongadas).</summary>
        private bool AplicarBaseParede()
        {
            if (_dados.BaseParedeAplicada) return false;
            if (!_dados.Formas.Any(x => EhParede(x)))
                _dados.Formas.Add(BaseInicialFormas.CriarParede());
            _dados.BaseParedeAplicada = true;
            _dados.Versao = 4;
            return true;
        }

        public void Salvar() { lock (_lock) SalvarInterno(); }

        private void SalvarInterno()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Caminho)!);
            string tmp = Caminho + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_dados, Json));
            if (File.Exists(Caminho)) File.Replace(tmp, Caminho, null);
            else File.Move(tmp, Caminho);
        }

        // ------------------------------------------------------------------------------------------------ ensino

        /// <summary>
        /// Ensina uma forma. Se já existir forma de mesmo nome, a amostra é incorporada (média do padrão); senão cria uma nova. Grava em disco.
        /// </summary>
        public FormaAprendida Ensinar(string nome, string? tipo, DescritorGeometrico d, string tratamento, string origem)
        {
            if (string.IsNullOrWhiteSpace(nome)) throw new ArgumentException("Informe um nome para a forma.", nameof(nome));
            if (EhParede(nome, tipo)) { nome = TipoParede; tipo = TipoParede; }   // um único padrão "Parede" na memória
            lock (_lock)
            {
                var f = _dados.Formas.FirstOrDefault(x => string.Equals(x.Nome, nome.Trim(), StringComparison.OrdinalIgnoreCase));
                if (f == null) { f = new FormaAprendida { Nome = nome.Trim() }; _dados.Formas.Add(f); }

                if (f.BaseInicial)
                {   // a primeira amostra real substitui o padrão de referência
                    f.BaseInicial = false; f.Validada = false; f.ValidadaEm = null;
                    f.Tratamentos.Clear(); f.Origens.Clear();
                }
                int n = f.Amostras;
                f.LadoMaiorMm = Media(f.LadoMaiorMm, d.LadoMaiorMm, n);
                f.LadoMenorMm = Media(f.LadoMenorMm, d.LadoMenorMm, n);
                f.Linhas = Media(f.Linhas, d.Linhas, n);
                f.Arcos = Media(f.Arcos, d.Arcos, n);
                f.Circulos = Media(f.Circulos, d.Circulos, n);
                if (d.DistParedeMm > 0) f.DistParedeMm = f.DistParedeMm > 0 ? Media(f.DistParedeMm, d.DistParedeMm, n) : d.DistParedeMm;

                // padrão normalizado (memórias antigas sem padrão começam a média na primeira amostra nova)
                int np = f.TemPadrao ? f.AmostrasPadrao : 0;
                f.PerfilRadial = MediaVetor(f.TemPadrao ? f.PerfilRadial : null, d.PerfilRadial, np);
                f.PerfilDirecao = MediaVetor(f.TemPadrao ? f.PerfilDirecao : null, d.PerfilDirecao, np);
                f.RaioMedioLinhas = MediaOpc(np == 0 ? -1 : f.RaioMedioLinhas, d.RaioMedioLinhas, np);
                f.RaioMedioCurvas = MediaOpc(np == 0 ? -1 : f.RaioMedioCurvas, d.RaioMedioCurvas, np);
                f.RazaoCirculoMaior = MediaOpc(np == 0 ? -1 : f.RazaoCirculoMaior, d.RazaoCirculoMaior, np);
                f.FracCurvas = MediaOpc(np == 0 ? -1 : f.FracCurvas, d.FracCurvas, np);
                f.DistParedeRel = MediaOpc(np == 0 ? -1 : f.DistParedeRel, d.DistParedeRel, np);
                f.AnguloParedeGraus = MediaOpc(np == 0 ? -1 : f.AnguloParedeGraus, d.AnguloParedeGraus, np);
                f.AmostrasPadrao = np + 1;
                if (d.Previa.Count > 0) f.Previa = d.Previa.Select(p => new PrimitivaNorm { T = p.T, V = (double[])p.V.Clone() }).ToList();

                f.Amostras = n + 1;
                if (!string.IsNullOrWhiteSpace(tipo)) f.Tipo = tipo.Trim();
                f.AtualizadaEm = DateTime.Now;
                if (!f.Tratamentos.Contains(tratamento)) f.Tratamentos.Add(tratamento);
                if (!f.Origens.Contains(origem)) f.Origens.Add(origem);
                SalvarInterno();
                return f;
            }
        }

        private static double Media(double atual, double novo, int n) => n <= 0 ? novo : (atual * n + novo) / (n + 1);

        /// <summary>Média ignorando ausências (&lt; 0): se só um lado tem valor, mantém o valor.</summary>
        private static double MediaOpc(double atual, double novo, int n)
        {
            if (novo < 0) return atual;
            if (atual < 0 || n <= 0) return novo;
            return (atual * n + novo) / (n + 1);
        }

        private static double[] MediaVetor(double[]? atual, double[] novo, int n)
        {
            var r = new double[novo.Length];
            for (int i = 0; i < r.Length; i++)
                r[i] = atual == null || atual.Length != novo.Length || n <= 0 ? novo[i] : (atual[i] * n + novo[i]) / (n + 1);
            return r;
        }

        /// <summary>Marca/desmarca a forma como validada. Devolve a forma ou null se o id não existir.</summary>
        public FormaAprendida? DefinirValidacao(string id, bool validada)
        {
            lock (_lock)
            {
                var f = _dados.Formas.FirstOrDefault(x => x.Id == id);
                if (f == null) return null;
                f.Validada = validada;
                f.ValidadaEm = validada ? DateTime.Now : null;
                f.AtualizadaEm = DateTime.Now;
                SalvarInterno();
                return f;
            }
        }

        /// <summary>Remove uma forma incorreta da memória e grava em disco.</summary>
        public bool Remover(string id)
        {
            lock (_lock)
            {
                int n = _dados.Formas.RemoveAll(x => x.Id == id);
                if (n > 0) SalvarInterno();
                return n > 0;
            }
        }

        // ------------------------------------------------------------------------------------------------ reconhecimento

        /// <summary>Melhor forma aprendida para o padrão (similaridade 0–1) ou null se nenhuma atingir o limiar.</summary>
        public ResultadoMatchForma? Reconhecer(DescritorGeometrico d, double limiar = LimiarPadrao)
        {
            var m = MelhorCandidata(d);
            return m != null && m.Similaridade >= limiar ? m : null;
        }

        /// <summary>Forma de BOCAL mais parecida (o padrão "Parede" fica de fora), atingindo ou não o limiar (para explicar por que não foi reconhecida).</summary>
        public ResultadoMatchForma? MelhorCandidata(DescritorGeometrico d)
        {
            lock (_lock)
            {
                ResultadoMatchForma? melhor = null;
                foreach (var f in _dados.Formas)
                {
                    if (EhParede(f)) continue;
                    var av = Avaliar(f, d);
                    // desempate: formas validadas pelo usuário ganham uma pequena preferência
                    if (melhor == null || av.Total + (f.Validada ? 0.02 : 0) > melhor.Similaridade + (melhor.Forma.Validada ? 0.02 : 0))
                        melhor = new ResultadoMatchForma(f, av.Total, av);
                }
                return melhor;
            }
        }

        public static double Similaridade(FormaAprendida f, DescritorGeometrico d) => Avaliar(f, d).Total;

        // ------------------------------------------------------------------------------------------------ parede

        private static string Chave(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s.Trim().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        /// <summary>"Parede" (nome ou tipo) é o padrão de parede por geometria, não um bocal/aparelho.</summary>
        public static bool EhParede(string? nome, string? tipo) => Chave(nome) == "parede" || Chave(tipo) == "parede";

        public static bool EhParede(FormaAprendida f) => EhParede(f.Nome, f.Tipo);

        /// <summary>Melhor padrão "Parede" para a leitura (a amostra real validada ganha uma pequena preferência), atingindo ou não o limiar.</summary>
        public ResultadoMatchForma? MelhorCandidataParede(DescritorGeometrico d)
        {
            lock (_lock)
            {
                ResultadoMatchForma? melhor = null;
                foreach (var f in _dados.Formas.Where(EhParede))
                {
                    var av = AvaliarParede(f, d);
                    if (melhor == null || av.Total + (f.Validada ? 0.02 : 0) > melhor.Similaridade + (melhor.Forma.Validada ? 0.02 : 0))
                        melhor = new ResultadoMatchForma(f, av.Total, av);
                }
                return melhor;
            }
        }

        public ResultadoMatchForma? ReconhecerParede(DescritorGeometrico d, double limiar = LimiarParede)
        {
            var m = MelhorCandidataParede(d);
            return m != null && m.Similaridade >= limiar ? m : null;
        }

        /// <summary>
        /// Faixa de espessura (mm) usada para achar paredes por pares de linhas paralelas. Com "Parede" ensinada de verdade, parte da espessura
        /// aprendida com ampla folga (0,5× a 2,2×); sem amostra real, usa uma faixa ampla (60–450 mm). Nunca é um valor rígido.
        /// </summary>
        public (double MinMm, double MaxMm) FaixaEspessuraParede()
        {
            lock (_lock)
            {
                var reais = _dados.Formas.Where(f => EhParede(f) && !f.BaseInicial && f.LadoMenorMm > 1).Select(f => f.LadoMenorMm).ToList();
                if (reais.Count == 0) return (60, 450);
                return (Math.Max(30, reais.Min() * 0.5), Math.Min(800, reais.Max() * 2.2));
            }
        }

        /// <summary>
        /// Compara um par de linhas paralelas com o padrão "Parede": alongamento (saturado, sem tamanho fixo), linhas paralelas ao maior eixo,
        /// só linhas retas e espessura relativa (só quando há amostra real). Comprimento absoluto nunca entra.
        /// </summary>
        public static AvaliacaoSimilaridade AvaliarParede(FormaAprendida f, DescritorGeometrico d)
        {
            var itens = new List<ItemSimilaridade>();
            void Add(string nome, double valor, double peso, string det) => itens.Add(new ItemSimilaridade(nome, Math.Clamp(valor, 0, 1), peso, det));

            double aspF = f.LadoMenorMm > 0.001 ? f.LadoMaiorMm / f.LadoMenorMm : 10.0;
            double alvo = Math.Clamp(aspF * 0.5, 3.0, 6.0);
            Add("alongamento", (d.RazaoAspecto - 1.5) / (alvo - 1.5), 0.30,
                $"{N(d.RazaoAspecto, 1)}:1 lida; parede típica a partir de {N(alvo, 1)}:1 (sem comprimento fixo)");

            double Paralelas(double[] v) { double s = v.Sum(); return v.Length == 3 && s > 0.0001 ? v[0] / s : 0; }
            double pD = Paralelas(d.PerfilDirecao), pF = f.PerfilDirecao.Length == 3 && f.PerfilDirecao.Sum() > 0.0001 ? Paralelas(f.PerfilDirecao) : 1.0;
            Add("linhas paralelas", 1 - Math.Min(1, Math.Abs(pF - pD) / 0.5), 0.30, $"{Pc(pD)} das linhas paralelas ao maior eixo (aprendida: {Pc(pF)})");

            double totD = d.TotalPrimitivas, totF = f.Linhas + f.Arcos + f.Circulos;
            double lfD = totD > 0 ? d.Linhas / totD : 0, lfF = totF > 0 ? f.Linhas / totF : 1;
            Add("só linhas retas", 1 - Math.Abs(lfF - lfD), 0.20, $"{Pc(lfD)} linhas retas (aprendida: {Pc(lfF)}); parede não tem arcos/círculos");

            if (!f.BaseInicial && f.LadoMenorMm > 0.001 && d.LadoMenorMm > 0.001)
            {
                double r = Razao(f.LadoMenorMm, d.LadoMenorMm);
                Add("espessura", r >= 0.5 ? 1 : r / 0.5, 0.20, $"{N(d.LadoMenorMm, 0)} mm lida × {N(f.LadoMenorMm, 0)} mm aprendida (aceita de 0,5× a 2×)");
            }

            double peso = itens.Sum(i => i.Peso);
            return new AvaliacaoSimilaridade(peso > 0 ? itens.Sum(i => i.Valor * i.Peso) / peso : 0, itens);
        }

        /// <summary>
        /// Compara PADRÕES: proporção, composição relativa (linhas/arcos/círculos), quantidade, perfil radial, posição de linhas e curvas,
        /// direção das linhas, círculo relativo e relação com a parede. Tamanho absoluto não entra. Critérios indisponíveis (memória
        /// antiga, ou ausentes nos dois lados) não pontuam nem penalizam.
        /// </summary>
        public static AvaliacaoSimilaridade Avaliar(FormaAprendida f, DescritorGeometrico d)
        {
            var itens = new List<ItemSimilaridade>();
            void Add(string nome, double valor, double peso, string det) => itens.Add(new ItemSimilaridade(nome, Math.Clamp(valor, 0, 1), peso, det));

            double aspF = f.LadoMenorMm > 0.001 ? f.LadoMaiorMm / f.LadoMenorMm : 1.0;
            Add("proporção", Razao(aspF, d.RazaoAspecto), 0.20, $"{N(aspF, 2)}:1 aprendida × {N(d.RazaoAspecto, 2)}:1 lida");

            double totF = f.Linhas + f.Arcos + f.Circulos, totD = d.TotalPrimitivas;
            double[] fracF = totF > 0 ? new[] { f.Linhas / totF, f.Arcos / totF, f.Circulos / totF } : new double[3];
            double[] fracD = totD > 0 ? new[] { d.Linhas / totD, d.Arcos / totD, d.Circulos / totD } : new double[3];
            if (f.TemPadrao && f.FracCurvas >= 0 && d.FracCurvas >= 0)
            {
                // presença/distribuição de arcos e círculos medida pelo COMPRIMENTO: o mesmo desenho com 400 ou com 6 primitivas dá o mesmo valor
                double v = 1 - Math.Min(1, Math.Abs(f.FracCurvas - d.FracCurvas) / 0.35);
                if ((f.FracCurvas < 0.02) != (d.FracCurvas < 0.02)) v *= 0.5;   // um tem curvas e o outro não
                Add("arcos e círculos", v, 0.18, $"{Pc(f.FracCurvas)} do traçado em curvas (aprendida) × {Pc(d.FracCurvas)} (lida)");
            }
            else
                Add("composição", 1 - 0.5 * fracF.Zip(fracD, (a, b) => Math.Abs(a - b)).Sum(), 0.12,
                    $"{Pc(fracF[0])} linhas/{Pc(fracF[1])} arcos/{Pc(fracF[2])} círculos aprendida × {Pc(fracD[0])}/{Pc(fracD[1])}/{Pc(fracD[2])} lida");
            // a quantidade absoluta de primitivas quase não pesa (desenho detalhado × simplificado são o mesmo padrão)
            Add("quantidade", 0.6 + 0.4 * Razao(totF, totD, 2.0), 0.02, $"≈{N(totF, 0)} primitivas aprendida × {N(totD, 0)} lida (peso mínimo)");

            if (f.TemPadrao && d.PerfilRadial.Sum() > 0.0001)
                Add("perfil radial", Hist(f.PerfilRadial, d.PerfilRadial), 0.17, "distribuição das curvas do centro à borda");

            // posição normalizada de linhas e curvas
            var pos = new List<double>();
            if (f.TemPadrao)
            {
                if (f.RaioMedioLinhas >= 0 || d.RaioMedioLinhas >= 0)
                    pos.Add(f.RaioMedioLinhas >= 0 && d.RaioMedioLinhas >= 0 ? 1 - Math.Min(1, Math.Abs(f.RaioMedioLinhas - d.RaioMedioLinhas) / 0.5) : 0);
                if (f.RaioMedioCurvas >= 0 || d.RaioMedioCurvas >= 0)
                    pos.Add(f.RaioMedioCurvas >= 0 && d.RaioMedioCurvas >= 0 ? 1 - Math.Min(1, Math.Abs(f.RaioMedioCurvas - d.RaioMedioCurvas) / 0.5) : 0);
            }
            if (pos.Count > 0) Add("posição de linhas/curvas", pos.Average(), 0.10, "raio médio normalizado de linhas e de arcos/círculos");

            if (f.TemPadrao && (fracF[0] > 0 || fracD[0] > 0))
            {
                bool ambos = fracF[0] > 0 && fracD[0] > 0 && d.PerfilDirecao.Sum() > 0.0001 && f.PerfilDirecao.Sum() > 0.0001;
                Add("direção das linhas", ambos ? Hist(f.PerfilDirecao, d.PerfilDirecao) : 0, 0.12,
                    ambos ? "paralelas/perpendiculares/diagonais ao maior eixo" : "só um dos lados tem linhas");
            }

            if (f.TemPadrao && (f.RazaoCirculoMaior >= 0 || d.RazaoCirculoMaior >= 0))
            {
                bool ambos = f.RazaoCirculoMaior >= 0 && d.RazaoCirculoMaior >= 0;
                Add("círculo relativo", ambos ? Razao(f.RazaoCirculoMaior, d.RazaoCirculoMaior, 0.05) : 0, 0.10,
                    ambos ? $"círculo = {Pc(f.RazaoCirculoMaior)} do lado maior (aprendida) × {Pc(d.RazaoCirculoMaior)} (lida)" : "só um dos lados tem círculo");
            }

            if (f.TemPadrao && f.DistParedeRel >= 0 && d.DistParedeRel >= 0)
            {
                double sd = Razao(f.DistParedeRel, d.DistParedeRel, 0.15);
                double sa = f.AnguloParedeGraus >= 0 && d.AnguloParedeGraus >= 0 ? 1 - Math.Abs(f.AnguloParedeGraus - d.AnguloParedeGraus) / 90.0 : 0.5;
                Add("relação com a parede", 0.6 * sd + 0.4 * sa, 0.10,
                    $"a {N(f.DistParedeRel, 2)}× o lado maior (aprendida) × {N(d.DistParedeRel, 2)}× (lida)");
            }

            double peso = itens.Sum(i => i.Peso);
            double total = peso > 0 ? itens.Sum(i => i.Valor * i.Peso) / peso : 0;
            return new AvaliacaoSimilaridade(total, itens);
        }

        private static double Hist(double[] a, double[] b)
        {
            if (a.Length != b.Length) return 0;
            double sa = a.Sum(), sb = b.Sum();
            if (sa < 1e-9 || sb < 1e-9) return 0;
            double dist = 0;
            for (int i = 0; i < a.Length; i++) dist += Math.Abs(a[i] / sa - b[i] / sb);
            return 1 - 0.5 * dist;
        }

        /// <summary>Razão min/max com folga aditiva (<paramref name="folga"/>) para valores pequenos; 1 = igual.</summary>
        private static double Razao(double a, double b, double folga = 0.0)
        {
            a = Math.Abs(a) + folga; b = Math.Abs(b) + folga;
            double max = Math.Max(a, b);
            return max < 1e-9 ? 1.0 : Math.Min(a, b) / max;
        }

        // ------------------------------------------------------------------------------------------------ explicações

        /// <summary>Motivo do reconhecimento (ou do não reconhecimento) em linguagem clara.</summary>
        public static string ExplicarMotivo(ResultadoMatchForma? m, double limiar = LimiarPadrao)
        {
            if (m == null) return "a memória não tem nenhum padrão de bocal/aparelho aprendido para comparar (o padrão \"Parede\" é tratado à parte).";
            var itens = m.Avaliacao?.Itens ?? Array.Empty<ItemSimilaridade>();
            if (m.Similaridade >= limiar)
                return $"padrão semelhante a \"{m.Forma.Nome}\" ({m.Similaridade.ToString("P0", Pt)}; mínimo {limiar.ToString("P0", Pt)}): " +
                       string.Join(", ", itens.OrderByDescending(i => i.Peso).Select(i => $"{i.Nome} {i.Valor.ToString("P0", Pt)}")) + ". O tamanho absoluto não foi considerado.";
            var fracos = itens.Where(i => i.Valor < 0.8).OrderBy(i => i.Valor).Take(3).ToList();
            return $"mais parecido com \"{m.Forma.Nome}\" ({m.Similaridade.ToString("P0", Pt)}), abaixo do mínimo de {limiar.ToString("P0", Pt)}" +
                   (fracos.Count > 0 ? "; diferenças: " + string.Join("; ", fracos.Select(i => $"{i.Nome} {i.Valor.ToString("P0", Pt)} ({i.Detalhe})")) : "") + ".";
        }

        public static string StatusValidacao(FormaAprendida f) => f.Validada ? "Validada ✔" : "Aguardando validação";

        /// <summary>Descrição curta (uma linha) do padrão aprendido, para a lista.</summary>
        public static string Descrever(FormaAprendida f)
        {
            if (EhParede(f))
                return $"Padrão de PAREDE: duas linhas paralelas e alongadas (espessura de referência ≈{N(f.LadoMenorMm, 0)} mm; comprimento livre). " +
                       "Usada para achar paredes em DWG explodido/bloco, IFC ou vínculo e posicionar o Joelho LR." +
                       (f.BaseInicial ? " (base inicial: ensine uma parede real para refinar)" : "");
            double asp = f.LadoMenorMm > 0.001 ? f.LadoMaiorMm / f.LadoMenorMm : 1.0;
            double tot = f.Linhas + f.Arcos + f.Circulos;
            string parede = f.DistParedeRel >= 0 ? $"parede a {N(f.DistParedeRel, 2)}× o lado maior" : "sem parede próxima";
            string circ = f.RazaoCirculoMaior >= 0 ? $"; círculo = {Pc(f.RazaoCirculoMaior)} do lado maior" : "";
            string comp = tot > 0 ? $"{Pc(f.Linhas / tot)} linhas, {Pc(f.Arcos / tot)} arcos, {Pc(f.Circulos / tot)} círculos" : "sem primitivas";
            string legado = f.BaseInicial ? " (base inicial: ensine uma amostra real para refinar)"
                          : f.TemPadrao ? "" : " (memória antiga: reensine para guardar o padrão completo)";
            return $"Padrão: proporção {N(asp, 2)}:1; {comp} (≈{N(f.Linhas, 0)}/{N(f.Arcos, 0)}/{N(f.Circulos, 0)}){circ}; {parede}. " +
                   $"Referência de tamanho: {N(f.LadoMaiorMm, 0)} × {N(f.LadoMenorMm, 0)} mm (não influencia).{legado}";
        }

        /// <summary>Descrição detalhada e multilinha do padrão aprendido (aba de memória).</summary>
        public static string DescreverDetalhado(FormaAprendida f)
        {
            if (EhParede(f))
            {
                var lp = new List<string>
                {
                    $"Forma \"{f.Nome}\" [{TipoParede}] — {f.Amostras} amostra(s), {StatusValidacao(f)}.",
                    "• Padrão: duas (ou mais) linhas retas paralelas ao maior eixo, bem alongadas; sem arcos nem círculos.",
                    $"• Espessura de referência: ≈{N(f.LadoMenorMm, 0)} mm (aceita de 0,5× a 2,2× ao procurar paredes). O comprimento NÃO é fixo.",
                    "• Uso: paredes detectadas por esse padrão (DWG explodido/bloco, IFC, vínculo) servem de referência ao posicionar o Joelho LR quando não há parede nativa do Revit por perto."
                };
                if (f.BaseInicial) lp.Add("• BASE INICIAL: padrão de referência do plugin. Ensine uma parede real (por clique ou linhas selecionadas) com o nome \"Parede\" para substituí-lo.");
                else if (f.Tratamentos.Count > 0) lp.Add($"• Lida como: {string.Join(" e ", f.Tratamentos)}.");
                return string.Join(Environment.NewLine, lp);
            }
            double asp = f.LadoMenorMm > 0.001 ? f.LadoMaiorMm / f.LadoMenorMm : 1.0;
            var l = new List<string>
            {
                $"Forma \"{f.Nome}\"{(string.IsNullOrWhiteSpace(f.Tipo) ? "" : $" [{f.Tipo}]")} — {f.Amostras} amostra(s), {StatusValidacao(f)}.",
                $"• Proporção largura/altura: {N(asp, 2)}:1 (invariante de escala).",
                $"• Quantidade média: {N(f.Linhas, 0)} linha(s), {N(f.Arcos, 0)} arco(s), {N(f.Circulos, 0)} círculo(s)."
            };
            if (f.TemPadrao)
            {
                var r = f.PerfilRadial; double s = r.Sum();
                l.Add($"• Posição normalizada: {Pc((r[0] + r[1]) / s)} das curvas no centro, {Pc((r[2] + r[3]) / s)} na região média, {Pc((r[4] + r[5]) / s)} na borda.");
                if (f.PerfilDirecao.Sum() > 0.0001)
                {
                    var dd = f.PerfilDirecao; double sd = dd.Sum();
                    l.Add($"• Direção das linhas: {Pc(dd[0] / sd)} paralelas ao maior eixo, {Pc(dd[1] / sd)} perpendiculares, {Pc(dd[2] / sd)} diagonais.");
                }
                if (f.RazaoCirculoMaior >= 0) l.Add($"• Círculo maior = {Pc(f.RazaoCirculoMaior)} do lado maior.");
            }
            else if (!f.BaseInicial) l.Add("• Memória antiga: só proporção, composição e quantidade são comparadas. Ensine novamente para guardar o padrão completo.");
            l.Add(f.DistParedeRel >= 0
                ? $"• Relação com a parede: a {N(f.DistParedeRel, 2)}× o lado maior" + (f.AnguloParedeGraus >= 0 ? $", ângulo ≈{N(f.AnguloParedeGraus, 0)}° com o maior eixo." : ".")
                : "• Relação com a parede: não observada (não pontua nem penaliza).");
            l.Add($"• Referência de tamanho: {N(f.LadoMaiorMm, 0)} × {N(f.LadoMenorMm, 0)} mm — NÃO influencia o reconhecimento (vale o padrão, em qualquer escala).");
            if (f.BaseInicial) l.Add("• BASE INICIAL: padrão de referência do plugin (ainda sem amostra real). Ensine este aparelho na planta (por clique ou linhas selecionadas) para substituí-lo pelo seu desenho.");
            if (f.Tratamentos.Count > 0 && !f.BaseInicial) l.Add($"• Lida como: {string.Join(" e ", f.Tratamentos)}.");
            return string.Join(Environment.NewLine, l);
        }

        /// <summary>Descrição do padrão de uma leitura (usada ao ensinar e nos diagnósticos).</summary>
        public static string DescreverPadrao(DescritorGeometrico d)
        {
            double tot = d.TotalPrimitivas;
            var l = new List<string>
            {
                $"proporção {N(d.RazaoAspecto, 2)}:1",
                tot > 0 ? $"{d.Linhas} linha(s) ({Pc(d.Linhas / tot)}), {d.Arcos} arco(s) ({Pc(d.Arcos / tot)}), {d.Circulos} círculo(s) ({Pc(d.Circulos / tot)})" : "sem primitivas"
            };
            double s = d.PerfilRadial.Sum();
            if (s > 0.0001)
                l.Add($"curvas: {Pc((d.PerfilRadial[0] + d.PerfilRadial[1]) / s)} no centro, {Pc((d.PerfilRadial[4] + d.PerfilRadial[5]) / s)} na borda");
            double sd = d.PerfilDirecao.Sum();
            if (sd > 0.0001) l.Add($"linhas: {Pc(d.PerfilDirecao[0] / sd)} paralelas, {Pc(d.PerfilDirecao[1] / sd)} perpendiculares, {Pc(d.PerfilDirecao[2] / sd)} diagonais");
            if (d.RazaoCirculoMaior >= 0) l.Add($"círculo = {Pc(d.RazaoCirculoMaior)} do lado maior");
            l.Add(d.DistParedeRel >= 0 ? $"parede a {N(d.DistParedeRel, 2)}× o lado maior" + (d.AnguloParedeGraus >= 0 ? $" (ângulo ≈{N(d.AnguloParedeGraus, 0)}°)" : "") : "sem parede próxima");
            return string.Join("; ", l);
        }

        private static string N(double v, int casas) => v.ToString("F" + casas, Pt);
        private static string Pc(double v) => v.ToString("P0", Pt);
    }

    /// <summary>Cálculo do padrão (descritor) a partir de uma prévia normalizada, e fábrica da base inicial de formas.</summary>
    public static class BaseInicialFormas
    {
        private const int K = 6;

        /// <summary>Descritor de padrão calculado a partir das primitivas normalizadas (unidade = meia-diagonal; maior eixo em X).</summary>
        public static DescritorGeometrico DePrevia(IReadOnlyList<PrimitivaNorm> prims, double ladoMaiorMm, double ladoMenorMm)
        {
            var d = new DescritorGeometrico { LadoMaiorMm = ladoMaiorMm, LadoMenorMm = ladoMenorMm, Previa = prims.ToList() };
            double R = Math.Sqrt(ladoMaiorMm * ladoMaiorMm + ladoMenorMm * ladoMenorMm) / 2.0; if (R < 1e-9) R = 1;
            var rad = new double[DescritorGeometrico.BinsRadial];
            var dir = new double[3];
            double wTot = 0, sL = 0, wL = 0, sC = 0, wC = 0, wd = 0, rMaxCirc = -1;

            void Massa(double ax, double ay, double bx, double by, bool curva)
            {
                double dx = bx - ax, dy = by - ay, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9) return;
                for (int i = 0; i < K; i++)
                {
                    double t = (i + 0.5) / K, x = ax + dx * t, y = ay + dy * t, w = len / K;
                    double r = Math.Min(1.0, Math.Sqrt(x * x + y * y));
                    rad[Math.Min(rad.Length - 1, (int)(r * rad.Length))] += w; wTot += w;
                    if (curva) { sC += r * w; wC += w; } else { sL += r * w; wL += w; }
                }
            }

            foreach (var p in prims)
            {
                if (p.T == "L" && p.V.Length >= 4)
                {
                    d.Linhas++;
                    Massa(p.V[0], p.V[1], p.V[2], p.V[3], false);
                    double dx = p.V[2] - p.V[0], dy = p.V[3] - p.V[1], len = Math.Sqrt(dx * dx + dy * dy);
                    if (len > 1e-9)
                    {
                        double phi = Math.Abs(Math.Atan2(dy, dx) % Math.PI);
                        if (phi > Math.PI / 2) phi = Math.PI - phi;
                        dir[phi < Math.PI / 8 ? 0 : phi > 3 * Math.PI / 8 ? 1 : 2] += len; wd += len;
                    }
                }
                else if (p.T == "C" && p.V.Length >= 3)
                {
                    d.Circulos++;
                    rMaxCirc = Math.Max(rMaxCirc, p.V[2]);
                    const int n = 24;
                    for (int i = 0; i < n; i++)
                    {
                        double a0 = 2 * Math.PI * i / n, a1 = 2 * Math.PI * (i + 1) / n;
                        Massa(p.V[0] + p.V[2] * Math.Cos(a0), p.V[1] + p.V[2] * Math.Sin(a0), p.V[0] + p.V[2] * Math.Cos(a1), p.V[1] + p.V[2] * Math.Sin(a1), true);
                    }
                }
                else if (p.T == "A" && p.V.Length >= 4)
                {
                    d.Arcos++;
                    for (int i = 2; i + 1 < p.V.Length; i += 2) Massa(p.V[i - 2], p.V[i - 1], p.V[i], p.V[i + 1], true);
                }
            }
            if (wTot > 0) for (int i = 0; i < rad.Length; i++) rad[i] /= wTot;
            d.PerfilRadial = rad;
            d.RaioMedioLinhas = wL > 0 ? sL / wL : -1;
            d.RaioMedioCurvas = wC > 0 ? sC / wC : -1;
            if (wd > 0) for (int i = 0; i < 3; i++) dir[i] /= wd;
            if (d.RazaoAspecto < 1.2) { double o = (dir[0] + dir[1]) / 2.0; dir[0] = o; dir[1] = o; }
            d.PerfilDirecao = dir;
            d.RazaoCirculoMaior = rMaxCirc >= 0 ? 2 * rMaxCirc * R / ladoMaiorMm : -1;
            d.FracCurvas = wTot > 0 ? wC / wTot : -1;
            return d;
        }

        /// <summary>Normaliza primitivas em mm (qualquer origem; maior eixo em X) para o padrão: centro na caixa e unidade = meia-diagonal.</summary>
        private static (List<PrimitivaNorm> Prims, double Maior, double Menor) Normalizar(List<PrimitivaNorm> mm)
        {
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            void Cobre(double x, double y) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
            foreach (var p in mm)
            {
                if (p.T == "C") { Cobre(p.V[0] - p.V[2], p.V[1] - p.V[2]); Cobre(p.V[0] + p.V[2], p.V[1] + p.V[2]); }
                else for (int i = 0; i + 1 < p.V.Length; i += 2) Cobre(p.V[i], p.V[i + 1]);
            }
            double W = x1 - x0, H = y1 - y0, cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, R = Math.Sqrt(W * W + H * H) / 2;
            double Q(double v) => Math.Round(v, 4);
            var r = new List<PrimitivaNorm>();
            foreach (var p in mm)
            {
                var v = new double[p.V.Length];
                if (p.T == "C") { v[0] = Q((p.V[0] - cx) / R); v[1] = Q((p.V[1] - cy) / R); v[2] = Q(p.V[2] / R); }
                else for (int i = 0; i + 1 < v.Length; i += 2) { v[i] = Q((p.V[i] - cx) / R); v[i + 1] = Q((p.V[i + 1] - cy) / R); }
                r.Add(new PrimitivaNorm { T = p.T, V = v });
            }
            return (r, Math.Max(W, H), Math.Min(W, H));
        }

        private static List<(double X, double Y)> ArcoPts(double cx, double cy, double r, double a0Graus, double a1Graus, int n = 16)
        {
            var l = new List<(double, double)>();
            for (int i = 0; i <= n; i++)
            {
                double a = (a0Graus + (a1Graus - a0Graus) * i / n) * Math.PI / 180.0;
                l.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
            }
            return l;
        }

        private static void Retangulo(List<PrimitivaNorm> l, double x0, double y0, double x1, double y1)
        {
            l.Add(PrimitivaNorm.Linha(x0, y0, x1, y0)); l.Add(PrimitivaNorm.Linha(x1, y0, x1, y1));
            l.Add(PrimitivaNorm.Linha(x1, y1, x0, y1)); l.Add(PrimitivaNorm.Linha(x0, y1, x0, y0));
        }

        private static FormaAprendida Montar(string nome, List<PrimitivaNorm> mm)
        {
            var (prims, maior, menor) = Normalizar(mm);
            var d = DePrevia(prims, maior, menor);
            return new FormaAprendida
            {
                Nome = nome, Tipo = "Aparelho sanitário", BaseInicial = true, Validada = false,
                LadoMaiorMm = maior, LadoMenorMm = menor,
                Linhas = d.Linhas, Arcos = d.Arcos, Circulos = d.Circulos,
                PerfilRadial = d.PerfilRadial, PerfilDirecao = d.PerfilDirecao,
                RaioMedioLinhas = d.RaioMedioLinhas, RaioMedioCurvas = d.RaioMedioCurvas, RazaoCirculoMaior = d.RazaoCirculoMaior, FracCurvas = d.FracCurvas,
                AmostrasPadrao = 0, Amostras = 0, Previa = prims,
                Tratamentos = new List<string> { "base inicial" },
                Origens = new List<string> { "Base inicial (padrão de referência do plugin)" }
            };
        }

        /// <summary>Padrão de referência "Parede": duas linhas paralelas (3000 × 150 mm), apenas referência de proporção; o comprimento não é fixo.</summary>
        public static FormaAprendida CriarParede()
        {
            var l = new List<PrimitivaNorm> { PrimitivaNorm.Linha(-1500, -75, 1500, -75), PrimitivaNorm.Linha(-1500, 75, 1500, 75) };
            var f = Montar(MemoriaFormasStore.TipoParede, l);
            f.Tipo = MemoriaFormasStore.TipoParede;
            return f;
        }

        /// <summary>Formas de referência (vista em planta, maior eixo em X): Vaso Sanitario, Pia ou Cuba e Chuveiro.</summary>
        public static List<FormaAprendida> Criar()
        {
            // Vaso sanitário: caixa acoplada + bacia oval (contorno externo e interno)
            var vaso = new List<PrimitivaNorm>();
            Retangulo(vaso, -350, -170, -190, 170);
            vaso.Add(PrimitivaNorm.Linha(-190, -150, 150, -150)); vaso.Add(PrimitivaNorm.Linha(-190, 150, 150, 150));
            vaso.Add(PrimitivaNorm.Arco(ArcoPts(150, 0, 150, -90, 90)));
            vaso.Add(PrimitivaNorm.Linha(-150, -110, 150, -110)); vaso.Add(PrimitivaNorm.Linha(-150, 110, 150, 110));
            vaso.Add(PrimitivaNorm.Arco(ArcoPts(150, 0, 110, -90, 90)));

            // Pia ou cuba: bancada retangular, cuba interna, ralo e torneira
            var pia = new List<PrimitivaNorm>();
            Retangulo(pia, -300, -225, 300, 225);
            Retangulo(pia, -250, -165, 250, 165);
            pia.Add(PrimitivaNorm.Circulo(0, 0, 25));
            pia.Add(PrimitivaNorm.Circulo(0, 195, 18));

            // Chuveiro (box quadrado): contorno, ralo central e ducha no canto
            var chuveiro = new List<PrimitivaNorm>();
            Retangulo(chuveiro, -450, -450, 450, 450);
            chuveiro.Add(PrimitivaNorm.Circulo(0, 0, 50));
            chuveiro.Add(PrimitivaNorm.Circulo(-375, 375, 75));

            return new List<FormaAprendida> { Montar("Vaso Sanitario", vaso), Montar("Pia ou Cuba", pia), Montar("Chuveiro", chuveiro) };
        }
    }
}
