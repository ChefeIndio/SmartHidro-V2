using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BahrHidro.Core.Recognition;
using BahrHidro.Core.Routing;

namespace BahrHidro.Revit.Services
{
    public enum FonteReconhecimento { Auto, Dwg, DwgExterno, Ifc, Revit }

    /// <summary>Resultado do reconhecimento/ensino. <c>Mensagem</c> é o texto explicativo completo para a tela e o relatório.</summary>
    public sealed record ResultadoReconhecimentoGeometria(bool Sucesso, string Mensagem, int Candidatos, int Reconhecidos, int Inseridos);

    /// <summary>Uma forma lida na planta e o que a memória achou dela (janela de revisão): prévia, motivo, critérios e posição.</summary>
    public sealed record DeteccaoRevisao(
        string Id, string Titulo, string Origem, string Tratamento, string Detalhe,
        string FormaId, string FormaNome, double Similaridade, bool Reconhecida, bool Validada,
        string Motivo, string Padrao,
        IReadOnlyList<PrimitivaNorm> Previa, IReadOnlyList<PrimitivaNorm> PreviaForma, IReadOnlyList<ItemSimilaridade> Criterios,
        double XM, double YM, double ZM, bool TemParede, bool Selecionavel);

    public sealed record AnaliseFormasResultado(bool Sucesso, string Mensagem, int Candidatos, int Reconhecidos, IReadOnlyList<DeteccaoRevisao> Deteccoes);

    /// <summary>
    /// Reconhecimento geométrico de bocais de Água Fria com memória de formas aprendível.
    /// Fontes: DWG (importado/vinculado no projeto ou em vínculo Revit), DWG externo (importação temporária desfeita),
    /// elementos/vínculos IFC e elementos/vínculos Revit. Tratamento: agrupado (bloco, grupo, família, elemento) e explodido
    /// (linhas/arcos/polilinhas soltos, analisados por assinatura geométrica).
    /// </summary>
    public static class ReconhecedorGeometriaHidraulicaService
    {
        private const double MmPorPe = 304.8;
        private const double ToleranciaAgrupamentoPes = 100.0 / MmPorPe;   // 100 mm entre curvas da mesma forma
        private const double ParedeMaxPes = 1200.0 / MmPorPe;              // parede "próxima": até 1,20 m
        private const double MinFormaMm = 15, MaxFormaMm = 1500;
        private const double LinhaLongaMm = 2000, RuidoMm = 0.5;
        private const int MaxPontosPorForma = 5000, MaxElementosPorDocumento = 2500, MaxCandidatos = 5000;

        // paredes por geometria (pares de linhas paralelas): sem tamanho rígido; só limites de sanidade
        private const double ParedeMinCompMm = 800;            // trecho paralelo mínimo (e ≥ 5× a espessura)
        private const double ParedeMaxCompMm = 60000;          // limite ao ENSINAR uma parede (60 m)
        private const double ParedeAngTolGraus = 1.5;
        private const int MaxSegmentosParede = 60000, MaxParedesGeo = 800, MaxParedesNaJanela = 30;

        // ------------------------------------------------------------------------------------------------ modelos internos

        private sealed class Candidato
        {
            public string Origem = "";
            public string TipoFonte = "";            // "DWG", "IFC", "Revit"
            public bool Agrupado;
            public string Detalhe = "";              // bloco, grupo, família, elemento, linhas/arcos soltos
            public DescritorGeometrico Descritor = new();
            public XYZ Centro = XYZ.Zero;
            public double MinX, MaxX, MinY, MaxY;
            public Level? NivelPreferido;
            public string Tratamento => Agrupado ? "agrupado" : "explodido";
            /// <summary>Identificador da detecção na última análise (janela de revisão).</summary>
            public string Id = "";
            /// <summary>Elementos do PROJETO ativo que originaram a forma (selecionáveis no Revit); vazio para DWG, vínculos e linhas soltas.</summary>
            public List<ElementId> ElementoIds = new();
            /// <summary>Vista dona do DWG (importação específica de vista), para ativar antes de enquadrar.</summary>
            public ElementId? VistaId;
            /// <summary>Candidato que é uma PAREDE detectada por geometria (par de linhas paralelas), não um bocal.</summary>
            public bool EhParede;
            /// <summary>Eixo (linha de centro) da parede detectada, em pés.</summary>
            public ParedeSeg Eixo;
            public double EspessuraMm;
        }

        private readonly record struct ParedeSeg(double X0, double Y0, double X1, double Y1);

        /// <summary>Segmento reto lido da fonte (DWG/IFC/DirectShape), em coordenadas do projeto, para a busca de paredes.</summary>
        private sealed class SegFonte
        {
            public XYZ A = XYZ.Zero, B = XYZ.Zero;
            public string Origem = "";
            public ElementId? Vista;
            public double Comp => Math.Sqrt((B.X - A.X) * (B.X - A.X) + (B.Y - A.Y) * (B.Y - A.Y));
        }

        /// <summary>Par de linhas paralelas que forma uma parede: trechos sobrepostos das duas linhas, eixo, espessura e comprimento (pés).</summary>
        private sealed record ParParede(ParedeSeg Eixo, XYZ A0, XYZ A1, XYZ B0, XYZ B1, double EspPes, double CompPes, string Origem, ElementId? Vista);

        private sealed class Acumulador
        {
            public readonly List<XYZ> Pts = new();
            /// <summary>Segmentos de linha (já em coordenadas do projeto) para a direção das linhas.</summary>
            public readonly List<(XYZ A, XYZ B)> Segs = new();
            /// <summary>Amostras de "massa" (comprimento) ao longo das curvas, para o perfil radial normalizado.</summary>
            public readonly List<(double X, double Y, double W, bool Curva)> Massa = new();
            public readonly List<double> Diam = new();   // diâmetros dos círculos (pés)
            public int Linhas, Arcos, Circulos;
            public bool Truncado;
            /// <summary>Primitivas brutas (coordenadas do projeto, pés) para a prévia vetorial: "L" x1,y1,x2,y2; "C" cx,cy,r; "A" pontos x,y.</summary>
            public readonly List<(char T, double[] V)> Prims = new();
            private const int MaxPrims = 4000;

            private XYZ T(XYZ p, Transform? tf) => tf != null ? tf.OfPoint(p) : p;

            private void P(XYZ p, Transform? tf)
            {
                if (Pts.Count >= MaxPontosPorForma) { Truncado = true; return; }
                Pts.Add(T(p, tf));
            }

            private void Seg(XYZ a, XYZ b, bool curva, bool contaLinha)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9) return;
                if (contaLinha) Segs.Add((a, b));
                if (Massa.Count >= 30000) { Truncado = true; return; }
                const int k = 6;   // subamostragem: comprimento distribuído ao longo do segmento
                for (int i = 0; i < k; i++)
                {
                    double t = (i + 0.5) / k;
                    Massa.Add((a.X + dx * t, a.Y + dy * t, len / k, curva));
                }
            }

            public void AddCurva(Curve c, Transform? tf, bool soHorizontaisLinha = false)
            {
                if (c == null) return;
                if (c is Line ln)
                {
                    var a = T(ln.GetEndPoint(0), tf); var b = T(ln.GetEndPoint(1), tf);
                    bool conta = !soHorizontaisLinha || Math.Abs(a.Z - b.Z) < 1e-4;
                    if (conta)
                    {
                        Linhas++; Seg(a, b, false, true);
                        if (Prims.Count < MaxPrims) Prims.Add(('L', new[] { a.X, a.Y, b.X, b.Y }));
                    }
                    P(a, null); P(b, null);
                    return;
                }
                bool circulo = c is Arc && c.IsClosed;
                if (circulo)
                {
                    Circulos++; Diam.Add(((Arc)c).Radius * 2);
                    var ce = T(((Arc)c).Center, tf);
                    if (Prims.Count < MaxPrims) Prims.Add(('C', new[] { ce.X, ce.Y, ((Arc)c).Radius }));
                }
                else Arcos++;
                XYZ? ant = null;
                var curva = new List<double>();
                foreach (var q in c.Tessellate())
                {
                    var p = T(q, tf);
                    P(p, null);
                    if (!circulo) { curva.Add(p.X); curva.Add(p.Y); }
                    if (ant != null) Seg(ant, p, true, false);
                    ant = p;
                }
                if (!circulo && curva.Count >= 4 && Prims.Count < MaxPrims) Prims.Add(('A', ReduzirPontos(curva, 32)));
            }

            public void AddPoli(PolyLine pl, Transform? tf)
            {
                var pts = pl.GetCoordinates();
                if (pts.Count > 1) Linhas += pts.Count - 1;
                XYZ? ant = null;
                foreach (var q in pts)
                {
                    var p = T(q, tf);
                    P(p, null);
                    if (ant != null)
                    {
                        Seg(ant, p, false, true);
                        if (Prims.Count < MaxPrims) Prims.Add(('L', new[] { ant.X, ant.Y, p.X, p.Y }));
                    }
                    ant = p;
                }
            }

            /// <summary>Reduz a lista (x,y,x,y...) a no máximo <paramref name="max"/> pontos, mantendo o primeiro e o último.</summary>
            private static double[] ReduzirPontos(List<double> xy, int max)
            {
                int n = xy.Count / 2;
                if (n <= max) return xy.ToArray();
                var r = new List<double>();
                for (int i = 0; i < max; i++)
                {
                    int k = (int)Math.Round(i * (n - 1) / (double)(max - 1));
                    r.Add(xy[2 * k]); r.Add(xy[2 * k + 1]);
                }
                return r.ToArray();
            }

            public void Merge(Acumulador o)
            {
                Pts.AddRange(o.Pts); Segs.AddRange(o.Segs); Massa.AddRange(o.Massa); Diam.AddRange(o.Diam);
                foreach (var pr in o.Prims) { if (Prims.Count >= MaxPrims) break; Prims.Add(pr); }
                Linhas += o.Linhas; Arcos += o.Arcos; Circulos += o.Circulos;
                if (o.Truncado || Pts.Count > MaxPontosPorForma) Truncado = true;
            }
        }

        private sealed class Ctx
        {
            public FonteReconhecimento Filtro;
            public ElementId? SomenteImportId;
            /// <summary>Paredes NATIVAS do Revit (projeto e vínculos): referência prioritária para o Joelho LR.</summary>
            public List<ParedeSeg> Paredes = new();
            /// <summary>Paredes detectadas por geometria (pares de linhas paralelas em DWG explodido/bloco, IFC ou vínculo): usadas quando não há parede nativa por perto.</summary>
            public List<ParedeSeg> ParedesGeo = new();
            /// <summary>Candidatos (descritor/prévia) das paredes detectadas, na mesma ordem de <see cref="ParedesGeo"/>.</summary>
            public List<Candidato> ParedesCands = new();
            public MemoriaFormasStore? Store;
            public double EspMinMm = 60, EspMaxMm = 450;
            public int ParesBrutos;
            public bool ParedeLimite;

            // escopo da análise: seleção ativa (prioridade) ou vista ativa
            public Document? DocAtivo;
            public HashSet<long>? Selecionados;
            public ElementId? VistaId;
            public (double X0, double Y0, double X1, double Y1)? Caixa;
            public bool EmVinculo;
            public string EscopoDescricao = "";
            public int RuidoDescartado, ForaDoEscopo;
            public int ComplementadosModelo;

            /// <summary>Elemento dentro do escopo? Com seleção: só os selecionados (e o conteúdo de vínculos selecionados). Com vista: o coletor já filtra.</summary>
            public bool Passa(Document d, Element el)
            {
                if (Selecionados == null) return true;
                if (!ReferenceEquals(d, DocAtivo)) return EmVinculo;
                return Selecionados.Contains(el.Id.Value);
            }

            public bool NaCaixa(double x, double y)
            {
                if (Caixa is not { } c) return true;
                const double m = 1000.0 / 304.8;   // folga de 1 m
                return x >= c.X0 - m && x <= c.X1 + m && y >= c.Y0 - m && y <= c.Y1 + m;
            }
            public List<Candidato> Cands = new();
            public Dictionary<string, (int Agrupados, int Explodidos)> PorOrigem = new();
            public int IgnoradosTamanho, Truncados, BlocosDesmembrados, LinhasLongasIgnoradas, RuidoIgnorado;
            public bool AtingiuLimite;
            /// <summary>Contexto da leitura em andamento (copiado para cada candidato criado): vista do DWG e elementos do projeto.</summary>
            public ElementId? VistaAtual;
            public List<ElementId> ElementosAtuais = new();
            private int _seq;
            public string NovoId() => (++_seq).ToString();
            public bool QuerDwg => Filtro is FonteReconhecimento.Auto or FonteReconhecimento.Dwg or FonteReconhecimento.DwgExterno;
            public bool QuerIfc => Filtro is FonteReconhecimento.Auto or FonteReconhecimento.Ifc;
            public bool QuerRevit => Filtro is FonteReconhecimento.Auto or FonteReconhecimento.Revit;

            public void Contar(string origem, bool agrupado)
            {
                PorOrigem.TryGetValue(origem, out var v);
                PorOrigem[origem] = agrupado ? (v.Agrupados + 1, v.Explodidos) : (v.Agrupados, v.Explodidos + 1);
            }

            public void Adicionar(Candidato c)
            {
                if (Cands.Count >= MaxCandidatos) { AtingiuLimite = true; return; }
                if (!NaCaixa(c.Centro.X, c.Centro.Y)) { ForaDoEscopo++; return; }
                c.Id = NovoId();
                Cands.Add(c);
                Contar(c.Origem, c.Agrupado);
            }
        }

        // ------------------------------------------------------------------------------------------------ API pública

        public static FonteReconhecimento ParseFonte(string? tag) => (tag ?? "").Trim().ToLowerInvariant() switch
        {
            "dwg" => FonteReconhecimento.Dwg,
            "dwgexterno" => FonteReconhecimento.DwgExterno,
            "ifc" => FonteReconhecimento.Ifc,
            "revit" => FonteReconhecimento.Revit,
            _ => FonteReconhecimento.Auto
        };

        /// <summary>Lê as fontes, reconhece formas pela memória aprendida e insere o Joelho LR da Amanco nos bocais reconhecidos.</summary>
        public static ResultadoReconhecimentoGeometria DetectarEInserirBocais(UIApplication uiApp, string? fonteTag, string? dwgExterno)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            // Motor principal: reconhecimento visual (ONNX). Sem o modelo na pasta Modelos\, cai no reconhecedor geométrico por linhas.
            string avisoVisual = "";
            if ((fonteTag ?? "").Trim().Equals("visual", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(Path.Combine(ReconhecedorVisualOnnxService.PastaModelos, "smarthidro_pontos.onnx")))
                    return ReconhecedorVisualOnnxService.DetectarEInserir(uiApp);
                avisoVisual = "Modelo visual (Modelos\\smarthidro_pontos.onnx) não encontrado: usando o reconhecedor geométrico por linhas (fonte Automática).\n";
            }
            var fonte = ParseFonte(fonteTag);

            // Regra: sem a biblioteca da Amanco carregada, orienta antes de qualquer análise/inserção.
            var joelho = CarregadorBibliotecaFabricante.LocalizarJoelhoLR(doc, "amanco");
            if (joelho == null)
                return Falha(MensagemSemJoelho);

            if (fonte == FonteReconhecimento.DwgExterno && (string.IsNullOrWhiteSpace(dwgExterno) || !File.Exists(dwgExterno)))
                return Falha("Fonte DWG externo selecionada, mas o arquivo .dwg não foi informado ou não existe.");

            var store = AbrirMemoria(out string? erroMem);
            if (store == null) return Falha(erroMem!);

            var ctx = new Ctx { Filtro = fonte, Paredes = ColetarParedes(doc), Store = store };
            DefinirEscopo(uidoc, ctx);
            string origemExterna = "";
            try
            {
                if (fonte == FonteReconhecimento.DwgExterno)
                {
                    origemExterna = $"DWG externo '{Path.GetFileName(dwgExterno)}' (importação temporária, desfeita ao final)";
                    ColetarDwgExternoTemporario(uidoc, dwgExterno!, ctx);
                }
                else ColetarTudo(doc, ctx);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Falha ao ler a geometria da fonte: " + ex.Message);
            }

            var sb = new StringBuilder(avisoVisual);
            CabecalhoOrigens(sb, ctx, origemExterna);

            if (ctx.Cands.Count == 0)
            {
                sb.AppendLine("\nNenhuma forma candidata foi encontrada nas fontes lidas (formas entre 15 mm e 1,5 m).");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            var reconhecidos = ReconhecerEExplicar(ctx, store, sb);
            if (reconhecidos.Count == 0)
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), ctx.Cands.Count, 0, 0);

            // formas da base inicial ainda sem amostra real nem validação não inserem sozinhas
            var paraInserir = reconhecidos.Where(r => !EhBaseNaoValidada(r.M.Forma)).ToList();
            int barrados = reconhecidos.Count - paraInserir.Count;
            if (barrados > 0)
                sb.AppendLine($"  ⚠ {barrados} detecção(ões) bateram só com a BASE INICIAL (ainda sem amostra real nem validação) e não foram inseridas: ensine/valide a forma na janela de revisão.");
            if (paraInserir.Count == 0)
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), ctx.Cands.Count, reconhecidos.Count, 0);

            // inserção do Joelho LR da Amanco
            var ins = InserirJoelhos(doc, joelho, paraInserir.Select(r => (r.C, r.M.Forma.Nome)).ToList(), ctx.Paredes, ctx.ParedesGeo, sb);
            if (ins.Abortou)
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), ctx.Cands.Count, reconhecidos.Count, 0);
            return new ResultadoReconhecimentoGeometria(ins.Inseridos > 0 || ins.JaExistiam > 0, sb.ToString().TrimEnd(), ctx.Cands.Count, reconhecidos.Count, ins.Inseridos);
        }

        private static bool EhBaseNaoValidada(FormaAprendida f) => f.BaseInicial && !f.Validada;

        private const string MensagemSemJoelho =
            "O Joelho LR da Amanco (família AmancoWavin_ConexõesdeTubos_ÁguaFriaSoldávelJoelhocomBuchadeLatão) ainda não está neste projeto.\n" +
            "Carregue primeiro a biblioteca: escolha \"Agua Fria - Amanco\" e clique em \"Carregar Biblioteca\"; depois insira os bocais.";

        /// <summary>Compara cada candidato com a memória, escreve a explicação completa em <paramref name="sb"/> e devolve os reconhecidos.</summary>
        private static List<(Candidato C, ResultadoMatchForma M)> ReconhecerEExplicar(Ctx ctx, MemoriaFormasStore store, StringBuilder sb)
        {
            var reconhecidos = new List<(Candidato C, ResultadoMatchForma M)>();
            foreach (var c in ctx.Cands)
            {
                var m = store.Reconhecer(c.Descritor);
                if (m != null) reconhecidos.Add((c, m));
            }
            sb.AppendLine();
            sb.AppendLine($"Memória de formas ({store.Caminho}): {store.Formas.Count} forma(s) aprendida(s).");
            if (store.Formas.Count == 0)
                sb.AppendLine("  A memória está vazia: use \"Ensinar por Clique\" ou \"Ensinar Linhas Selecionadas\" para ensinar o bocal; nas próximas execuções ele será reconhecido automaticamente.");
            else if (reconhecidos.Count == 0)
                sb.AppendLine($"  Nenhum dos {ctx.Cands.Count} candidato(s) atingiu a similaridade de padrão mínima ({MemoriaFormasStore.LimiarPadrao:P0}) com as formas aprendidas. Veja os motivos abaixo e ensine variações se for o caso.");
            else
            {
                var resumo = string.Join(", ", reconhecidos.GroupBy(r => r.M.Forma.Nome)
                    .Select(g => $"{g.Key} ×{g.Count()} ({(g.First().M.Forma.Validada ? "validada" : "AINDA NÃO VALIDADA")}, similaridade média {g.Average(x => x.M.Similaridade):P0})"));
                sb.AppendLine($"  {reconhecidos.Count} de {ctx.Cands.Count} candidato(s) reconhecido(s) automaticamente pela memória aprendida, sem novo treinamento: {resumo}.");
                foreach (var g in reconhecidos.GroupBy(r => r.M.Forma.Nome).Take(6))
                    sb.AppendLine($"  • Motivo ({g.Count()}×): {MemoriaFormasStore.ExplicarMotivo(g.OrderByDescending(x => x.M.Similaridade).First().M)}");
                int expl = reconhecidos.Count(r => !r.C.Agrupado);
                if (expl > 0) sb.AppendLine($"  ({expl} deles são desenhos EXPLODIDOS, reconhecidos só pelo padrão geométrico.)");
            }

            var naoReconhecidos = ctx.Cands.Where(c => reconhecidos.All(r => !ReferenceEquals(r.C, c))).ToList();
            if (naoReconhecidos.Count > 0)
            {
                sb.AppendLine($"  {naoReconhecidos.Count} candidato(s) sem correspondência forte (não listados na janela). Os 3 padrões mais frequentes e o motivo:");
                var tops = naoReconhecidos
                    .GroupBy(c => (Math.Round(c.Descritor.RazaoAspecto * 4) / 4, c.Descritor.Linhas, c.Descritor.Arcos, c.Descritor.Circulos))
                    .OrderByDescending(g => g.Count()).Take(3);
                foreach (var g in tops)
                {
                    var ex = g.First();
                    sb.AppendLine($"    - {g.Count()}× [{MemoriaFormasStore.DescreverPadrao(ex.Descritor)}] — {MemoriaFormasStore.ExplicarMotivo(store.MelhorCandidata(ex.Descritor))}");
                }
                sb.AppendLine("    Se algum for um bocal, ensine-o (por clique ou por linhas selecionadas).");
            }
            int naoValid = reconhecidos.Count(r => !r.M.Forma.Validada);
            if (naoValid > 0) sb.AppendLine($"  ⚠ {naoValid} bocal(is) vieram de forma(s) ainda não validada(s): confira na janela de revisão (botão \"Revisar formas\").");

            return reconhecidos;
        }

        private sealed record ResumoInsercao(int Inseridos, int JaExistiam, int Falhas, int SemParede, bool Abortou);

        private const double RaioAntiDuplicidadePes = 150.0 / MmPorPe;

        /// <summary>Prefixo gravado em "Comentários" da instância do Joelho LR para marcá-la como ponto de bocal confirmado (persiste no arquivo).</summary>
        public const string MarcaBocalAguaFria = "SmartHidro:BocalAF";
        private static readonly HashSet<long> _bocaisConfirmados = new();

        private static void MarcarBocal(FamilyInstance fi, string forma, double altM)
        {
            try
            {
                var p = fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (p != null && !p.IsReadOnly)
                    p.Set($"{MarcaBocalAguaFria}|{forma}|{altM.ToString("F3", CultureInfo.InvariantCulture)}");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
            lock (_lockAnalise) _bocaisConfirmados.Add(fi.Id.Value);
        }

        /// <summary>Ponto de bocal confirmado (Joelho LR marcado) para o traçado: elemento, altura sobre o nível (m), rótulo do aparelho e posição.</summary>
        public sealed record PontoBocalConfirmado(Element Elemento, double AlturaM, string Rotulo, XYZ Ponto);

        /// <summary>
        /// Coleta os Joelhos LR marcados como pontos de bocal confirmados (marca em Comentários ou inseridos nesta sessão). Usado pelo
        /// Traçado Automático de Água Fria, que passa a achar esses pontos sozinho.
        /// </summary>
        public static List<PontoBocalConfirmado> ColetarPontosBocalConfirmados(Document doc)
        {
            var res = new List<PontoBocalConfirmado>();
            HashSet<long> recentes;
            lock (_lockAnalise) recentes = new HashSet<long>(_bocaisConfirmados);
            foreach (var fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_PipeFitting).Cast<FamilyInstance>())
            {
                string c = "";
                try { c = fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? ""; } catch { }
                bool marcado = c.StartsWith(MarcaBocalAguaFria, StringComparison.Ordinal);
                if (!marcado && !recentes.Contains(fi.Id.Value)) continue;
                if (fi.Location is not LocationPoint lp) continue;
                string forma = ""; double alt = -1;
                if (marcado)
                {
                    var partes = c.Split('|');
                    if (partes.Length > 1) forma = partes[1];
                    if (partes.Length > 2 && double.TryParse(partes[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)) alt = a;
                }
                if (alt <= 0)
                {
                    var lv = doc.GetElement(fi.LevelId) as Level;
                    alt = lv != null ? (lp.Point.Z - lv.Elevation) * 0.3048 : TracadoAutomaticoPlanner.ObterAlturaNormativaMetros(forma);
                    if (alt <= 0) alt = 0.60;
                }
                res.Add(new PontoBocalConfirmado(fi, alt, forma, lp.Point));
            }
            return res;
        }

        /// <summary>
        /// Insere o Joelho LR da Amanco nos bocais informados (sem duplicar no mesmo ponto) e escreve o resumo em <paramref name="sb"/>.
        /// Posição: 1) eixo da parede NATIVA do Revit mais próxima; 2) sem parede nativa por perto, eixo da parede detectada/aprendida por
        /// geometria; 3) só sem nenhuma parede por perto, o centro da forma. Cada bocal gera no máximo UM joelho.
        /// </summary>
        private static ResumoInsercao InserirJoelhos(Document doc, FamilySymbol joelho, List<(Candidato C, string Nome)> alvos,
                                                     List<ParedeSeg> paredes, List<ParedeSeg> paredesGeo, StringBuilder sb)
        {
            int inseridos = 0, jaExistiam = 0, falhas = 0, semParede = 0, naNativa = 0, naGeo = 0;
            string? primeiraFalha = null;
            try
            {
                var existentes = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_PipeFitting)
                    .Cast<FamilyInstance>().Where(fi => fi.Symbol?.Id == joelho.Id)
                    .Select(fi => (Fi: (FamilyInstance?)fi, P: (fi.Location as LocationPoint)?.Point)).Where(x => x.P != null).Select(x => (x.Fi, P: x.P!)).ToList();

                using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Inserir Bocais (Joelho LR Amanco)");
                tx.Start();
                if (!joelho.IsActive) { joelho.Activate(); doc.Regenerate(); }

                foreach (var (c, nome) in alvos)
                {
                    try
                    {
                        var (pt, refParede) = PontoDoBocal(c, paredes, paredesGeo);
                        if (refParede == RefParede.Nenhuma) semParede++;
                        var nivel = NivelPara(doc, c.Centro.Z, c.NivelPreferido);
                        if (nivel == null) { falhas++; primeiraFalha ??= "projeto sem Level."; continue; }
                        double altM = TracadoAutomaticoPlanner.ObterAlturaNormativaMetros(nome);
                        if (altM <= 0) altM = 0.60;
                        var ponto = new XYZ(pt.X, pt.Y, nivel.Elevation + altM / 0.3048);

                        // trava anti-duplicidade espacial: no máximo 1 Joelho LR em 150 mm (planta e cota) por ponto confirmado
                        var igual = existentes.FirstOrDefault(e => Math.Sqrt((e.P.X - ponto.X) * (e.P.X - ponto.X) + (e.P.Y - ponto.Y) * (e.P.Y - ponto.Y)) <= RaioAntiDuplicidadePes
                                                                   && Math.Abs(e.P.Z - ponto.Z) <= RaioAntiDuplicidadePes);
                        if (igual.Fi != null)
                        {
                            MarcarBocal(igual.Fi, nome, altM);   // o joelho que já está lá passa a ser o ponto confirmado (o traçado o encontra)
                            jaExistiam++; continue;
                        }

                        var novo = doc.Create.NewFamilyInstance(ponto, joelho, nivel, StructuralType.NonStructural);
                        MarcarBocal(novo, nome, altM);
                        existentes.Add((novo, ponto));
                        inseridos++;
                        if (refParede == RefParede.Nativa) naNativa++; else if (refParede == RefParede.Geometrica) naGeo++;
                    }
                    catch (Exception exI)
                    {
                        falhas++; primeiraFalha ??= exI.Message;
                        RelatorioOperacao.Registrar(exI, "ReconhecedorGeometriaHidraulica");
                    }
                }
                tx.ConfirmarOuFalhar();
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                sb.AppendLine($"\nInserção do Joelho LR da Amanco: FALHOU ({ex.Message}). Nada foi inserido.");
                return new ResumoInsercao(0, 0, 0, 0, true);
            }

            sb.AppendLine();
            sb.AppendLine($"Inserção do Joelho LR da Amanco ({joelho.FamilyName}): {inseridos} inserido(s), {jaExistiam} já existia(m) a menos de {RaioAntiDuplicidadePes * MmPorPe:F0} mm (não duplicado), {falhas} falha(s).");
            sb.AppendLine("  Os joelhos inseridos (e os já existentes no ponto) ficam MARCADOS como pontos de bocal confirmados: o Traçado Automático de Água Fria os coleta direto, sem você selecionar nada.");
            sb.AppendLine("  Posição: eixo da parede NATIVA do Revit mais próxima (até 1,20 m do centro da forma); sem parede nativa por perto, eixo da parede detectada/aprendida por geometria (DWG, IFC ou vínculo); só sem nenhuma parede por perto, o centro da forma. Altura pela altura normativa do aparelho (0,60 m se desconhecida).");
            if (inseridos > 0) sb.AppendLine($"  Referência usada nos inseridos: {naNativa} em parede nativa, {naGeo} em parede detectada por geometria, {inseridos - naNativa - naGeo} no centro da forma. Paredes de referência: {paredes.Count} nativa(s) e {paredesGeo.Count} por geometria.");
            if (semParede > 0) sb.AppendLine($"  ⚠ {semParede} bocal(is) sem NENHUMA parede por perto (nem nativa nem por geometria): tratado(s) no centro da forma. A rotação do joelho não é ajustada nesta etapa.");
            else sb.AppendLine("  A rotação do joelho não é ajustada nesta etapa; confira a direção de saída no Revit.");
            if (primeiraFalha != null) sb.AppendLine($"  Primeira falha: {primeiraFalha}");
            return new ResumoInsercao(inseridos, jaExistiam, falhas, semParede, false);
        }

        /// <summary>
        /// "Ensinar Forma": o usuário clica sobre a forma (bloco, grupo, elemento ou desenho explodido) e ela é gravada na memória
        /// com o nome informado. Com DWG externo, o arquivo é importado na vista ativa (permanece) para que se possa apontar a forma.
        /// </summary>
        public static ResultadoReconhecimentoGeometria EnsinarForma(UIApplication uiApp, string nomeForma, string? tipoForma, string? fonteTag, string? dwgExterno)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            if (string.IsNullOrWhiteSpace(nomeForma))
                return Falha("Informe o nome da forma (ex.: Lavatório, Chuveiro, Vaso) antes de clicar em \"Ensinar Forma\".");
            var fonte = ParseFonte(fonteTag);

            var store = AbrirMemoria(out string? erroMem);
            if (store == null) return Falha(erroMem!);

            // "Parede": padrão alongado/paralelo (sem tamanho rígido) — não passa pela faixa de 15 mm–1,5 m dos bocais
            if (MemoriaFormasStore.EhParede(nomeForma, tipoForma))
                return EnsinarParedePorClique(uidoc, store, fonte, dwgExterno);

            var ctx = new Ctx { Filtro = fonte, Paredes = ColetarParedes(doc), Store = store };
            DefinirEscopo(uidoc, ctx, permitirSelecao: false);   // o usuário aponta a forma: só a vista ativa limita
            var sb = new StringBuilder();
            string origemExterna = "";
            try
            {
                if (fonte == FonteReconhecimento.DwgExterno)
                {
                    if (string.IsNullOrWhiteSpace(dwgExterno) || !File.Exists(dwgExterno))
                        return Falha("Fonte DWG externo selecionada, mas o arquivo .dwg não foi informado ou não existe.");
                    var vista = EscolherVistaImportacao(uidoc);
                    if (vista == null) return Falha("Para importar o DWG externo é preciso uma vista de planta no projeto.");
                    var id = ImportarDwg(doc, dwgExterno, vista, persistir: true);
                    ctx.SomenteImportId = id;
                    ctx.VistaId = null; ctx.Caixa = null; ctx.Selecionados = null; ctx.EscopoDescricao = "arquivo DWG externo informado (sem filtro de vista/seleção)";
                    DetectarParedesGeometricas(doc, ctx);
                    origemExterna = $"DWG externo '{Path.GetFileName(dwgExterno)}' importado na vista '{vista.Name}'";
                    sb.AppendLine($"O DWG externo foi importado na vista '{vista.Name}' para você apontar a forma. Ele permanece no projeto; apague-o se não precisar mais.");
                    ColetarDwg(doc, null, null, ctx);
                }
                else ColetarTudo(doc, ctx);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Falha ao ler a geometria da fonte: " + ex.Message);
            }

            CabecalhoOrigens(sb, ctx, origemExterna);
            if (ctx.Cands.Count == 0)
            {
                sb.AppendLine("\nNenhuma forma candidata encontrada nas fontes lidas; nada a ensinar.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            XYZ clique;
            try { clique = uidoc.Selection.PickPoint($"Clique sobre a forma \"{nomeForma}\" (bloco, grupo, elemento ou desenho explodido). ESC cancela."); }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return new ResultadoReconhecimentoGeometria(false, "Ensino cancelado: nenhum ponto foi clicado.", ctx.Cands.Count, 0, 0);
            }

            var alvo = ctx.Cands
                .Select(c => (C: c, D: DistanciaAoRetangulo(c, clique)))
                .OrderBy(x => Math.Round(x.D, 2)).ThenBy(x => Math.Abs(x.C.Centro.Z - clique.Z))
                .First();
            if (alvo.D > 500.0 / MmPorPe)
            {
                sb.AppendLine($"\nNenhuma forma encontrada a menos de 0,5 m do ponto clicado (a mais próxima está a {alvo.D * MmPorPe / 1000.0:F2} m). Clique mais perto da forma.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), ctx.Cands.Count, 0, 0);
            }

            var c0 = alvo.C;
            FormaAprendida forma;
            try { forma = store.Ensinar(nomeForma, tipoForma, c0.Descritor, c0.Tratamento, c0.Origem); }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Não foi possível gravar a memória de formas: " + ex.Message);
            }

            var d = c0.Descritor;
            sb.AppendLine();
            sb.AppendLine($"Forma ensinada por clique: \"{forma.Nome}\"{(string.IsNullOrWhiteSpace(forma.Tipo) ? "" : $" [{forma.Tipo}]")} (amostra nº {forma.Amostras}). Status: {MemoriaFormasStore.StatusValidacao(forma)}.");
            sb.AppendLine($"  Origem lida: {c0.Origem}.");
            sb.AppendLine(c0.Agrupado
                ? $"  Tratamento: AGRUPADO ({c0.Detalhe})."
                : "  ⚠ Tratamento: EXPLODIDO — desenho sem bloco nem grupo (linhas/arcos/polilinhas soltos); a forma foi aprendida pelo PADRÃO GEOMÉTRICO.");
            sb.AppendLine($"  Padrão identificado: {MemoriaFormasStore.DescreverPadrao(d)}.");
            sb.AppendLine($"  O que vale é o PADRÃO (proporção, composição, posição, direção, círculo e parede), normalizado pelo próprio conjunto. O tamanho ({d.LadoMaiorMm:F0} × {d.LadoMenorMm:F0} mm) é só referência: o mesmo padrão será reconhecido em outra escala.");
            sb.AppendLine($"  Memória salva em: {store.Caminho} ({store.Formas.Count} forma(s)). Nas próximas execuções, formas semelhantes serão reconhecidas automaticamente.");
            return new ResultadoReconhecimentoGeometria(true, sb.ToString().TrimEnd(), ctx.Cands.Count, 1, 0);
        }

        /// <summary>
        /// "Ensinar Linhas Selecionadas": usa os elementos já selecionados no Revit; sem seleção utilizável (ou só DWG inteiro), pede para
        /// apontar linhas/arcos individuais (inclusive dentro de DWG, mesmo explodido). Calcula a assinatura CONJUNTA e grava na memória.
        /// </summary>
        public static ResultadoReconhecimentoGeometria EnsinarLinhasSelecionadas(UIApplication uiApp, string nomeForma, string? tipoForma)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            if (string.IsNullOrWhiteSpace(nomeForma))
                return Falha("Informe o nome da forma (ex.: Lavatório) antes de clicar em \"Ensinar Linhas Selecionadas\".");
            var store = AbrirMemoria(out string? erroMem);
            if (store == null) return Falha(erroMem!);

            var acc = new Acumulador();
            int curvas = 0, elementos = 0, ignorados = 0, emVinculo = 0;
            var origens = new List<string>();

            var selecionados = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
            var elementosSel = selecionados.Where(e => e is not ImportInstance).ToList();
            bool dwgInteiroSelecionado = selecionados.Any(e => e is ImportInstance);

            if (elementosSel.Count > 0)
            {
                foreach (var el in elementosSel)
                {
                    GeometryElement? ge = null;
                    try { ge = el.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false }); } catch { }
                    if (ge == null) { ignorados++; continue; }
                    AcumularGeometria(ge, null, acc, 0);
                    elementos++;
                }
                if (elementos > 0) origens.Add($"{elementos} elemento(s) selecionado(s) no Revit");
            }
            else
            {
                IList<Reference> refs;
                try
                {
                    refs = uidoc.Selection.PickObjects(ObjectType.PointOnElement,
                        "Selecione as linhas/arcos da forma (também dentro de DWG, mesmo explodido) e clique em Concluir.");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return Falha("Ensino cancelado: nenhuma linha foi selecionada.");
                }

                foreach (var r in refs)
                {
                    if (r.LinkedElementId != ElementId.InvalidElementId) { emVinculo++; continue; }
                    var el = doc.GetElement(r);
                    if (el == null) { ignorados++; continue; }
                    GeometryObject? go = null;
                    try { go = el.GetGeometryObjectFromReference(r); } catch { }
                    if (go == null) { ignorados++; continue; }
                    // geometria de DWG vem no sistema do símbolo: aplica a transformação da instância
                    Transform? tf = el is ImportInstance ii ? ii.GetTransform() : null;
                    switch (go)
                    {
                        case Curve cv: acc.AddCurva(cv, tf); curvas++; break;
                        case PolyLine pl: acc.AddPoli(pl, tf); curvas++; break;
                        case Edge ed: acc.AddCurva(ed.AsCurve(), tf); curvas++; break;
                        case GeometryInstance gi: AcumularGeometria(gi.GetInstanceGeometry(), tf, acc, 0); curvas++; break;
                        default: ignorados++; break;
                    }
                }
                if (curvas > 0) origens.Add($"{curvas} linha(s)/arco(s)/bloco(s) apontado(s) no Revit/DWG");
            }

            var sb = new StringBuilder();
            if (dwgInteiroSelecionado && elementosSel.Count == 0)
                sb.AppendLine("Um DWG inteiro estava selecionado: ele foi ignorado como forma única; as linhas foram apontadas individualmente.");
            if (emVinculo > 0) sb.AppendLine($"⚠ {emVinculo} linha(s) em vínculo foram ignoradas (a seleção de linhas não alcança geometria dentro de vínculos; use \"Ensinar por Clique\").");
            if (ignorados > 0) sb.AppendLine($"{ignorados} item(ns) sem geometria utilizável foram ignorados.");

            if (acc.Pts.Count < 2)
            {
                sb.AppendLine("Nenhuma geometria utilizável nas linhas selecionadas; nada foi ensinado.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            bool parede = MemoriaFormasStore.EhParede(nomeForma, tipoForma);
            var ctx = new Ctx { Filtro = FonteReconhecimento.Auto, Paredes = ColetarParedes(doc), Store = store };
            DefinirEscopo(uidoc, ctx, permitirSelecao: false);
            if (!parede) DetectarParedesGeometricas(doc, ctx);   // a relação do bocal com a parede usa as mesmas paredes da análise
            int cl = ClasseTamanho(acc);
            if (parede)
            {
                var (mai, men, _, _) = CaixaOrientada(acc.Pts);
                if (mai * MmPorPe < ParedeMinCompMm || mai * MmPorPe > ParedeMaxCompMm)
                {
                    sb.AppendLine($"A seleção mede {mai * MmPorPe:F0} × {men * MmPorPe:F0} mm; para ensinar uma Parede o comprimento deve ficar entre {ParedeMinCompMm / 1000:F1} m e {ParedeMaxCompMm / 1000:F0} m. " +
                                  "Selecione as linhas paralelas da parede (qualquer comprimento nessa faixa; sem selecionar a planta inteira).");
                    return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
                }
            }
            else if (cl != 0)
            {
                var (mai, men, _, _) = CaixaOrientada(acc.Pts);
                sb.AppendLine($"A seleção mede {mai * MmPorPe:F0} × {men * MmPorPe:F0} mm, fora da faixa aceita ({MinFormaMm:F0} mm – {MaxFormaMm / 1000:F1} m). " +
                              "Selecione apenas as linhas da forma (sem paredes/eixos longos).");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            bool explodido = curvas > 0;
            string origem = "Seleção manual: " + string.Join(" + ", origens);
            var cand = CriarCandidato(acc, ctx, origem, "Seleção", !explodido, explodido ? "linhas/arcos selecionados" : "elementos selecionados", null, parede, descartarRuido: false)!;
            if (parede && (cand.Descritor.RazaoAspecto < 2.0 || cand.Descritor.Linhas < 2))
            {
                sb.AppendLine($"A seleção não tem o padrão de parede: são necessárias ao menos 2 linhas retas paralelas e alongadas (lido: {cand.Descritor.Linhas} linha(s), proporção {cand.Descritor.RazaoAspecto:F1}:1). " +
                              "Selecione as duas linhas (faces) da parede, ou a parede inteira.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            FormaAprendida forma;
            try { forma = store.Ensinar(nomeForma, tipoForma, cand.Descritor, cand.Tratamento, origem); }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Não foi possível gravar a memória de formas: " + ex.Message);
            }

            var d = cand.Descritor;
            sb.AppendLine($"Forma ensinada por linhas selecionadas: \"{forma.Nome}\"{(string.IsNullOrWhiteSpace(forma.Tipo) ? "" : $" [{forma.Tipo}]")} (amostra nº {forma.Amostras}). Status: {MemoriaFormasStore.StatusValidacao(forma)}.");
            sb.AppendLine($"  Origem lida: {origem}.");
            sb.AppendLine(explodido
                ? "  ⚠ Tratamento: EXPLODIDO — linhas/arcos soltos (sem bloco nem grupo); aprendida pelo PADRÃO CONJUNTO das linhas selecionadas."
                : "  Tratamento: AGRUPADO — elementos selecionados lidos como um conjunto.");
            sb.AppendLine($"  Padrão conjunto identificado: {MemoriaFormasStore.DescreverPadrao(d)}.");
            sb.AppendLine($"  O que vale é o PADRÃO normalizado das linhas selecionadas; o tamanho ({d.LadoMaiorMm:F0} × {d.LadoMenorMm:F0} mm) é só referência e não influencia o reconhecimento.");
            if (parede) sb.AppendLine($"  PAREDE ensinada: espessura de referência ≈{d.LadoMenorMm:F0} mm; o comprimento não é fixo. Paredes sem objeto Wall do Revit (DWG explodido/bloco, IFC, vínculo) passam a ser achadas por esse padrão e usadas para posicionar o Joelho LR.");
            sb.AppendLine($"  Memória salva em: {store.Caminho} ({store.Formas.Count} forma(s)). Revise e marque \"Validada\" na aba Formas Aprendidas.");
            return new ResultadoReconhecimentoGeometria(true, sb.ToString().TrimEnd(), 1, 1, 0);
        }

        // ------------------------------------------------------------------------------------------------ janela de revisão

        private sealed record EntradaAnalise(Candidato C, ResultadoMatchForma? M, bool Reconhecida);
        private static readonly object _lockAnalise = new();
        private static Dictionary<string, EntradaAnalise> _ultimaAnalise = new();
        private static List<ParedeSeg> _ultimasParedesGeo = new();
        private const int MaxDeteccoesNaJanela = 100;
        private const string MensagemAnaliseVencida = "A análise não está mais disponível (ela vale só para esta sessão do Revit). Clique em \"Analisar planta\" novamente.";

        /// <summary>
        /// Lê as fontes e compara cada forma com a memória SEM inserir nada. Devolve as detecções (com prévia vetorial normalizada,
        /// motivo e critérios) para a janela de revisão e guarda a análise para "Focar" e "Inserir".
        /// </summary>
        public static AnaliseFormasResultado AnalisarFormas(UIApplication uiApp, string? fonteTag, string? dwgExterno)
        {
            var vazio = Array.Empty<DeteccaoRevisao>();
            AnaliseFormasResultado Erro(string m) => new(false, m, 0, 0, vazio);

            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Erro("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            var fonte = ParseFonte(fonteTag);
            if (fonte == FonteReconhecimento.DwgExterno && (string.IsNullOrWhiteSpace(dwgExterno) || !File.Exists(dwgExterno)))
                return Erro("Fonte DWG externo selecionada, mas o arquivo .dwg não foi informado ou não existe.");
            var store = AbrirMemoria(out string? erroMem);
            if (store == null) return Erro(erroMem!);

            var ctx = new Ctx { Filtro = fonte, Paredes = ColetarParedes(doc), Store = store };
            DefinirEscopo(uidoc, ctx);
            string origemExterna = "";
            try
            {
                if (fonte == FonteReconhecimento.DwgExterno)
                {
                    origemExterna = $"DWG externo '{Path.GetFileName(dwgExterno)}' (importação temporária, desfeita ao final; o foco no Revit usa só as coordenadas)";
                    ColetarDwgExternoTemporario(uidoc, dwgExterno!, ctx);
                }
                else ColetarTudo(doc, ctx);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Erro("Falha ao ler a geometria da fonte: " + ex.Message);
            }

            var sb = new StringBuilder();
            CabecalhoOrigens(sb, ctx, origemExterna);
            lock (_lockAnalise) _ultimasParedesGeo = ctx.ParedesGeo.ToList();
            if (ctx.Cands.Count == 0 && ctx.ParedesCands.Count == 0)
            {
                sb.AppendLine("\nNenhuma forma candidata foi encontrada nas fontes lidas (formas entre 15 mm e 1,5 m).");
                lock (_lockAnalise) _ultimaAnalise = new();
                return new AnaliseFormasResultado(false, sb.ToString().TrimEnd(), 0, 0, vazio);
            }

            var reconhecidos = ReconhecerEExplicar(ctx, store, sb);
            var idsRec = new HashSet<string>(reconhecidos.Select(r => r.C.Id));

            var todasCands = ctx.Cands
                .Select(c => { var m = store.MelhorCandidata(c.Descritor); return new EntradaAnalise(c, m, idsRec.Contains(c.Id)); })
                .ToList();
            // lista limpa: só correspondência FORTE com forma validada (ou ensinada de verdade e ainda por validar); a base inicial e os
            // palpites fracos ficam fora da tela e entram apenas no resumo numérico
            var entradas = todasCands
                .Where(e => e.Reconhecida && e.M != null && (e.M.Forma.Validada || !e.M.Forma.BaseInicial))
                .OrderByDescending(e => e.M!.Forma.Validada).ThenByDescending(e => e.M!.Similaridade).ThenBy(e => int.Parse(e.C.Id))
                .ToList();
            int ocultos = todasCands.Count - entradas.Count;
            if (ocultos > 0)
            {
                var sims = todasCands.Where(e => !entradas.Contains(e)).Select(e => e.M?.Similaridade ?? 0).OrderBy(x => x).ToList();
                sb.AppendLine($"\nResumo numérico: {entradas.Count} sugestão(ões) forte(s) listada(s) na janela; {ocultos} candidato(s) ocultos por correspondência fraca ou só com a base inicial " +
                              $"(melhor similaridade entre eles: {sims[^1]:P0}; mediana {sims[sims.Count / 2]:P0}). Para ensinar um deles, use \"Ensinar por clique\" ou \"Ensinar linhas selecionadas\".");
            }
            if (entradas.Count > MaxDeteccoesNaJanela)
            {
                sb.AppendLine($"A janela mostra as {MaxDeteccoesNaJanela} sugestões mais fortes (de {entradas.Count}).");
                entradas = entradas.Take(MaxDeteccoesNaJanela).ToList();
            }

            var dets = new List<DeteccaoRevisao>();
            foreach (var e in entradas)
            {
                var c = e.C; var m = e.M;
                string sim = m != null ? m.Similaridade.ToString("P0") : "—";
                string titulo = e.Reconhecida ? $"#{c.Id} ✔ {m!.Forma.Nome} ({sim})"
                              : m != null ? $"#{c.Id} ? parece {m.Forma.Nome} ({sim})" : $"#{c.Id} sem forma aprendida";
                string comoLida = c.Agrupado
                    ? $"Lida como UMA unidade agrupada ({c.Detalhe})."
                    : "Desenho EXPLODIDO (linhas/arcos/polilinhas soltos, sem bloco nem grupo): agrupado por proximidade e analisado só pelo padrão geométrico.";
                string detalhe = $"Origem: {c.Origem}.\n{comoLida}\nReferência de tamanho (não influencia): {c.Descritor.LadoMaiorMm:F0} × {c.Descritor.LadoMenorMm:F0} mm.\n" +
                                 (c.ElementoIds.Count > 0 ? $"Elemento(s) do projeto: {c.ElementoIds.Count} (selecionável no Revit)."
                                                          : "Sem elemento individual selecionável (DWG, vínculo ou linhas soltas): o Revit será centralizado e ampliado na posição da forma.");
                dets.Add(new DeteccaoRevisao(
                    c.Id, titulo, c.Origem, c.Tratamento, detalhe,
                    m?.Forma.Id ?? "", m?.Forma.Nome ?? "", m?.Similaridade ?? 0, e.Reconhecida, m?.Forma.Validada ?? false,
                    MemoriaFormasStore.ExplicarMotivo(m), MemoriaFormasStore.DescreverPadrao(c.Descritor),
                    c.Descritor.Previa, m?.Forma.Previa ?? new List<PrimitivaNorm>(), m?.Avaliacao?.Itens ?? Array.Empty<ItemSimilaridade>(),
                    c.Centro.X * 0.3048, c.Centro.Y * 0.3048, c.Centro.Z * 0.3048, c.Descritor.DistParedeMm > 0, c.ElementoIds.Count > 0));
            }
            var todasEntradas = entradas.ToDictionary(e => e.C.Id);

            // paredes detectadas por geometria (para ver/validar o padrão "Parede"; nunca recebem joelho)
            var paredesJanela = ctx.ParedesCands.OrderByDescending(c => c.Descritor.LadoMaiorMm).Take(MaxParedesNaJanela).ToList();
            int pk = 0;
            foreach (var c in paredesJanela)
            {
                var m = store.MelhorCandidataParede(c.Descritor);
                bool rec = m != null && m.Similaridade >= MemoriaFormasStore.LimiarParede;
                string id = "P" + (++pk);
                c.Id = id;
                string sim = m != null ? m.Similaridade.ToString("P0") : "—";
                string titulo = $"#{id} ▭ Parede ({sim}) — {c.EspessuraMm:F0} mm × {c.Descritor.LadoMaiorMm / 1000.0:F2} m";
                string detalhe = $"Origem: {c.Origem}.\nPAREDE detectada por GEOMETRIA: par de linhas paralelas (espessura ≈{c.EspessuraMm:F0} mm, trecho de {c.Descritor.LadoMaiorMm / 1000.0:F2} m), sem depender de objeto Wall nem de categoria do Revit.\n" +
                                 "Serve de referência para posicionar o Joelho LR quando não há parede nativa do Revit por perto. Parede não recebe joelho.";
                string motivo = m == null ? "não há padrão \"Parede\" na memória."
                    : $"par de linhas paralelas e alongadas, semelhante ao padrão \"Parede\" ({m.Similaridade.ToString("P0")}; mínimo {MemoriaFormasStore.LimiarParede.ToString("P0")}): " +
                      string.Join(", ", (m.Avaliacao?.Itens ?? Array.Empty<ItemSimilaridade>()).Select(i => $"{i.Nome} {i.Valor.ToString("P0")}")) + ". Comprimento e tamanho absoluto não foram considerados.";
                dets.Add(new DeteccaoRevisao(
                    id, titulo, c.Origem, "parede", detalhe,
                    m?.Forma.Id ?? "", m?.Forma.Nome ?? "", m?.Similaridade ?? 0, rec, m?.Forma.Validada ?? false,
                    motivo, MemoriaFormasStore.DescreverPadrao(c.Descritor),
                    c.Descritor.Previa, m?.Forma.Previa ?? new List<PrimitivaNorm>(), m?.Avaliacao?.Itens ?? Array.Empty<ItemSimilaridade>(),
                    c.Centro.X * 0.3048, c.Centro.Y * 0.3048, c.Centro.Z * 0.3048, false, false));
                todasEntradas[id] = new EntradaAnalise(c, m, rec);
            }
            if (ctx.ParedesCands.Count > paredesJanela.Count)
                sb.AppendLine($"\nA janela mostra as {paredesJanela.Count} paredes detectadas mais longas (de {ctx.ParedesCands.Count}).");
            lock (_lockAnalise) _ultimaAnalise = todasEntradas;

            sb.AppendLine();
            sb.AppendLine("Análise concluída SEM inserir nada. Selecione uma detecção na janela para ver o desenho que o plugin entendeu, \"Focar no Revit\" para localizá-la na planta e use \"Está certo\", \"Ensinar\" ou \"Inserir bocais\".");
            return new AnaliseFormasResultado(true, sb.ToString().TrimEnd(), ctx.Cands.Count, reconhecidos.Count, dets);
        }

        private static EntradaAnalise? ObterEntrada(string id)
        {
            lock (_lockAnalise) return _ultimaAnalise.TryGetValue(id ?? "", out var e) ? e : null;
        }

        /// <summary>Seleciona (quando há elemento do projeto) e enquadra/amplia no Revit a posição da detecção, ativando a vista do DWG se preciso.</summary>
        public static ResultadoReconhecimentoGeometria FocarDeteccao(UIApplication uiApp, string idDeteccao)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            var e = ObterEntrada(idDeteccao);
            if (e == null) return Falha(MensagemAnaliseVencida);
            var c = e.C;
            var sb = new StringBuilder();
            try
            {
                if (c.VistaId != null && doc.GetElement(c.VistaId) is View v && !v.IsTemplate && uidoc.ActiveView.Id != v.Id)
                {
                    try { uidoc.ActiveView = v; sb.AppendLine($"Vista '{v.Name}' ativada (é a vista onde o DWG está)."); } catch { /* mantém a vista atual */ }
                }

                var vivos = c.ElementoIds.Where(id => doc.GetElement(id) != null).ToList();
                if (vivos.Count > 0)
                {
                    uidoc.Selection.SetElementIds(vivos);
                    _selecaoDoFoco = new HashSet<long>(vivos.Select(i => i.Value));
                    sb.AppendLine($"{vivos.Count} elemento(s) da forma selecionado(s) no Revit.");
                }
                else
                {
                    uidoc.Selection.SetElementIds(new List<ElementId>());
                    _selecaoDoFoco = null;
                    sb.AppendLine("Esta forma não tem elemento individual selecionável (DWG, vínculo ou linhas soltas): a vista foi centralizada e ampliada na posição detectada.");
                }

                double dim = Math.Max(c.MaxX - c.MinX, c.MaxY - c.MinY);
                double m = Math.Max(1.0, dim * 1.5);   // margem para mostrar o entorno (paredes próximas)
                double z = c.Centro.Z;
                var p1 = new XYZ(c.MinX - m, c.MinY - m, z);
                var p2 = new XYZ(c.MaxX + m, c.MaxY + m, z);
                bool zoom = false;
                foreach (UIView uv in uidoc.GetOpenUIViews())
                {
                    if (uv.ViewId != uidoc.ActiveView.Id) continue;
                    uv.ZoomAndCenterRectangle(p1, p2);
                    zoom = true;
                }
                sb.AppendLine(zoom
                    ? $"Vista enquadrada em X={c.Centro.X * 0.3048:F2} m, Y={c.Centro.Y * 0.3048:F2} m."
                    : "Não encontrei a janela da vista ativa para ampliar; abra a vista de planta e tente de novo.");
                return new ResultadoReconhecimentoGeometria(true, sb.ToString().TrimEnd(), 1, e.Reconhecida ? 1 : 0, 0);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Não foi possível focar no Revit: " + ex.Message);
            }
        }

        /// <summary>Grava a detecção escolhida na janela como amostra da forma <paramref name="nomeForma"/> (sem precisar clicar no Revit).</summary>
        public static ResultadoReconhecimentoGeometria EnsinarDeteccao(string idDeteccao, string nomeForma, string? tipoForma)
        {
            if (string.IsNullOrWhiteSpace(nomeForma)) return Falha("Informe o nome da forma (ex.: Vaso Sanitario, Chuveiro) antes de ensinar.");
            var e = ObterEntrada(idDeteccao);
            if (e == null) return Falha(MensagemAnaliseVencida);
            var store = AbrirMemoria(out string? erroMem);
            if (store == null) return Falha(erroMem!);
            try
            {
                var c = e.C;
                if (c.EhParede) { nomeForma = MemoriaFormasStore.TipoParede; tipoForma = MemoriaFormasStore.TipoParede; }
                else if (MemoriaFormasStore.EhParede(nomeForma, tipoForma))
                    return Falha("Esta detecção é um bocal/aparelho, não uma parede. Para ensinar \"Parede\", escolha uma detecção \"▭ Parede\" ou use \"Ensinar por clique\"/\"linhas selecionadas\" sobre a parede.");
                var forma = store.Ensinar(nomeForma, tipoForma, c.Descritor, c.Tratamento, c.Origem);
                var sb = new StringBuilder();
                sb.AppendLine($"Forma ensinada a partir da detecção #{c.Id}: \"{forma.Nome}\"{(string.IsNullOrWhiteSpace(forma.Tipo) ? "" : $" [{forma.Tipo}]")} (amostra nº {forma.Amostras}). Status: {MemoriaFormasStore.StatusValidacao(forma)}.");
                sb.AppendLine(c.Agrupado ? $"  Tratamento: AGRUPADO ({c.Detalhe})." : "  ⚠ Tratamento: EXPLODIDO — aprendida pelo PADRÃO GEOMÉTRICO.");
                sb.AppendLine($"  Padrão identificado: {MemoriaFormasStore.DescreverPadrao(c.Descritor)}.");
                sb.AppendLine("  O desenho desta amostra passou a ser a prévia da forma. Refaça \"Analisar planta\" para ver as demais detecções com a memória atualizada.");
                return new ResultadoReconhecimentoGeometria(true, sb.ToString().TrimEnd(), 1, 1, 0);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Não foi possível gravar a memória de formas: " + ex.Message);
            }
        }

        /// <summary>
        /// Insere o Joelho LR da Amanco nas detecções indicadas (sem duplicar no mesmo ponto). Sem ids, insere todas as reconhecidas.
        /// Detecções não reconhecidas só são inseridas quando o usuário as indica explicitamente.
        /// </summary>
        public static ResultadoReconhecimentoGeometria InserirDeteccoes(UIApplication uiApp, IReadOnlyList<string>? ids)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            var joelho = CarregadorBibliotecaFabricante.LocalizarJoelhoLR(doc, "amanco");
            if (joelho == null) return Falha(MensagemSemJoelho);

            List<EntradaAnalise> alvos;
            bool explicito = ids != null && ids.Count > 0;
            lock (_lockAnalise)
            {
                alvos = explicito
                    ? ids!.Select(i => _ultimaAnalise.TryGetValue(i, out var x) ? x : null).Where(x => x != null).Select(x => x!).ToList()
                    : _ultimaAnalise.Values.Where(x => !x.C.EhParede && x.Reconhecida && x.M != null && !EhBaseNaoValidada(x.M.Forma)).ToList();
            }
            int paredesIgnoradas = alvos.Count(a => a.C.EhParede);
            if (paredesIgnoradas > 0) alvos = alvos.Where(a => !a.C.EhParede).ToList();   // parede é referência de posição, nunca recebe joelho
            if (_ultimaAnalise.Count == 0) return Falha(MensagemAnaliseVencida);
            if (alvos.Count == 0 && paredesIgnoradas > 0)
                return Falha("As detecções escolhidas são PAREDES (\"▭ Parede\"): elas servem de referência de posição e não recebem joelho. Escolha detecções de bocal/aparelho.");
            if (alvos.Count == 0)
                return Falha(explicito ? "As detecções escolhidas não existem mais na análise. Clique em \"Analisar planta\" novamente."
                                       : "Nenhuma detecção reconhecida para inserir (formas da base inicial só inserem depois de validadas ou ensinadas com amostra real). Ensine/valide formas ou escolha uma detecção específica.");

            var sb = new StringBuilder();
            sb.AppendLine(explicito
                ? $"Inserção a partir da janela de revisão: {alvos.Count} detecção(ões) escolhida(s) por você."
                : $"Inserção a partir da janela de revisão: todas as {alvos.Count} detecção(ões) reconhecida(s) pela memória.");
            int naoRec = alvos.Count(a => !a.Reconhecida);
            if (naoRec > 0) sb.AppendLine($"  ⚠ {naoRec} não atingiu(ram) a similaridade mínima; foram inseridas por decisão sua.");
            int naoValid = alvos.Count(a => a.Reconhecida && a.M != null && !a.M.Forma.Validada);
            if (naoValid > 0) sb.AppendLine($"  ⚠ {naoValid} vieram de forma(s) ainda não validada(s).");

            if (paredesIgnoradas > 0) sb.AppendLine($"  {paredesIgnoradas} detecção(ões) de PAREDE foram ignoradas na inserção (parede é só referência de posição).");
            var paredes = ColetarParedes(doc);
            List<ParedeSeg> paredesGeo;
            lock (_lockAnalise) paredesGeo = _ultimasParedesGeo.ToList();   // paredes por geometria da última análise
            var ins = InserirJoelhos(doc, joelho, alvos.Select(a => (a.C, a.M?.Forma.Nome ?? "")).ToList(), paredes, paredesGeo, sb);
            return new ResultadoReconhecimentoGeometria(!ins.Abortou && (ins.Inseridos > 0 || ins.JaExistiam > 0), sb.ToString().TrimEnd(), alvos.Count, alvos.Count(a => a.Reconhecida), ins.Inseridos);
        }

        /// <summary>
        /// Entrada para o reconhecimento VISUAL (ONNX): insere o Joelho LR da Amanco nos pontos de aparelho detectados na imagem da planta,
        /// reaproveitando a mesma regra de posição (parede nativa → parede por geometria → centro), a trava anti-duplicidade de 150 mm e a marcação
        /// que o Traçado Automático coleta. <paramref name="pontos"/> em pés, no sistema do projeto; Z ignorado (vale o nível da vista).
        /// </summary>
        public static ResultadoReconhecimentoGeometria InserirBocaisDePontos(Document doc, IReadOnlyList<(string Classe, XYZ Ponto)> pontos, string cabecalho)
        {
            var joelho = CarregadorBibliotecaFabricante.LocalizarJoelhoLR(doc, "amanco");
            if (joelho == null) return Falha(MensagemSemJoelho);
            var nivelVista = (doc.ActiveView as ViewPlan)?.GenLevel;
            var alvos = pontos.Select(p => (C: new Candidato
            {
                Origem = "Imagem da planta (ONNX)", TipoFonte = "ONNX", Agrupado = true, Detalhe = p.Classe,
                Centro = new XYZ(p.Ponto.X, p.Ponto.Y, nivelVista?.Elevation ?? p.Ponto.Z),
                MinX = p.Ponto.X - 0.3, MaxX = p.Ponto.X + 0.3, MinY = p.Ponto.Y - 0.3, MaxY = p.Ponto.Y + 0.3,
                NivelPreferido = nivelVista
            }, Nome: p.Classe)).ToList();
            if (alvos.Count == 0) return Falha("Nenhum aparelho para inserir.");
            var sb = new StringBuilder();
            sb.AppendLine(cabecalho);
            List<ParedeSeg> paredesGeo;
            lock (_lockAnalise) paredesGeo = _ultimasParedesGeo.ToList();
            var ins = InserirJoelhos(doc, joelho, alvos, ColetarParedes(doc), paredesGeo, sb);
            return new ResultadoReconhecimentoGeometria(!ins.Abortou && (ins.Inseridos > 0 || ins.JaExistiam > 0), sb.ToString().TrimEnd(), alvos.Count, alvos.Count, ins.Inseridos);
        }

        // ------------------------------------------------------------------------------------------------ painel de formas aprendidas

        /// <summary>Formas salvas na memória (para a aba "Formas Aprendidas").</summary>
        public static List<FormaAprendida> ListarFormas(out string? erro)
        {
            var store = AbrirMemoria(out erro);
            return store == null ? new List<FormaAprendida>() : store.Formas.OrderBy(f => f.Nome, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static ResultadoReconhecimentoGeometria DefinirValidacaoForma(string id, bool validada)
        {
            var store = AbrirMemoria(out string? erro);
            if (store == null) return Falha(erro!);
            try
            {
                var f = store.DefinirValidacao(id, validada);
                return f == null ? Falha("Forma não encontrada na memória (a lista pode estar desatualizada).")
                                 : new ResultadoReconhecimentoGeometria(true, validada ? $"Forma \"{f.Nome}\" marcada como Validada ✔." : $"Forma \"{f.Nome}\" voltou para \"Aguardando validação\".", 0, 0, 0);
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); return Falha("Não foi possível gravar a memória: " + ex.Message); }
        }

        public static ResultadoReconhecimentoGeometria RemoverForma(string id)
        {
            var store = AbrirMemoria(out string? erro);
            if (store == null) return Falha(erro!);
            try
            {
                string nome = store.Formas.FirstOrDefault(f => f.Id == id)?.Nome ?? "";
                return store.Remover(id) ? new ResultadoReconhecimentoGeometria(true, $"Forma \"{nome}\" removida da memória.", 0, 0, 0)
                                         : Falha("Forma não encontrada na memória (a lista pode estar desatualizada).");
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); return Falha("Não foi possível gravar a memória: " + ex.Message); }
        }

        // ------------------------------------------------------------------------------------------------ memória

        private static MemoriaFormasStore? AbrirMemoria(out string? erro)
        {
            erro = null;
            try
            {
                var store = new MemoriaFormasStore(MemoriaFormasStore.CaminhoPadrao());
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
                store.Carregar(Path.Combine(dir, "MemoriaFormas", "memoria_formas.json"));   // semente opcional distribuída com o add-in
                return store;
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                erro = "Não foi possível abrir a memória de formas: " + ex.Message;
                return null;
            }
        }

        // ------------------------------------------------------------------------------------------------ coleta

        /// <summary>Seleção que o próprio "Focar" colocou no Revit: não conta como escopo do usuário.</summary>
        private static HashSet<long>? _selecaoDoFoco;

        private static FilteredElementCollector Coletor(Document d, Ctx ctx)
        {
            if (ctx.VistaId != null && ctx.Selecionados == null && ReferenceEquals(d, ctx.DocAtivo))
            {
                try { return new FilteredElementCollector(d, ctx.VistaId); } catch { /* vista sem suporte: coletor do projeto */ }
            }
            return new FilteredElementCollector(d);
        }

        /// <summary>
        /// Coleta ImportInstance/RevitLinkInstance no escopo da vista ativa. O coletor filtrado pela vista pode devolver vazio para DWG
        /// importado em MODELO (OwnerViewId inválido), por isso complementa com os do modelo que estão visíveis na vista
        /// (não ocultos e com BoundingBox na região da vista ou no nível da vista). NÃO exige OwnerViewId == vista ativa.
        /// </summary>
        private static List<Element> ColetarDaVista(Document d, Ctx ctx, Type classe)
        {
            var lista = Coletor(d, ctx).OfClass(classe).ToList();
            if (ctx.VistaId == null || ctx.Selecionados != null || !ReferenceEquals(d, ctx.DocAtivo)) return lista;
            var ids = new HashSet<long>(lista.Select(e => e.Id.Value));
            foreach (var el in new FilteredElementCollector(d).OfClass(classe))
            {
                if (ids.Contains(el.Id.Value)) continue;
                if (MotivoForaDaVista(d, ctx, el) == null) { lista.Add(el); ctx.ComplementadosModelo++; }
            }
            return lista;
        }

        /// <summary>Motivo pelo qual um elemento de MODELO não vale na vista ativa; null se vale.</summary>
        private static string? MotivoForaDaVista(Document d, Ctx ctx, Element el)
        {
            if (ctx.VistaId == null || !ReferenceEquals(d, ctx.DocAtivo)) return null;
            if (d.GetElement(ctx.VistaId) is not View v) return null;
            try
            {
                if (el.ViewSpecific && el.OwnerViewId != ElementId.InvalidElementId && el.OwnerViewId != v.Id)
                    return $"exclusivo da vista '{d.GetElement(el.OwnerViewId)?.Name}'";
            }
            catch { }
            try { if (el.IsHidden(v)) return "oculto na vista ativa"; } catch { }
            try
            {
                var cat = el.Category;
                if (cat != null && v.GetCategoryHidden(cat.Id)) return $"categoria '{cat.Name}' oculta na vista (Visibilidade/Gráficos)";
            }
            catch { }
            if (ctx.Caixa is { } c)
            {
                string nivelEl = "-";
                bool mesmoNivel = false;
                try
                {
                    var lv = el.LevelId != ElementId.InvalidElementId ? d.GetElement(el.LevelId) as Level : null;
                    if (lv != null) nivelEl = lv.Name;
                    mesmoNivel = v is ViewPlan vp && lv != null && vp.GenLevel != null && lv.Id == vp.GenLevel.Id;
                }
                catch { }
                bool naRegiao = true;
                try
                {
                    var bb = el.get_BoundingBox(null);
                    if (bb != null)
                        naRegiao = bb.Max.X >= c.X0 && bb.Min.X <= c.X1 && bb.Max.Y >= c.Y0 && bb.Min.Y <= c.Y1;
                }
                catch { }
                if (!naRegiao && !mesmoNivel)
                    return $"fora da região de corte da vista e de nível diferente (elemento: {nivelEl}; vista: {(v as ViewPlan)?.GenLevel?.Name ?? "-"})";
            }
            return null;
        }

        /// <summary>Quando nenhuma fonte foi lida: lista os DWGs e vínculos do projeto e o motivo de cada um ter sido descartado.</summary>
        private static void ListarFontesDescartadas(StringBuilder sb, Ctx ctx)
        {
            var d = ctx.DocAtivo;
            if (d == null) return;
            try
            {
                var linhas = new List<string>();
                foreach (var ii in new FilteredElementCollector(d).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
                {
                    string nome = ii.Category?.Name ?? d.GetElement(ii.GetTypeId())?.Name ?? ii.Name;
                    string motivo;
                    if (ctx.SomenteImportId != null && ii.Id != ctx.SomenteImportId) motivo = "não é o DWG escolhido para análise";
                    else if (!ctx.QuerDwg) motivo = "a fonte escolhida não inclui DWG";
                    else if (ctx.Selecionados != null && !ctx.Selecionados.Contains(ii.Id.Value)) motivo = "não está na seleção atual do Revit";
                    else motivo = MotivoForaDaVista(d, ctx, ii) ?? "está visível na vista, mas não gerou formas utilizáveis (geometria vazia, só ruído ou fora da faixa de tamanho)";
                    linhas.Add($"  • DWG {(ii.IsLinked ? "vinculado" : "importado")} '{nome}': {motivo}");
                }
                foreach (var li in new FilteredElementCollector(d).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    string motivo;
                    Document? ld = null;
                    try { ld = li.GetLinkDocument(); } catch { }
                    if (ld == null) motivo = "vínculo descarregado (sem documento aberto)";
                    else if (ctx.SomenteImportId != null) motivo = "análise restrita a um DWG";
                    else if (!(ctx.QuerIfc || ctx.QuerRevit)) motivo = "a fonte escolhida não inclui vínculos Revit/IFC";
                    else if (ctx.Selecionados != null && !ctx.Selecionados.Contains(li.Id.Value)) motivo = "não está na seleção atual do Revit";
                    else motivo = MotivoForaDaVista(d, ctx, li) ?? "está visível na vista, mas não gerou formas utilizáveis";
                    linhas.Add($"  • Vínculo '{ld?.Title ?? li.Name}': {motivo}");
                }
                if (linhas.Count == 0) sb.AppendLine("  Não há DWGs nem vínculos no projeto.");
                else
                {
                    sb.AppendLine($"  DWGs/vínculos existentes no projeto e o motivo de não terem fornecido formas ({ctx.EscopoDescricao}):");
                    foreach (var l in linhas.Take(30)) sb.AppendLine(l);
                    if (linhas.Count > 30) sb.AppendLine($"  … e mais {linhas.Count - 30} fonte(s).");
                }
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
        }

        /// <summary>
        /// Define o escopo: seleção ativa no Revit (prioridade); sem seleção, só a vista ativa (com a caixa de corte, se ativa).
        /// DWG externo informado e fluxos que usam a seleção para ensinar passam <paramref name="permitirSelecao"/> = false.
        /// </summary>
        private static void DefinirEscopo(UIDocument uidoc, Ctx ctx, bool permitirSelecao = true)
        {
            ctx.DocAtivo = uidoc.Document;
            if (ctx.Filtro == FonteReconhecimento.DwgExterno || ctx.SomenteImportId != null)
            {
                ctx.EscopoDescricao = "arquivo DWG externo informado (sem filtro de vista/seleção)";
                return;
            }
            if (permitirSelecao)
            {
                try
                {
                    var sel = new HashSet<long>(uidoc.Selection.GetElementIds().Select(i => i.Value));
                    bool doFoco = _selecaoDoFoco != null && _selecaoDoFoco.SetEquals(sel);
                    if (sel.Count > 0 && !doFoco)
                    {
                        ctx.Selecionados = sel;
                        ctx.EscopoDescricao = $"{sel.Count} elemento(s) selecionado(s) no Revit (a seleção tem prioridade sobre a vista)";
                        return;
                    }
                }
                catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
            }
            try
            {
                var v = uidoc.ActiveView;
                if (v != null && v.IsValidObject && !v.IsTemplate && (v is ViewPlan || v is ViewSection || v is ViewDrafting || v is View3D))
                {
                    _ = new FilteredElementCollector(uidoc.Document, v.Id);   // lança se a vista não serve de filtro
                    ctx.VistaId = v.Id;
                    ctx.EscopoDescricao = $"vista ativa '{v.Name}'";
                    if (v is ViewPlan && v.CropBoxActive)
                    {
                        var cb = v.CropBox; var tf = cb.Transform;
                        var pts = new[] { tf.OfPoint(cb.Min), tf.OfPoint(cb.Max), tf.OfPoint(new XYZ(cb.Min.X, cb.Max.Y, cb.Min.Z)), tf.OfPoint(new XYZ(cb.Max.X, cb.Min.Y, cb.Min.Z)) };
                        ctx.Caixa = (pts.Min(q => q.X), pts.Min(q => q.Y), pts.Max(q => q.X), pts.Max(q => q.Y));
                        ctx.EscopoDescricao += " (limitada à região de corte da vista)";
                    }
                    return;
                }
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); ctx.VistaId = null; ctx.Caixa = null; }
            ctx.EscopoDescricao = "projeto inteiro (a vista ativa não permite filtrar elementos)";
        }

        private static void ColetarTudo(Document doc, Ctx ctx)
        {
            DetectarParedesGeometricas(doc, ctx);   // antes das formas: a relação com a parede usa nativas + detectadas
            ColetarDocumento(doc, null, null, false, ctx);
            if (ctx.Filtro == FonteReconhecimento.DwgExterno) return;

            foreach (var li in ColetarDaVista(doc, ctx, typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                if (!ctx.Passa(doc, li)) continue;
                Document? ld = null;
                try { ld = li.GetLinkDocument(); } catch { }
                if (ld == null) continue;
                var tf = li.GetTotalTransform();
                string nome = ld.Title;
                bool ifc = false;
                try
                {
                    var lt = doc.GetElement(li.GetTypeId()) as RevitLinkType;
                    string caminho = "";
                    var er = lt?.GetExternalFileReference();
                    if (er != null) caminho = ModelPathUtils.ConvertModelPathToUserVisiblePath(er.GetAbsolutePath());
                    ifc = caminho.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase) || (lt?.Name ?? "").Contains(".ifc", StringComparison.OrdinalIgnoreCase)
                          || nome.Contains(".ifc", StringComparison.OrdinalIgnoreCase);
                }
                catch { }
                ctx.EmVinculo = true;
                try { ColetarDocumento(ld, tf, nome, ifc, ctx); }
                finally { ctx.EmVinculo = false; }
            }
        }

        private static void ColetarDocumento(Document d, Transform? tf, string? vinculo, bool vinculoIfc, Ctx ctx)
        {
            if (ctx.QuerDwg) ColetarDwg(d, tf, vinculo, ctx);
            if (ctx.Filtro != FonteReconhecimento.DwgExterno && (ctx.QuerIfc || ctx.QuerRevit)) ColetarElementos(d, tf, vinculo, vinculoIfc, ctx);
        }

        private static string Sufixo(string? vinculo, bool ifc = false) =>
            vinculo == null ? "no projeto" : $"no vínculo {(ifc ? "IFC" : "Revit")} '{vinculo}'";

        private static void ColetarDwg(Document d, Transform? tf, string? vinculo, Ctx ctx)
        {
            foreach (var ii in ColetarDaVista(d, ctx, typeof(ImportInstance)).Cast<ImportInstance>())
            {
                if (ctx.SomenteImportId != null && (vinculo != null || ii.Id != ctx.SomenteImportId)) continue;
                if (!ctx.Passa(d, ii)) continue;
                string nome = ii.Category?.Name ?? d.GetElement(ii.GetTypeId())?.Name ?? ii.Name;
                string origem = $"DWG {(ii.IsLinked ? "vinculado" : "importado")} '{nome}' ({Sufixo(vinculo)})";
                Level? preferido = null;
                var opt = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
                try
                {
                    if (ii.ViewSpecific && d.GetElement(ii.OwnerViewId) is View v)
                    {
                        opt.View = v;
                        if (tf == null && v is ViewPlan vp) preferido = vp.GenLevel;
                    }
                }
                catch { }

                GeometryElement? ge = null;
                try { ge = ii.get_Geometry(opt); } catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
                if (ge == null) continue;

                ctx.VistaAtual = opt.View?.Id;
                var soltos = new List<Acumulador>();
                foreach (var go in ge)
                {
                    if (go is GeometryInstance topo)   // envoltório do DWG: desce direto ao conteúdo (blocos e curvas soltas)
                        ProcessarGeometria(topo.GetInstanceGeometry(), tf, origem, "DWG", "bloco do DWG", preferido, ctx, soltos, 0);
                    else
                        ProcessarGeometria(new[] { go }, tf, origem, "DWG", "bloco do DWG", preferido, ctx, soltos, 0);
                }
                AgruparSoltos(soltos, origem, preferido, ctx);
                ctx.VistaAtual = null;
            }
        }

        /// <summary>
        /// Percorre a geometria descendo nos blocos: bloco que cabe na faixa 15 mm – 1,5 m vira UMA forma agrupada; bloco maior é
        /// DESMEMBRADO (desce nas geometrias internas). Linhas muito longas (&gt; 2 m) e ruído (&lt; 0,5 mm) são ignorados.
        /// </summary>
        private static void ProcessarGeometria(IEnumerable<GeometryObject> objetos, Transform? tf, string origem, string tipo, string detalheBloco,
                                               Level? nivel, Ctx ctx, List<Acumulador> soltos, int prof)
        {
            foreach (var go in objetos)
            {
                switch (go)
                {
                    case GeometryInstance gi:
                    {
                        var interno = gi.GetInstanceGeometry();
                        var acc = new Acumulador();
                        AcumularGeometria(interno, tf, acc, 0);
                        int cl = ClasseTamanho(acc);
                        if (cl == 0)
                        {
                            var c = CriarCandidato(acc, ctx, origem, tipo, true, detalheBloco, nivel);
                            if (c != null) ctx.Adicionar(c);
                        }
                        else if (cl > 0 && prof < 8)
                        {
                            ctx.BlocosDesmembrados++;
                            ProcessarGeometria(interno, tf, origem, tipo, detalheBloco, nivel, ctx, soltos, prof + 1);
                        }
                        else if (acc.Pts.Count >= 2) ctx.IgnoradosTamanho++;
                        break;
                    }
                    case Solid s when s.Faces.Size > 0:
                    {
                        var acc = new Acumulador();
                        foreach (Edge e in s.Edges) acc.AddCurva(e.AsCurve(), tf, soHorizontaisLinha: true);
                        int cl = ClasseTamanho(acc);
                        if (cl == 0)
                        {
                            var c = CriarCandidato(acc, ctx, origem, tipo, true, "sólido interno", nivel);
                            if (c != null) ctx.Adicionar(c);
                        }
                        else if (acc.Pts.Count >= 2) ctx.IgnoradosTamanho++;
                        break;
                    }
                    case Curve cv:
                    {
                        if (CurvaUtil(cv.ApproximateLength, ctx)) { var a = new Acumulador(); a.AddCurva(cv, tf); soltos.Add(a); }
                        break;
                    }
                    case PolyLine pl:
                    {
                        var pts = pl.GetCoordinates();
                        double comp = 0;
                        for (int i = 1; i < pts.Count; i++) comp += pts[i].DistanceTo(pts[i - 1]);
                        if (CurvaUtil(comp, ctx)) { var a = new Acumulador(); a.AddPoli(pl, tf); soltos.Add(a); }
                        break;
                    }
                }
            }
        }

        private static bool CurvaUtil(double comprimentoPes, Ctx ctx)
        {
            double mm = comprimentoPes * MmPorPe;
            if (mm > LinhaLongaMm) { ctx.LinhasLongasIgnoradas++; return false; }
            if (mm < RuidoMm) { ctx.RuidoIgnorado++; return false; }
            return true;
        }

        /// <summary>-1 = pequena demais (&lt; 15 mm), 0 = dentro da faixa, 1 = grande demais (&gt; 1,5 m) ou sem pontos suficientes → 0 não se aplica.</summary>
        private static int ClasseTamanho(Acumulador a)
        {
            if (a.Pts.Count < 2) return -1;
            var (maior, _, _, _) = CaixaOrientada(a.Pts);
            double mm = maior * MmPorPe;
            return mm < MinFormaMm ? -1 : mm > MaxFormaMm ? 1 : 0;
        }

        /// <summary>
        /// Agrupa as curvas soltas (DWG explodido) em subconjuntos COMPACTOS por proximidade (grade de 100 mm + união). Um grupo grande
        /// demais (ex.: a planta inteira ligada por pequenos traços) é reagrupado com tolerância cada vez menor (50, 25, 12 mm).
        /// </summary>
        private static void AgruparSoltos(List<Acumulador> itens, string origem, Level? nivel, Ctx ctx)
        {
            foreach (var g in Clusterizar(itens, ToleranciaAgrupamentoPes, ctx, 0))
            {
                var c = CriarCandidato(g, ctx, origem, "DWG", false, "linhas/arcos/polilinhas soltos", nivel);
                if (c != null) ctx.Adicionar(c);
            }
        }

        private static List<Acumulador> Clusterizar(List<Acumulador> itens, double tol, Ctx ctx, int prof)
        {
            var resultado = new List<Acumulador>();
            int n = itens.Count;
            if (n == 0) return resultado;
            var pai = Enumerable.Range(0, n).ToArray();
            int Raiz(int x) { while (pai[x] != x) { pai[x] = pai[pai[x]]; x = pai[x]; } return x; }
            void Une(int a, int b) { a = Raiz(a); b = Raiz(b); if (a != b) pai[a] = b; }

            var grade = new Dictionary<(int, int), int>();
            var longos = new bool[n];
            for (int i = 0; i < n; i++)
            {
                var p = itens[i].Pts;
                if (p.Count == 0) continue;
                double x0 = p.Min(q => q.X) - tol / 2, x1 = p.Max(q => q.X) + tol / 2;
                double y0 = p.Min(q => q.Y) - tol / 2, y1 = p.Max(q => q.Y) + tol / 2;
                if ((x1 - x0) * MmPorPe > MaxFormaMm || (y1 - y0) * MmPorPe > MaxFormaMm) { longos[i] = true; continue; }   // paredes/eixos longos
                for (int cx = (int)Math.Floor(x0 / tol); cx <= (int)Math.Floor(x1 / tol); cx++)
                    for (int cy = (int)Math.Floor(y0 / tol); cy <= (int)Math.Floor(y1 / tol); cy++)
                    {
                        if (grade.TryGetValue((cx, cy), out int outro)) Une(i, outro); else grade[(cx, cy)] = i;
                    }
            }

            var porRaiz = new Dictionary<int, List<Acumulador>>();
            for (int i = 0; i < n; i++)
            {
                if (longos[i]) { if (prof == 0) ctx.LinhasLongasIgnoradas++; continue; }
                if (itens[i].Pts.Count == 0) continue;
                int r = Raiz(i);
                if (!porRaiz.TryGetValue(r, out var lista)) porRaiz[r] = lista = new List<Acumulador>();
                lista.Add(itens[i]);
            }

            foreach (var lista in porRaiz.Values)
            {
                var m = new Acumulador();
                foreach (var it in lista) m.Merge(it);
                if (ClasseTamanho(m) > 0 && lista.Count > 1 && tol > 12.0 / MmPorPe && prof < 5)
                    resultado.AddRange(Clusterizar(lista, tol / 2, ctx, prof + 1));
                else
                    resultado.Add(m);   // CriarCandidato descarta (e conta) o que ficou fora da faixa
            }
            return resultado;
        }

        private static void ColetarElementos(Document d, Transform? tf, string? vinculo, bool vinculoIfc, Ctx ctx)
        {
            var cats = new List<BuiltInCategory> { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_GenericModel };
            var elementos = Coletor(d, ctx).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(cats)).ToList();
            elementos.AddRange(Coletor(d, ctx).OfClass(typeof(DirectShape)));
            if (ctx.Selecionados != null) elementos = elementos.Where(e => ctx.Passa(d, e)).ToList();
            var vistos = new HashSet<long>();
            int lidos = 0;

            foreach (var el in elementos)
            {
                if (!vistos.Add(el.Id.Value)) continue;
                bool ifc = vinculoIfc || el is DirectShape || el.LookupParameter("IfcGUID") != null
                           || (el.Category?.Name ?? "").StartsWith("IFC", StringComparison.OrdinalIgnoreCase);
                if (ifc ? !ctx.QuerIfc : !ctx.QuerRevit) continue;
                if (++lidos > MaxElementosPorDocumento) { ctx.AtingiuLimite = true; break; }

                GeometryElement? ge = null;
                try { ge = el.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false }); } catch { }
                if (ge == null) continue;

                var acc = new Acumulador();
                AcumularGeometria(ge, tf, acc, 0);
                ctx.ElementosAtuais = vinculo == null ? new List<ElementId> { el.Id } : new List<ElementId>();
                string detalhe = el.GroupId != ElementId.InvalidElementId ? "elemento de grupo do Revit"
                    : el is FamilyInstance ? "família do Revit" : el is DirectShape ? "forma direta (DirectShape)" : "elemento";
                string origem = ifc
                    ? $"Elementos IFC ({Sufixo(vinculo, vinculoIfc)})"
                    : $"Elementos Revit ({Sufixo(vinculo)})";
                string tipo = ifc ? "IFC" : "Revit";
                int cl = ClasseTamanho(acc);
                if (cl == 0)
                {
                    var c = CriarCandidato(acc, ctx, origem, tipo, true, detalhe, null);
                    if (c != null) ctx.Adicionar(c);
                }
                else if (cl > 0)
                {
                    // elemento grande (ex.: conjunto/bloco IFC inteiro): desce nas geometrias internas em vez de tratá-lo como uma peça
                    ctx.BlocosDesmembrados++;
                    var soltos = new List<Acumulador>();
                    ProcessarGeometria(ge, tf, origem, tipo, detalhe, null, ctx, soltos, 0);
                    AgruparSoltos(soltos, origem, null, ctx);
                }
                else if (acc.Pts.Count >= 2) ctx.IgnoradosTamanho++;
                ctx.ElementosAtuais = new List<ElementId>();
            }
        }

        private static void AcumularGeometria(GeometryElement ge, Transform? tf, Acumulador acc, int prof)
        {
            foreach (var go in ge)
            {
                switch (go)
                {
                    case Curve c: acc.AddCurva(c, tf); break;
                    case PolyLine pl: acc.AddPoli(pl, tf); break;
                    case GeometryInstance gi when prof < 6: AcumularGeometria(gi.GetInstanceGeometry(), tf, acc, prof + 1); break;
                    case Solid s when s.Faces.Size > 0:
                        foreach (Edge e in s.Edges) acc.AddCurva(e.AsCurve(), tf, soHorizontaisLinha: true);
                        break;
                }
            }
        }

        // ------------------------------------------------------------------------------------------------ DWG externo

        private static View? EscolherVistaImportacao(UIDocument uidoc)
        {
            var doc = uidoc.Document;
            if (uidoc.ActiveView is ViewPlan vp && !vp.IsTemplate) return vp;
            return new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
        }

        private static ElementId ImportarDwg(Document doc, string caminho, View vista, bool persistir)
        {
            var opts = new DWGImportOptions
            {
                ColorMode = ImportColorMode.Preserved,
                Placement = ImportPlacement.Origin,
                ThisViewOnly = true,
                Unit = ImportUnit.Default
            };
            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Importar DWG externo");
            tx.Start();
            if (!doc.Import(caminho, opts, vista, out ElementId id) || id == ElementId.InvalidElementId)
            {
                tx.RollBack();
                throw new InvalidOperationException("O Revit não conseguiu importar o DWG externo.");
            }
            if (persistir) tx.ConfirmarOuFalhar(); else tx.RollBack();
            return id;
        }

        /// <summary>Importa o DWG, lê a geometria e desfaz a importação (RollBack): o projeto não é alterado.</summary>
        private static void ColetarDwgExternoTemporario(UIDocument uidoc, string caminho, Ctx ctx)
        {
            var doc = uidoc.Document;
            var vista = EscolherVistaImportacao(uidoc) ?? throw new InvalidOperationException("Para ler o DWG externo é preciso uma vista de planta no projeto.");
            var opts = new DWGImportOptions
            {
                ColorMode = ImportColorMode.Preserved,
                Placement = ImportPlacement.Origin,
                ThisViewOnly = true,
                Unit = ImportUnit.Default
            };
            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Leitura temporária de DWG externo");
            tx.Start();
            try
            {
                if (!doc.Import(caminho, opts, vista, out ElementId id) || id == ElementId.InvalidElementId)
                    throw new InvalidOperationException("O Revit não conseguiu importar o DWG externo.");
                ctx.SomenteImportId = id;
                DetectarParedesGeometricas(doc, ctx);
                ColetarDwg(doc, null, null, ctx);
            }
            finally
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            }
        }

        // ------------------------------------------------------------------------------------------------ descritor / geometria 2D

        /// <param name="parede">Parede (par de linhas paralelas): aceita comprimento até 60 m, refina o ângulo da caixa e não calcula relação com parede.</param>
        /// <param name="descartarRuido">Descarta fragmentos triviais (≤ 2 segmentos retos, sem arcos/círculos, sem fechamento). Desligado quando o usuário aponta a forma.</param>
        private static Candidato? CriarCandidato(Acumulador a, Ctx ctx, string origem, string tipo, bool agrupado, string detalhe, Level? nivel, bool parede = false, bool descartarRuido = true)
        {
            if (a.Pts.Count < 2) return null;
            if (!parede && descartarRuido && a.Linhas <= 2 && a.Arcos == 0 && a.Circulos == 0) { ctx.RuidoDescartado++; return null; }
            if (a.Truncado) ctx.Truncados++;
            var (maior, menor, cx, cy, angMaior) = CaixaOrientadaAng(a.Pts, parede);
            double maiorMm = maior * MmPorPe, menorMm = menor * MmPorPe;
            if (maiorMm < MinFormaMm || maiorMm > (parede ? ParedeMaxCompMm : MaxFormaMm)) { ctx.IgnoradosTamanho++; return null; }

            double z = a.Pts.Average(p => p.Z);
            var centro = new XYZ(cx, cy, z);
            double aspecto = menor > 1e-9 ? maior / menor : 1.0;

            // relação com a parede mais próxima
            double dParedeMm = 0, angParede = -1;
            if (!parede && ctx.Paredes.Count + ctx.ParedesGeo.Count > 0)
            {
                double dMin = double.MaxValue; ParedeSeg mais = default;
                foreach (var w in ctx.Paredes.Concat(ctx.ParedesGeo))   // nativas + detectadas por geometria
                {
                    double d = DistPontoSegmento(cx, cy, w, out _, out _);
                    if (d < dMin) { dMin = d; mais = w; }
                }
                if (dMin <= ParedeMaxPes)
                {
                    dParedeMm = dMin * MmPorPe;
                    double wa = Math.Atan2(mais.Y1 - mais.Y0, mais.X1 - mais.X0);
                    double dif = Math.Abs((angMaior - wa) % Math.PI);
                    if (dif > Math.PI / 2) dif = Math.PI - dif;
                    angParede = dif * 180.0 / Math.PI;
                    if (aspecto < 1.2) angParede = 2 * Math.Min(angParede, 90 - angParede);   // eixo maior ambíguo em formas quase quadradas
                }
            }

            var desc = new DescritorGeometrico
            {
                LadoMaiorMm = maiorMm, LadoMenorMm = menorMm, Linhas = a.Linhas, Arcos = a.Arcos, Circulos = a.Circulos,
                DistParedeMm = dParedeMm,
                DistParedeRel = dParedeMm > 0 ? dParedeMm / maiorMm : -1,
                AnguloParedeGraus = angParede,
                RazaoCirculoMaior = a.Diam.Count > 0 ? a.Diam.Max() / maior : -1
            };

            // padrão normalizado: posição relativa ao centro e à meia-diagonal da própria caixa (independe de escala e posição)
            double R = Math.Sqrt(maior * maior + menor * menor) / 2.0; if (R < 1e-9) R = 1.0;
            var rad = new double[DescritorGeometrico.BinsRadial];
            double wTot = 0, sL = 0, wL = 0, sC = 0, wC = 0;
            foreach (var m in a.Massa)
            {
                double r = Math.Min(1.0, Math.Sqrt((m.X - cx) * (m.X - cx) + (m.Y - cy) * (m.Y - cy)) / R);
                rad[Math.Min(rad.Length - 1, (int)(r * rad.Length))] += m.W; wTot += m.W;
                if (m.Curva) { sC += r * m.W; wC += m.W; } else { sL += r * m.W; wL += m.W; }
            }
            if (wTot > 0) for (int i = 0; i < rad.Length; i++) rad[i] /= wTot;
            desc.PerfilRadial = rad;
            desc.FracCurvas = wTot > 0 ? wC / wTot : -1;
            desc.RaioMedioLinhas = wL > 0 ? sL / wL : -1;
            desc.RaioMedioCurvas = wC > 0 ? sC / wC : -1;

            // direção das linhas relativa ao maior eixo: paralelas / perpendiculares / diagonais
            var dir = new double[3]; double wd = 0;
            foreach (var (pa, pb) in a.Segs)
            {
                double dx = pb.X - pa.X, dy = pb.Y - pa.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9) continue;
                double phi = Math.Abs((Math.Atan2(dy, dx) - angMaior) % Math.PI);
                if (phi > Math.PI / 2) phi = Math.PI - phi;
                dir[phi < Math.PI / 8 ? 0 : phi > 3 * Math.PI / 8 ? 1 : 2] += len; wd += len;
            }
            if (wd > 0) for (int i = 0; i < 3; i++) dir[i] /= wd;
            if (aspecto < 1.2) { double o = (dir[0] + dir[1]) / 2.0; dir[0] = o; dir[1] = o; }   // formas quase quadradas: eixo maior ambíguo
            desc.PerfilDirecao = dir;
            desc.Previa = MontarPrevia(a, cx, cy, angMaior, R);

            return new Candidato
            {
                ElementoIds = ctx.ElementosAtuais.ToList(), VistaId = ctx.VistaAtual,
                Origem = origem, TipoFonte = tipo, Agrupado = agrupado, Detalhe = detalhe, Centro = centro, NivelPreferido = nivel,
                MinX = a.Pts.Min(p => p.X), MaxX = a.Pts.Max(p => p.X), MinY = a.Pts.Min(p => p.Y), MaxY = a.Pts.Max(p => p.Y),
                Descritor = desc
            };
        }

        /// <summary>
        /// Desenho vetorial normalizado da forma (centro na caixa orientada, maior eixo em X, unidade = meia-diagonal) para a prévia
        /// da janela de revisão. Limitado a ~300 primitivas (círculos sempre mantidos).
        /// </summary>
        private static List<PrimitivaNorm> MontarPrevia(Acumulador a, double cx, double cy, double angMaior, double R)
        {
            double ca = Math.Cos(angMaior), sa = Math.Sin(angMaior);
            (double X, double Y) N(double x, double y)
            {
                double dx = x - cx, dy = y - cy;
                return (Math.Round((dx * ca + dy * sa) / R, 4), Math.Round((-dx * sa + dy * ca) / R, 4));
            }
            var lista = new List<PrimitivaNorm>();
            foreach (var (t, v) in a.Prims)
            {
                if (t == 'L') { var p = N(v[0], v[1]); var q = N(v[2], v[3]); lista.Add(PrimitivaNorm.Linha(p.X, p.Y, q.X, q.Y)); }
                else if (t == 'C') { var p = N(v[0], v[1]); lista.Add(PrimitivaNorm.Circulo(p.X, p.Y, Math.Round(v[2] / R, 4))); }
                else
                {
                    var pts = new List<(double X, double Y)>();
                    for (int i = 0; i + 1 < v.Length; i += 2) pts.Add(N(v[i], v[i + 1]));
                    lista.Add(PrimitivaNorm.Arco(pts));
                }
            }
            if (lista.Count > 300)
            {
                int k = lista.Count / 300 + 1;
                lista = lista.Where((p, i) => p.T == "C" || i % k == 0).ToList();
            }
            return lista;
        }

        private static (double Maior, double Menor, double Cx, double Cy) CaixaOrientada(List<XYZ> pts)
        {
            var (maior, menor, cx, cy, _) = CaixaOrientadaAng(pts);
            return (maior, menor, cx, cy);
        }

        /// <summary>Retângulo orientado de área mínima (passo 5°) no plano XY: lados (pés), centro e ângulo (rad) do maior eixo.</summary>
        /// <param name="refinar">Refina o ângulo (±5°, passo 0,25°) — usado em paredes, em que 5° de erro inflaria a espessura.</param>
        private static (double Maior, double Menor, double Cx, double Cy, double AngMaior) CaixaOrientadaAng(List<XYZ> pts, bool refinar = false)
        {
            var amostra = pts;
            if (pts.Count > 600) { int k = pts.Count / 600 + 1; amostra = pts.Where((_, i) => i % k == 0).ToList(); }

            double melhorArea = double.MaxValue, w = 0, h = 0, cx = 0, cy = 0, angBest = 0;
            void Testa(double ang)
            {
                double c = Math.Cos(ang), s = Math.Sin(ang);
                double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
                foreach (var p in amostra)
                {
                    double u = p.X * c + p.Y * s, v = -p.X * s + p.Y * c;
                    if (u < u0) u0 = u; if (u > u1) u1 = u;
                    if (v < v0) v0 = v; if (v > v1) v1 = v;
                }
                double area = (u1 - u0) * (v1 - v0);
                if (area < melhorArea - 1e-12)
                {
                    melhorArea = area; w = u1 - u0; h = v1 - v0; angBest = ang;
                    double uc = (u0 + u1) / 2, vc = (v0 + v1) / 2;
                    cx = uc * c - vc * s; cy = uc * s + vc * c;
                }
            }
            for (int deg = 0; deg < 90; deg += 5) Testa(deg * Math.PI / 180.0);
            if (refinar)
            {
                double a0 = angBest;
                for (double dg = -5.0; dg <= 5.0001; dg += 0.25) Testa(a0 + dg * Math.PI / 180.0);
            }
            double angMaior = w >= h ? angBest : angBest + Math.PI / 2;
            return (Math.Max(w, h), Math.Min(w, h), cx, cy, angMaior);
        }

        private static double DistPontoSegmento(double px, double py, ParedeSeg w, out double qx, out double qy)
        {
            double dx = w.X1 - w.X0, dy = w.Y1 - w.Y0, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((px - w.X0) * dx + (py - w.Y0) * dy) / l2));
            qx = w.X0 + t * dx; qy = w.Y0 + t * dy;
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }

        private static double DistanciaAoRetangulo(Candidato c, XYZ p)
        {
            double dx = Math.Max(Math.Max(c.MinX - p.X, 0), p.X - c.MaxX);
            double dy = Math.Max(Math.Max(c.MinY - p.Y, 0), p.Y - c.MaxY);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // ------------------------------------------------------------------------------------------------ paredes por geometria

        private static bool NomeIndicaParede(Element el)
        {
            static bool T(string? t) => !string.IsNullOrEmpty(t) &&
                (t.Contains("wall", StringComparison.OrdinalIgnoreCase) || t.Contains("parede", StringComparison.OrdinalIgnoreCase) || t.Contains("muro", StringComparison.OrdinalIgnoreCase));
            string nome = "";
            try { nome = el.Name; } catch { }
            return T(el.Category?.Name) || T(nome);
        }

        /// <summary>Segmentos retos horizontais (≥ 400 mm) de uma geometria, já no sistema do projeto; desce em blocos e usa bordas horizontais de sólidos.</summary>
        private static void SegmentosDe(IEnumerable<GeometryObject> objs, Transform? tf, string origem, ElementId? vista, List<SegFonte> dest, int prof)
        {
            double minPes = (ParedeMinCompMm / 2.0) / MmPorPe;
            void Add(XYZ a, XYZ b)
            {
                if (dest.Count >= MaxSegmentosParede) return;
                if (tf != null) { a = tf.OfPoint(a); b = tf.OfPoint(b); }
                if (Math.Abs(a.Z - b.Z) > 0.05) return;   // planta: só segmentos horizontais
                double dx = b.X - a.X, dy = b.Y - a.Y;
                if (dx * dx + dy * dy < minPes * minPes) return;
                dest.Add(new SegFonte { A = a, B = b, Origem = origem, Vista = vista });
            }
            foreach (var go in objs)
            {
                switch (go)
                {
                    case Line ln: Add(ln.GetEndPoint(0), ln.GetEndPoint(1)); break;
                    case PolyLine pl:
                    {
                        var pts = pl.GetCoordinates();
                        for (int i = 1; i < pts.Count; i++) Add(pts[i - 1], pts[i]);
                        break;
                    }
                    case GeometryInstance gi when prof < 8: SegmentosDe(gi.GetInstanceGeometry(), tf, origem, vista, dest, prof + 1); break;
                    case Solid sd when sd.Faces.Size > 0:
                        foreach (Edge e in sd.Edges) if (e.AsCurve() is Line le) Add(le.GetEndPoint(0), le.GetEndPoint(1));
                        break;
                }
            }
        }

        /// <summary>
        /// Lê os segmentos retos que podem formar paredes: DWG importado/vinculado (inclusive explodido, bloco e vínculo Revit) e, se a fonte
        /// permitir, elementos IFC/DirectShape/genéricos cujo nome ou categoria indica parede. Não depende de objeto Wall.
        /// </summary>
        private static List<SegFonte> ColetarSegmentosLongos(Document doc, Ctx ctx)
        {
            var lista = new List<SegFonte>();
            void Doc(Document d, Transform? tf, string? vinculo)
            {
                if (ctx.QuerDwg)
                {
                    foreach (var ii in ColetarDaVista(d, ctx, typeof(ImportInstance)).Cast<ImportInstance>())
                    {
                        if (ctx.SomenteImportId != null && (vinculo != null || ii.Id != ctx.SomenteImportId)) continue;
                        if (!ctx.Passa(d, ii)) continue;
                        string nome = ii.Category?.Name ?? d.GetElement(ii.GetTypeId())?.Name ?? ii.Name;
                        string origem = $"DWG {(ii.IsLinked ? "vinculado" : "importado")} '{nome}' ({Sufixo(vinculo)})";
                        var opt = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
                        ElementId? vista = null;
                        try { if (ii.ViewSpecific && d.GetElement(ii.OwnerViewId) is View v) { opt.View = v; vista = v.Id; } } catch { }
                        GeometryElement? ge = null;
                        try { ge = ii.get_Geometry(opt); } catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
                        if (ge != null) SegmentosDe(ge, tf, origem, vista, lista, 0);
                    }
                }
                if (ctx.Filtro != FonteReconhecimento.DwgExterno && (ctx.QuerIfc || ctx.QuerRevit))
                {
                    var elementos = Coletor(d, ctx).OfClass(typeof(DirectShape)).ToList();
                    elementos.AddRange(Coletor(d, ctx).OfCategory(BuiltInCategory.OST_GenericModel).WhereElementIsNotElementType());
                    if (ctx.Selecionados != null) elementos = elementos.Where(e => ctx.Passa(d, e)).ToList();
                    var vistos = new HashSet<long>();
                    int lidos = 0;
                    foreach (var el in elementos)
                    {
                        if (!vistos.Add(el.Id.Value) || !NomeIndicaParede(el)) continue;
                        if (++lidos > MaxElementosPorDocumento) break;
                        GeometryElement? ge = null;
                        try { ge = el.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false }); } catch { }
                        if (ge == null) continue;
                        string origem = $"Elementos de parede IFC/DirectShape ({Sufixo(vinculo)})";
                        SegmentosDe(ge, tf, origem, null, lista, 0);
                    }
                }
            }
            Doc(doc, null, null);
            if (ctx.SomenteImportId == null && ctx.Filtro != FonteReconhecimento.DwgExterno)
            {
                foreach (var li in ColetarDaVista(doc, ctx, typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    if (!ctx.Passa(doc, li)) continue;
                    Document? ld = null;
                    try { ld = li.GetLinkDocument(); } catch { }
                    if (ld == null) continue;
                    ctx.EmVinculo = true;
                    try { Doc(ld, li.GetTotalTransform(), ld.Title); }
                    finally { ctx.EmVinculo = false; }
                }
            }
            return lista;
        }

        /// <summary>
        /// Dois segmentos formam uma parede se forem paralelos (±1,5°), com espessura dentro da faixa e trecho comum de pelo menos
        /// max(0,8 m; 5× a espessura). Nenhum comprimento fixo: qualquer parede alongada serve.
        /// </summary>
        private static ParParede? TentarPar(SegFonte sa, SegFonte sb, double espMinPes, double espMaxPes)
        {
            var (a, b) = sa.Comp >= sb.Comp ? (sa, sb) : (sb, sa);
            double la = a.Comp, lb = b.Comp;
            if (la < 1e-9 || lb < 1e-9) return null;
            double ux = (a.B.X - a.A.X) / la, uy = (a.B.Y - a.A.Y) / la;
            double bx = b.B.X - b.A.X, by = b.B.Y - b.A.Y;
            if (Math.Abs(ux * by - uy * bx) / lb > Math.Sin(ParedeAngTolGraus * Math.PI / 180.0)) return null;
            XYZ b0 = b.A, b1 = b.B;
            if (ux * bx + uy * by < 0) { b0 = b.B; b1 = b.A; }
            double nx = -uy, ny = ux;
            double pb0 = (b0.X - a.A.X) * ux + (b0.Y - a.A.Y) * uy, pb1 = (b1.X - a.A.X) * ux + (b1.Y - a.A.Y) * uy;
            double d0 = (b0.X - a.A.X) * nx + (b0.Y - a.A.Y) * ny, d1 = (b1.X - a.A.X) * nx + (b1.Y - a.A.Y) * ny;
            double o0 = Math.Max(0, pb0), o1 = Math.Min(la, pb1), ov = o1 - o0;
            if (ov <= 0) return null;
            double Dist(double pos) => pb1 - pb0 > 1e-9 ? d0 + (d1 - d0) * (pos - pb0) / (pb1 - pb0) : d0;
            double e0 = Dist(o0), e1 = Dist(o1);
            if (e0 * e1 <= 0) return null;   // as linhas se cruzam
            double esp = (Math.Abs(e0) + Math.Abs(e1)) / 2.0;
            if (esp < espMinPes || esp > espMaxPes) return null;
            if (Math.Abs(Math.Abs(e0) - Math.Abs(e1)) > 0.25 * esp) return null;
            if (ov < Math.Max(ParedeMinCompMm / MmPorPe, 5.0 * esp)) return null;

            double z = a.A.Z;
            XYZ Pa(double pos) => new XYZ(a.A.X + ux * pos, a.A.Y + uy * pos, z);
            XYZ Pb(double pos) { var q = Pa(pos); double e = Dist(pos); return new XYZ(q.X + nx * e, q.Y + ny * e, z); }
            XYZ A0 = Pa(o0), A1 = Pa(o1), B0 = Pb(o0), B1 = Pb(o1);
            var eixo = new ParedeSeg((A0.X + B0.X) / 2, (A0.Y + B0.Y) / 2, (A1.X + B1.X) / 2, (A1.Y + B1.Y) / 2);
            return new ParParede(eixo, A0, A1, B0, B1, esp, ov, a.Origem, a.Vista);
        }

        /// <summary>Busca pares de linhas paralelas por grade espacial (células de 2 m), sem comparar todos contra todos.</summary>
        private static List<ParParede> AcharParesParalelos(List<SegFonte> segs, double espMinPes, double espMaxPes, Ctx ctx)
        {
            var res = new List<ParParede>();
            int n = segs.Count;
            if (n < 2) return res;
            double cell = 2000.0 / MmPorPe, margem = espMaxPes + 400.0 / MmPorPe, passo = 750.0 / MmPorPe;
            var grade = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < n; i++)
            {
                var sg = segs[i];
                int k = Math.Max(1, (int)Math.Ceiling(sg.Comp / passo));
                var celulas = new HashSet<(int, int)>();
                for (int j = 0; j <= k; j++)
                {
                    double t = (double)j / k, x = sg.A.X + (sg.B.X - sg.A.X) * t, y = sg.A.Y + (sg.B.Y - sg.A.Y) * t;
                    int cx1 = (int)Math.Floor((x + margem) / cell), cy1 = (int)Math.Floor((y + margem) / cell);
                    for (int cx = (int)Math.Floor((x - margem) / cell); cx <= cx1; cx++)
                        for (int cy = (int)Math.Floor((y - margem) / cell); cy <= cy1; cy++) celulas.Add((cx, cy));
                }
                foreach (var ce in celulas)
                {
                    if (!grade.TryGetValue(ce, out var l)) grade[ce] = l = new List<int>();
                    if (l.Count < 400) l.Add(i);
                }
            }
            var vistos = new HashSet<long>();
            long avaliados = 0;
            foreach (var l in grade.Values)
            {
                for (int x = 0; x < l.Count && !ctx.ParedeLimite; x++)
                    for (int y = x + 1; y < l.Count; y++)
                    {
                        int i = l[x], j = l[y];
                        if (i > j) (i, j) = (j, i);
                        if (!vistos.Add((long)i * n + j)) continue;
                        if (++avaliados > 3_000_000) { ctx.ParedeLimite = true; break; }
                        var p = TentarPar(segs[i], segs[j], espMinPes, espMaxPes);
                        if (p != null) res.Add(p);
                    }
                if (ctx.ParedeLimite) break;
            }
            return res;
        }

        /// <summary>Remove pares redundantes (mesmo eixo: linhas triplas, faces repetidas, topo/base de sólidos), mantendo os mais longos.</summary>
        private static List<ParParede> DeduplicarPares(List<ParParede> pares)
        {
            var ord = pares.OrderByDescending(p => p.CompPes).Take(20000).ToList();
            var mantidos = new List<ParParede>();
            foreach (var p in ord)
            {
                double px = p.Eixo.X1 - p.Eixo.X0, py = p.Eixo.Y1 - p.Eixo.Y0, lp = Math.Sqrt(px * px + py * py);
                if (lp < 1e-9) continue;
                bool dup = false;
                foreach (var k in mantidos)
                {
                    double kx = k.Eixo.X1 - k.Eixo.X0, ky = k.Eixo.Y1 - k.Eixo.Y0, lk = Math.Sqrt(kx * kx + ky * ky);
                    if (Math.Abs(px * ky - py * kx) / (lp * lk) > 0.06) continue;
                    double mx = (p.Eixo.X0 + p.Eixo.X1) / 2, my = (p.Eixo.Y0 + p.Eixo.Y1) / 2;
                    double d = Math.Abs((mx - k.Eixo.X0) * ky / lk - (my - k.Eixo.Y0) * kx / lk);
                    if (d > 0.5 * Math.Max(p.EspPes, k.EspPes) + 60.0 / MmPorPe) continue;
                    double a0 = ((p.Eixo.X0 - k.Eixo.X0) * kx + (p.Eixo.Y0 - k.Eixo.Y0) * ky) / lk;
                    double a1 = ((p.Eixo.X1 - k.Eixo.X0) * kx + (p.Eixo.Y1 - k.Eixo.Y0) * ky) / lk;
                    double ov = Math.Min(Math.Max(a0, a1), lk) - Math.Max(Math.Min(a0, a1), 0);
                    if (ov >= 0.6 * lp) { dup = true; break; }
                }
                if (!dup) mantidos.Add(p);
            }
            return mantidos;
        }

        /// <summary>Candidato (descritor, prévia vetorial e eixo) de uma parede formada por um par de linhas paralelas.</summary>
        private static Candidato? CandidatoDePar(ParParede p, Ctx ctx)
        {
            var acc = new Acumulador();
            acc.AddCurva(Line.CreateBound(p.A0, p.A1), null);
            acc.AddCurva(Line.CreateBound(p.B0, p.B1), null);
            var c = CriarCandidato(acc, ctx, p.Origem, "Parede", false, "par de linhas paralelas (parede por geometria)", null, parede: true);
            if (c == null) return null;
            c.EhParede = true; c.Eixo = p.Eixo; c.EspessuraMm = p.EspPes * MmPorPe; c.VistaId = p.Vista;
            return c;
        }

        /// <summary>
        /// Detecta paredes por GEOMETRIA (pares de linhas paralelas e alongadas) em DWG explodido/bloco, IFC e vínculos, sem depender de
        /// objeto Wall nem de categoria. A espessura aceita parte da "Parede" aprendida (com folga) e o par precisa bater com o padrão da memória.
        /// Nunca interrompe a análise de bocais.
        /// </summary>
        private static void DetectarParedesGeometricas(Document doc, Ctx ctx)
        {
            try
            {
                var (minMm, maxMm) = ctx.Store?.FaixaEspessuraParede() ?? (60.0, 450.0);
                ctx.EspMinMm = minMm; ctx.EspMaxMm = maxMm;
                var segs = ColetarSegmentosLongos(doc, ctx);
                if (segs.Count < 2) return;
                var pares = AcharParesParalelos(segs, minMm / MmPorPe, maxMm / MmPorPe, ctx);
                ctx.ParesBrutos = pares.Count;
                if (pares.Count == 0) return;
                foreach (var p in DeduplicarPares(pares).Take(MaxParedesGeo))
                {
                    var c = CandidatoDePar(p, ctx);
                    if (c == null) continue;
                    if (!ctx.NaCaixa(c.Centro.X, c.Centro.Y)) continue;
                    if (ctx.Store != null && ctx.Store.ReconhecerParede(c.Descritor) == null) continue;
                    ctx.ParedesGeo.Add(c.Eixo);
                    ctx.ParedesCands.Add(c);
                }
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica"); }
        }

        /// <summary>
        /// "Ensinar Forma" para "Parede" por clique: acha a linha mais próxima do clique, o par paralelo (a outra face) e grava o padrão
        /// alongado na memória. Funciona com DWG explodido/bloco, IFC e vínculo, sem objeto Wall e sem limite de 1,5 m.
        /// </summary>
        private static ResultadoReconhecimentoGeometria EnsinarParedePorClique(UIDocument uidoc, MemoriaFormasStore store, FonteReconhecimento fonte, string? dwgExterno)
        {
            var doc = uidoc.Document;
            var ctx = new Ctx { Filtro = fonte, Store = store };
            DefinirEscopo(uidoc, ctx, permitirSelecao: false);
            var sb = new StringBuilder();
            string origemExterna = "";
            List<SegFonte> segs;
            try
            {
                if (fonte == FonteReconhecimento.DwgExterno)
                {
                    if (string.IsNullOrWhiteSpace(dwgExterno) || !File.Exists(dwgExterno))
                        return Falha("Fonte DWG externo selecionada, mas o arquivo .dwg não foi informado ou não existe.");
                    var vista = EscolherVistaImportacao(uidoc);
                    if (vista == null) return Falha("Para importar o DWG externo é preciso uma vista de planta no projeto.");
                    ctx.SomenteImportId = ImportarDwg(doc, dwgExterno, vista, persistir: true);
                    ctx.VistaId = null; ctx.Caixa = null; ctx.Selecionados = null;
                    origemExterna = $"DWG externo '{Path.GetFileName(dwgExterno)}' importado na vista '{vista.Name}'";
                    sb.AppendLine($"O DWG externo foi importado na vista '{vista.Name}' para você apontar a parede. Ele permanece no projeto; apague-o se não precisar mais.");
                }
                segs = ColetarSegmentosLongos(doc, ctx);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Falha ao ler a geometria da fonte: " + ex.Message);
            }
            if (segs.Count < 2)
            {
                sb.AppendLine("Nenhuma linha reta longa o bastante (≥ 0,4 m) foi encontrada nas fontes lidas; não há parede para ensinar. Use \"Ensinar linhas selecionadas\" apontando as duas linhas da parede.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), 0, 0, 0);
            }

            XYZ clique;
            try { clique = uidoc.Selection.PickPoint("Clique sobre a PAREDE (entre as duas linhas ou sobre uma delas). ESC cancela."); }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return new ResultadoReconhecimentoGeometria(false, "Ensino cancelado: nenhum ponto foi clicado.", 0, 0, 0);
            }

            SegFonte? alvo = null; double dMin = double.MaxValue;
            foreach (var sg in segs)
            {
                double d = DistPontoSegmento(clique.X, clique.Y, new ParedeSeg(sg.A.X, sg.A.Y, sg.B.X, sg.B.Y), out _, out _);
                if (d < dMin) { dMin = d; alvo = sg; }
            }
            if (alvo == null || dMin > 600.0 / MmPorPe)
            {
                sb.AppendLine($"Nenhuma linha de parede a menos de 0,6 m do ponto clicado (a mais próxima está a {dMin * MmPorPe / 1000.0:F2} m). Clique mais perto da parede.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), segs.Count, 0, 0);
            }

            ParParede? par = null;
            foreach (var sg in segs)
            {
                if (ReferenceEquals(sg, alvo)) continue;
                var p = TentarPar(alvo, sg, 30.0 / MmPorPe, 800.0 / MmPorPe);
                if (p != null && (par == null || p.CompPes > par.CompPes)) par = p;
            }
            if (par == null)
            {
                sb.AppendLine("A linha clicada não tem uma linha paralela (a outra face da parede) a 30–800 mm, com trecho comum de pelo menos 0,8 m. " +
                              "Clique em outra parede ou use \"Ensinar linhas selecionadas\" apontando as duas linhas.");
                return new ResultadoReconhecimentoGeometria(false, sb.ToString().TrimEnd(), segs.Count, 0, 0);
            }

            var cand = CandidatoDePar(par, ctx);
            if (cand == null) return Falha("Não foi possível calcular o padrão desta parede.");
            FormaAprendida forma;
            try { forma = store.Ensinar(MemoriaFormasStore.TipoParede, MemoriaFormasStore.TipoParede, cand.Descritor, "explodido", par.Origem); }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorGeometriaHidraulica");
                return Falha("Não foi possível gravar a memória de formas: " + ex.Message);
            }

            var d2 = cand.Descritor;
            sb.AppendLine();
            if (origemExterna.Length > 0) sb.AppendLine($"Fonte: {origemExterna}.");
            sb.AppendLine($"PAREDE ensinada por clique (amostra nº {forma.Amostras}). Status: {MemoriaFormasStore.StatusValidacao(forma)}.");
            sb.AppendLine($"  Origem lida: {par.Origem}.");
            sb.AppendLine($"  ⚠ Tratamento: EXPLODIDO — par de linhas paralelas (espessura ≈{cand.EspessuraMm:F0} mm, trecho de {par.CompPes * MmPorPe / 1000.0:F2} m), sem depender de objeto Wall nem de categoria do Revit.");
            sb.AppendLine($"  Padrão identificado: {MemoriaFormasStore.DescreverPadrao(d2)}.");
            sb.AppendLine("  O que vale é o padrão alongado/paralelo; o comprimento não é fixo. Paredes assim (DWG explodido/bloco, IFC, vínculo) passam a ser achadas e usadas para posicionar o Joelho LR quando não houver parede nativa do Revit por perto.");
            sb.AppendLine($"  Memória salva em: {store.Caminho} ({store.Formas.Count} forma(s)). Confira o desenho e marque \"Validada\" na aba Formas Aprendidas.");
            return new ResultadoReconhecimentoGeometria(true, sb.ToString().TrimEnd(), segs.Count, 1, 0);
        }

        // ------------------------------------------------------------------------------------------------ paredes / níveis / inserção

        private static List<ParedeSeg> ColetarParedes(Document doc)
        {
            var lista = new List<ParedeSeg>();
            void Add(Document d, Transform? tf)
            {
                foreach (var w in new FilteredElementCollector(d).OfClass(typeof(Wall)).Cast<Wall>())
                {
                    if (w.Location is LocationCurve lc && lc.Curve is Line ln)
                    {
                        var a = ln.GetEndPoint(0); var b = ln.GetEndPoint(1);
                        if (tf != null) { a = tf.OfPoint(a); b = tf.OfPoint(b); }
                        lista.Add(new ParedeSeg(a.X, a.Y, b.X, b.Y));
                    }
                }
            }
            Add(doc, null);
            foreach (var li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                Document? ld = null;
                try { ld = li.GetLinkDocument(); } catch { }
                if (ld != null) Add(ld, li.GetTotalTransform());
            }
            return lista;
        }

        private enum RefParede { Nativa, Geometrica, Nenhuma }

        private static double ParedeMaisProxima(double px, double py, List<ParedeSeg> lista, out double qx, out double qy)
        {
            double melhor = double.MaxValue; qx = 0; qy = 0;
            foreach (var w in lista)
            {
                double d = DistPontoSegmento(px, py, w, out double x, out double y);
                if (d < melhor) { melhor = d; qx = x; qy = y; }
            }
            return melhor;
        }

        /// <summary>
        /// Ponto do bocal: 1) eixo da parede NATIVA do Revit mais próxima (≤ 1,20 m); 2) sem nativa por perto, eixo da parede detectada/aprendida
        /// por geometria (≤ 1,20 m); 3) só sem nenhuma parede por perto, o centro da forma (fallback direto). Um único ponto por bocal.
        /// </summary>
        private static (XYZ Ponto, RefParede Ref) PontoDoBocal(Candidato c, List<ParedeSeg> nativas, List<ParedeSeg> geometricas)
        {
            if (ParedeMaisProxima(c.Centro.X, c.Centro.Y, nativas, out double nx, out double ny) <= ParedeMaxPes)
                return (new XYZ(nx, ny, c.Centro.Z), RefParede.Nativa);
            if (ParedeMaisProxima(c.Centro.X, c.Centro.Y, geometricas, out double gx, out double gy) <= ParedeMaxPes)
                return (new XYZ(gx, gy, c.Centro.Z), RefParede.Geometrica);
            return (c.Centro, RefParede.Nenhuma);
        }

        private static Level? NivelPara(Document doc, double z, Level? preferido)
        {
            if (preferido != null && preferido.IsValidObject) return preferido;
            var niveis = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
            return niveis.LastOrDefault(l => l.Elevation <= z + 0.05) ?? niveis.FirstOrDefault();
        }

        // ------------------------------------------------------------------------------------------------ mensagens

        private static void CabecalhoOrigens(StringBuilder sb, Ctx ctx, string origemExterna)
        {
            if (ctx.EscopoDescricao.Length > 0) sb.AppendLine($"Escopo da análise: {ctx.EscopoDescricao}.");
            sb.AppendLine("Origem lida:");
            if (origemExterna.Length > 0) sb.AppendLine($"  • {origemExterna}");
            if (ctx.PorOrigem.Count == 0) { sb.AppendLine("  • (nenhuma fonte com formas utilizáveis)"); ListarFontesDescartadas(sb, ctx); }
            else if (ctx.ComplementadosModelo > 0) sb.AppendLine($"  ({ctx.ComplementadosModelo} DWG(s)/vínculo(s) de modelo visíveis na vista ativa foram incluídos além do filtro da vista.)");
            foreach (var kv in ctx.PorOrigem.OrderBy(k => k.Key))
            {
                var (ag, ex) = kv.Value;
                var partes = new List<string>();
                if (ag > 0) partes.Add($"{ag} forma(s) AGRUPADA(S) ({(kv.Key.StartsWith("DWG") ? "blocos" : "elementos/grupos/famílias")})");
                if (ex > 0) partes.Add($"{ex} desenho(s) EXPLODIDO(S)");
                sb.AppendLine($"  • {kv.Key}: {string.Join(" e ", partes)}");
            }

            int explodidos = ctx.Cands.Count(c => !c.Agrupado);
            if (explodidos > 0)
                sb.AppendLine($"⚠ {explodidos} desenho(s) explodido(s) (linhas, arcos e polilinhas soltos, sem bloco nem grupo) foram analisados por PADRÃO GEOMÉTRICO: " +
                              "proporção, composição de linhas/arcos/círculos, posição normalizada, direção das linhas e relação com paredes (sem depender do tamanho).");
            if (ctx.Cands.Any(c => c.Agrupado))
                sb.AppendLine("Formas agrupadas (blocos, grupos, famílias, elementos IFC/Revit) foram lidas como uma unidade e descritas pelo mesmo padrão geométrico.");
            if (ctx.BlocosDesmembrados > 0)
                sb.AppendLine($"{ctx.BlocosDesmembrados} bloco(s)/elemento(s) grande(s) (> 1,5 m) foram DESMEMBRADOS: o programa desceu nas geometrias internas em vez de tratá-los como uma única peça.");
            if (ctx.LinhasLongasIgnoradas > 0) sb.AppendLine($"{ctx.LinhasLongasIgnoradas} linha(s) muito longa(s) (> 2 m, paredes/eixos/molduras) foram ignoradas.");
            if (ctx.RuidoDescartado > 0) sb.AppendLine($"{ctx.RuidoDescartado} fragmento(s) trivial(is) (até 2 segmentos retos, sem arcos/círculos e sem fechamento) foram descartados como ruído antes de virar candidato.");
            if (ctx.ForaDoEscopo > 0) sb.AppendLine($"{ctx.ForaDoEscopo} forma(s) fora da região de corte da vista ativa foram ignoradas.");
            if (ctx.RuidoIgnorado > 0) sb.AppendLine($"{ctx.RuidoIgnorado} traço(s) minúsculo(s) (< 0,5 mm) foram ignorados como ruído.");
            if (ctx.IgnoradosTamanho > 0) sb.AppendLine($"{ctx.IgnoradosTamanho} forma(s) fora da faixa 15 mm – 1,5 m foram ignoradas.");
            sb.AppendLine($"Formas candidatas lidas: {ctx.Cands.Count} ({ctx.Cands.Count(c => c.Descritor.DistParedeMm > 0)} a menos de 1,2 m de uma parede).");
            sb.AppendLine($"Paredes de referência: {ctx.Paredes.Count} nativa(s) do Revit (prioridade) e {ctx.ParedesGeo.Count} detectada(s) por geometria " +
                          $"(pares de linhas paralelas, espessura {ctx.EspMinMm:F0}–{ctx.EspMaxMm:F0} mm, sem depender de objeto Wall) — usadas quando não há parede nativa por perto.");
            if (ctx.ParedeLimite) sb.AppendLine("Limite de pares de linhas atingido na busca de paredes por geometria: parte da planta pode não ter sido avaliada.");
            if (ctx.Truncados > 0) sb.AppendLine($"{ctx.Truncados} forma(s) muito detalhadas foram amostradas (limite de pontos).");
            if (ctx.AtingiuLimite) sb.AppendLine("Limite de candidatos/elementos atingido: parte da fonte não foi analisada.");
        }

        private static ResultadoReconhecimentoGeometria Falha(string mensagem) => new(false, mensagem, 0, 0, 0);
    }
}
