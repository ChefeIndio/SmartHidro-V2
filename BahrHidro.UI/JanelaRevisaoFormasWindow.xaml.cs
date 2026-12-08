using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BahrHidro.UI
{
    /// <summary>
    /// Janela grande de revisão de formas (Água Fria): explica o que foi encontrado e como foi lido, desenha em um Canvas vetorial
    /// o desenho normalizado entendido pelo plugin, destaca/enquadra a forma na planta do Revit e permite validar, remover, ensinar
    /// (por clique, por linhas selecionadas ou a partir de uma detecção) e inserir os bocais (Joelho LR da Amanco) sem duplicar.
    /// É não modal: o Revit continua utilizável (apontar formas, selecionar linhas).
    /// </summary>
    public partial class JanelaRevisaoFormasWindow : Window
    {
        private static readonly Brush CorLido = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));
        private static readonly Brush CorAprendida = new SolidColorBrush(Color.FromRgb(0xEA, 0x58, 0x0C));
        private static readonly Brush CorGrade = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
        private static readonly Brush CorCaixa = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        private static readonly Brush CorBom = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        private static readonly Brush CorMedio = new SolidColorBrush(Color.FromRgb(0xCA, 0x8A, 0x04));
        private static readonly Brush CorRuim = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        private static readonly DoubleCollection Tracejado = new() { 4, 3 };
        private static readonly DoubleCollection Pontilhado = new() { 1, 3 };

        private sealed class CriterioView
        {
            public string Nome { get; init; } = "";
            public double Percentual { get; init; }
            public string Texto { get; init; } = "";
            public string Detalhe { get; init; } = "";
            public Brush Cor { get; init; } = CorBom;
        }

        private readonly IRevitBimBridge _bridge;
        private readonly ObservableCollection<DeteccaoFormaInfo> _deteccoes = new();
        private List<FormaAprendidaInfo> _formas = new();
        private IReadOnlyList<PrimitivaPreviaInfo> _previa = Array.Empty<PrimitivaPreviaInfo>();
        private IReadOnlyList<PrimitivaPreviaInfo> _previaFundo = Array.Empty<PrimitivaPreviaInfo>();
        private bool _atualizandoLista;
        private int _versaoFoco;
        private bool _pronto;   // os eventos de seleção/tamanho disparam durante o InitializeComponent

        public JanelaRevisaoFormasWindow(IRevitBimBridge bridge, string fonteTag = "Auto", string? dwgExterno = null)
        {
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            InitializeComponent();
            LstDeteccoes.ItemsSource = _deteccoes;

            if (string.Equals(fonteTag, "DwgExterno", StringComparison.OrdinalIgnoreCase))
            {
                ChkDwgExterno.IsChecked = true;
                AplicarEstadoDwgExterno();
            }
            else
            {
                foreach (ComboBoxItem it in CmbFonte.Items)
                    if (string.Equals(it.Tag as string, fonteTag, StringComparison.OrdinalIgnoreCase)) CmbFonte.SelectedItem = it;
            }
            if (!string.IsNullOrWhiteSpace(dwgExterno)) TxtDwgExterno.Text = dwgExterno;

            _pronto = true;
            AtualizarVisao();
            Loaded += async (_, _) => await RecarregarFormasAsync(null);
        }

        // ---------------------------------------------------------------- fonte

        private string FonteTag() => ChkDwgExterno.IsChecked == true ? "DwgExterno" : ((CmbFonte.SelectedItem as ComboBoxItem)?.Tag as string ?? "Auto");
        private string? DwgExterno() => ChkDwgExterno.IsChecked == true && !string.IsNullOrWhiteSpace(TxtDwgExterno.Text) ? TxtDwgExterno.Text : null;

        private void AplicarEstadoDwgExterno()
        {
            bool usar = ChkDwgExterno.IsChecked == true;
            TxtDwgExterno.IsEnabled = usar;
            BtnProcurarDwg.IsEnabled = usar;
            CmbFonte.IsEnabled = !usar;
        }

        private void ChkDwgExterno_Click(object sender, RoutedEventArgs e) => AplicarEstadoDwgExterno();

        private void ProcurarDwg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Desenho DWG (*.dwg)|*.dwg", Title = "Selecione o DWG externo" };
            if (dlg.ShowDialog(this) == true) TxtDwgExterno.Text = dlg.FileName;
        }

        // ---------------------------------------------------------------- estado / mensagens

        private void Mostrar(string mensagem, bool sucesso = true)
        {
            TxtMensagem.Text = mensagem;
            TxtMensagem.Foreground = new SolidColorBrush(sucesso ? Color.FromRgb(0x14, 0x53, 0x2D) : Color.FromRgb(0x9A, 0x34, 0x12));
            TxtMensagem.ScrollToHome();
        }

        private void DefinirOcupado(bool ocupado)
        {
            foreach (var b in new[] { BtnAnalisar, BtnFocar, BtnValidar, BtnRemover, BtnEnsinarClique, BtnEnsinarLinhas, BtnEnsinarDeteccao, BtnInserirSel, BtnInserirTodos })
                b.IsEnabled = !ocupado;
            Cursor = ocupado ? System.Windows.Input.Cursors.Wait : null;
        }

        private bool NaAbaDeteccoes => TabLista.SelectedIndex == 0;
        private DeteccaoFormaInfo? DeteccaoAtual => LstDeteccoes.SelectedItem as DeteccaoFormaInfo;
        private FormaAprendidaInfo? FormaAtual => LstFormas.SelectedItem as FormaAprendidaInfo;

        private const string NomeParede = "Parede";
        private bool _analisado;   // já houve ao menos uma análise nesta janela

        /// <summary>Detecção de PAREDE por geometria (referência de posição do joelho; nunca recebe joelho).</summary>
        private static bool EhParedeDet(DeteccaoFormaInfo d) => string.Equals(d.Tratamento, "parede", StringComparison.OrdinalIgnoreCase);

        private string TipoInformado()
        {
            string t = (CmbTipo.Text ?? "").Trim();
            return string.Equals((CmbNome.Text ?? "").Trim(), NomeParede, StringComparison.OrdinalIgnoreCase) ? NomeParede : t;   // nome "Parede" => tipo Parede
        }

        private string NomeInformado()
        {
            string n = (CmbNome.Text ?? "").Trim();
            return n.Length == 0 && string.Equals((CmbTipo.Text ?? "").Trim(), NomeParede, StringComparison.OrdinalIgnoreCase) ? NomeParede : n;   // tipo Parede sem nome => "Parede"
        }

        // ---------------------------------------------------------------- memória de formas

        private async Task RecarregarFormasAsync(string? idManter)
        {
            try
            {
                string? idSel = idManter ?? FormaAtual?.Id;
                var formas = await _bridge.ListarFormasAprendidasAguaFria();
                _formas = formas;
                _atualizandoLista = true;
                LstFormas.ItemsSource = _formas;
                LstFormas.SelectedItem = _formas.FirstOrDefault(f => f.Id == idSel);
                _atualizandoLista = false;
                if (!NaAbaDeteccoes) AtualizarVisao();
            }
            catch (Exception ex)
            {
                _atualizandoLista = false;
                Mostrar("Não foi possível ler a memória de formas: " + ex.Message, false);
            }
        }

        // ---------------------------------------------------------------- análise

        private async void Analisar_Click(object sender, RoutedEventArgs e)
        {
            if (ChkDwgExterno.IsChecked == true && DwgExterno() == null)
            { Mostrar("Escolha o arquivo DWG externo (Procurar...) ou desmarque \"DWG externo\".", false); return; }

            DefinirOcupado(true);
            TxtResumoAnalise.Text = "Lendo as fontes e comparando com a memória...";
            Mostrar("Lendo as fontes (DWG, IFC, Revit) e comparando cada forma com a memória aprendida. Em plantas grandes isso pode demorar um pouco.");
            try
            {
                var r = await _bridge.AnalisarFormasAguaFria(FonteTag(), DwgExterno());
                _atualizandoLista = true;
                _deteccoes.Clear();
                foreach (var d in r.Deteccoes) _deteccoes.Add(d);
                _atualizandoLista = false;
                _analisado = true;
                TxtResumoAnalise.Text = r.Sucesso
                    ? $"{r.Candidatos} forma(s) lida(s); {r.Reconhecidos} reconhecida(s) pela memória; {_deteccoes.Count(d => !EhParedeDet(d))} sugestão(ões) forte(s) listada(s)."
                    : "Sem detecções.";
                Mostrar(r.Mensagem, r.Sucesso);
                TabLista.SelectedIndex = 0;
                await RecarregarFormasAsync(null);
                if (_deteccoes.Count > 0) LstDeteccoes.SelectedIndex = 0; else AtualizarVisao();
            }
            catch (Exception ex)
            {
                _atualizandoLista = false;
                TxtResumoAnalise.Text = "Falha na análise.";
                Mostrar("Falha ao analisar a planta: " + ex.Message, false);
            }
            finally { DefinirOcupado(false); }
        }

        // ---------------------------------------------------------------- seleção -> desenho + explicação (+ foco)

        private void TabLista_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_pronto || e.OriginalSource != TabLista) return;   // ignora eventos borbulhados das listas internas
            AtualizarVisao();
            if (!string.IsNullOrWhiteSpace(FormaAtual?.Nome) && !NaAbaDeteccoes) CmbNome.Text = FormaAtual!.Nome;
        }

        private async void LstDeteccoes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_pronto || _atualizandoLista) return;
            AtualizarVisao();
            var d = DeteccaoAtual;
            if (d == null) return;
            if (EhParedeDet(d)) { CmbNome.Text = NomeParede; CmbTipo.Text = NomeParede; }
            else
            {
                if (!string.IsNullOrWhiteSpace(d.FormaNome)) CmbNome.Text = d.FormaNome;
                if (string.Equals((CmbTipo.Text ?? "").Trim(), NomeParede, StringComparison.OrdinalIgnoreCase)) CmbTipo.Text = "Aparelho sanitário";   // saiu de uma parede para um bocal
            }
            if (ChkAutoFocar.IsChecked == true) await FocarAsync(d, silencioso: true);
        }

        private void LstFormas_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_pronto || _atualizandoLista) return;
            AtualizarVisao();
            if (FormaAtual != null && !string.IsNullOrWhiteSpace(FormaAtual.Nome)) CmbNome.Text = FormaAtual.Nome;
        }

        private void AtualizarVisao()
        {
            var sb = new StringBuilder();
            var criterios = new List<CriterioView>();

            if (NaAbaDeteccoes)
            {
                var d = DeteccaoAtual;
                if (d == null)
                {
                    _previa = Array.Empty<PrimitivaPreviaInfo>(); _previaFundo = Array.Empty<PrimitivaPreviaInfo>();
                    TxtTituloPrevia.Text = "Desenho entendido pelo plugin";
                    TxtLegenda.Text = _deteccoes.Count == 0 ? (_analisado ? "Nenhuma sugestão forte nesta análise." : "Clique em \"Analisar planta\" para listar as formas encontradas.") : "Selecione uma detecção na lista.";
                    TxtExplicacao.Text = _deteccoes.Count == 0 && _analisado
                        ? "Nenhuma forma teve correspondência forte com uma forma validada da memória, então a lista ficou vazia de propósito (sem palpites fracos).\n\nVeja o resumo numérico na mensagem acima. Para ensinar: \"Ensinar por clique no Revit\" (clique sobre o aparelho) ou \"Ensinar linhas selecionadas\". Depois marque \"Está certo\" e analise de novo.\n\nO escopo é a seleção atual do Revit; sem seleção, só a vista ativa."
                        : _deteccoes.Count == 0
                        ? "Nenhuma análise feita ainda.\n\nClique em \"Analisar planta\": o plugin lê DWG (agrupado ou explodido), IFC e elementos do Revit, compara cada forma pelo PADRÃO geométrico (sem depender de tamanho em mm) e mostra aqui só as sugestões fortes, com o desenho do que entendeu. O escopo é a seleção atual do Revit; sem seleção, só a vista ativa."
                        : "Selecione uma detecção para ver o desenho, o motivo do reconhecimento e os critérios.";
                }
                else
                {
                    _previa = d.Previa;
                    _previaFundo = d.PreviaFormaAprendida;
                    TxtTituloPrevia.Text = d.Titulo;
                    TxtLegenda.Text = EhParedeDet(d)
                        ? "▭ PAREDE por geometria — azul: as duas linhas paralelas que o plugin entendeu como parede (a parede aparece fina e comprida).  Laranja tracejado: o padrão \"Parede\" aprendido.  O comprimento real não importa, só o padrão alongado/paralelo."
                        : (d.PreviaFormaAprendida.Count > 0
                        ? "Azul: o que o plugin entendeu da planta.  Laranja tracejado: a forma aprendida comparada (\"" + d.FormaNome + "\").  "
                        : "Azul: o que o plugin entendeu da planta (sem forma aprendida para comparar).  ")
                        + "O desenho é normalizado: o tamanho real não importa, só o padrão.";
                    sb.AppendLine("COMO FOI LIDO");
                    sb.AppendLine(d.Detalhe);
                    sb.AppendLine();
                    sb.AppendLine("PADRÃO IDENTIFICADO (sem depender de tamanho)");
                    sb.AppendLine(d.Padrao + ".");
                    if (EhParedeDet(d)) sb.AppendLine("Parede detectada pela geometria: referência de posição do Joelho LR (usada quando não há parede nativa do Revit por perto). Não recebe joelho.");
                    else sb.AppendLine(d.TemParede ? "Há parede a menos de 1,2 m." : "Sem parede próxima (a 1,2 m ou menos).");
                    sb.AppendLine();
                    sb.AppendLine(d.Reconhecida ? "POR QUE FOI RECONHECIDA" : "POR QUE NÃO FOI RECONHECIDA");
                    sb.AppendLine(d.Motivo);
                    if (d.Reconhecida)
                    {
                        sb.AppendLine();
                        sb.AppendLine(d.Validada
                            ? "A forma \"" + d.FormaNome + "\" já está Validada ✔."
                            : "A forma \"" + d.FormaNome + "\" ainda NÃO foi validada. Se o desenho acima estiver certo, clique em \"Está certo\".");
                    }
                    else if (EhParedeDet(d))
                    {
                        sb.AppendLine();
                        sb.AppendLine("Se isto for mesmo uma parede, use \"Ensinar esta detecção\" (nome \"Parede\") para refinar o padrão; se não for, ignore.");
                    }
                    else
                    {
                        sb.AppendLine();
                        sb.AppendLine("Se isto for um aparelho/bocal, use \"Ensinar esta detecção\" com o nome certo; se não for, ignore.");
                    }
                    criterios = d.Criterios.Select(Criar).ToList();
                }
            }
            else
            {
                var f = FormaAtual;
                if (f == null)
                {
                    _previa = Array.Empty<PrimitivaPreviaInfo>(); _previaFundo = Array.Empty<PrimitivaPreviaInfo>();
                    TxtTituloPrevia.Text = "Desenho entendido pelo plugin";
                    TxtLegenda.Text = "Selecione uma forma aprendida.";
                    TxtExplicacao.Text = _formas.Count == 0
                        ? "A memória está vazia. Use \"Ensinar por clique no Revit\" ou \"Ensinar linhas selecionadas\"."
                        : "Selecione uma forma aprendida para ver o desenho do padrão e a explicação.";
                }
                else
                {
                    _previa = f.Previa ?? Array.Empty<PrimitivaPreviaInfo>();
                    _previaFundo = Array.Empty<PrimitivaPreviaInfo>();
                    TxtTituloPrevia.Text = f.Nome + " — " + f.Status;
                    TxtLegenda.Text = (f.BaseInicial
                        ? "Padrão de referência (base inicial) do plugin; ensine uma amostra real para substituí-lo."
                        : (_previa.Count > 0 ? "Desenho da última amostra ensinada." : "Esta memória não guarda o desenho (ensine novamente para ver a prévia)."))
                        + "  O desenho é normalizado: o tamanho real não importa.";
                    sb.AppendLine(string.IsNullOrWhiteSpace(f.Detalhe) ? f.Descricao : f.Detalhe);
                    if (!string.IsNullOrWhiteSpace(f.Origens)) { sb.AppendLine(); sb.AppendLine("Origens: " + f.Origens + "."); }
                }
            }

            TxtExplicacao.Text = sb.Length > 0 ? sb.ToString().TrimEnd() : TxtExplicacao.Text;
            ListaCriterios.ItemsSource = criterios;
            TxtTituloCriterios.Visibility = criterios.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Redesenhar();
        }

        private static CriterioView Criar(CriterioSimilaridadeInfo c) => new()
        {
            Nome = c.Nome,
            Percentual = Math.Round(c.Valor * 100),
            Texto = c.Valor.ToString("P0"),
            Detalhe = $"{c.Detalhe} (peso {c.Peso:0.00})",
            Cor = c.Valor >= 0.85 ? CorBom : c.Valor >= 0.6 ? CorMedio : CorRuim
        };

        // ---------------------------------------------------------------- canvas vetorial

        private void Tela_SizeChanged(object sender, SizeChangedEventArgs e) { if (_pronto) Redesenhar(); }

        private void Redesenhar()
        {
            Tela.Children.Clear();
            double w = Tela.ActualWidth, h = Tela.ActualHeight;
            if (w < 40 || h < 40) return;

            var todas = _previaFundo.Concat(_previa).ToList();
            if (todas.Count == 0)
            {
                var vazio = new TextBlock { Text = "Sem desenho para mostrar.", Foreground = CorCaixa, FontSize = 14 };
                Tela.Children.Add(vazio);
                Canvas.SetLeft(vazio, w / 2 - 70); Canvas.SetTop(vazio, h / 2 - 10);
                return;
            }

            // extensão dos dois desenhos (mesmo enquadramento para sobrepor: o que vale é o padrão normalizado)
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            void Cobre(double x, double y) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
            foreach (var p in todas)
            {
                if (p.T == "C" && p.V.Length >= 3) { Cobre(p.V[0] - p.V[2], p.V[1] - p.V[2]); Cobre(p.V[0] + p.V[2], p.V[1] + p.V[2]); }
                else for (int i = 0; i + 1 < p.V.Length; i += 2) Cobre(p.V[i], p.V[i + 1]);
            }
            if (minX > maxX) return;
            double larg = Math.Max(maxX - minX, 1e-3), alt = Math.Max(maxY - minY, 1e-3);
            double margem = 56;
            double s = Math.Min((w - 2 * margem) / larg, (h - 2 * margem) / alt);
            double ox = w / 2 - (minX + maxX) / 2 * s, oy = h / 2 + (minY + maxY) / 2 * s;
            Point P(double x, double y) => new(ox + x * s, oy - y * s);

            // eixos de referência (maior eixo da forma = horizontal)
            AddLinha(P(minX - 0.1, 0), P(maxX + 0.1, 0), CorGrade, 1, Tracejado);
            AddLinha(P(0, minY - 0.1), P(0, maxY + 0.1), CorGrade, 1, Tracejado);

            // caixa do desenho lido
            if (_previa.Count > 0)
            {
                double bx0 = double.MaxValue, bx1 = double.MinValue, by0 = double.MaxValue, by1 = double.MinValue;
                foreach (var p in _previa)
                {
                    if (p.T == "C" && p.V.Length >= 3) { bx0 = Math.Min(bx0, p.V[0] - p.V[2]); bx1 = Math.Max(bx1, p.V[0] + p.V[2]); by0 = Math.Min(by0, p.V[1] - p.V[2]); by1 = Math.Max(by1, p.V[1] + p.V[2]); }
                    else for (int i = 0; i + 1 < p.V.Length; i += 2) { bx0 = Math.Min(bx0, p.V[i]); bx1 = Math.Max(bx1, p.V[i]); by0 = Math.Min(by0, p.V[i + 1]); by1 = Math.Max(by1, p.V[i + 1]); }
                }
                var a = P(bx0, by1); var b = P(bx1, by0);
                var caixa = new Rectangle { Width = Math.Max(1, b.X - a.X), Height = Math.Max(1, b.Y - a.Y), Stroke = CorCaixa, StrokeThickness = 1, StrokeDashArray = Pontilhado };
                Canvas.SetLeft(caixa, a.X); Canvas.SetTop(caixa, a.Y);
                Tela.Children.Add(caixa);
            }

            Desenhar(_previaFundo, CorAprendida, 2.2, Tracejado, P, s);
            Desenhar(_previa, CorLido, 2.2, null, P, s);
        }

        private void Desenhar(IReadOnlyList<PrimitivaPreviaInfo> prims, Brush cor, double espessura, DoubleCollection? tracejado, Func<double, double, Point> P, double s)
        {
            foreach (var p in prims)
            {
                if (p.T == "L" && p.V.Length >= 4)
                    AddLinha(P(p.V[0], p.V[1]), P(p.V[2], p.V[3]), cor, espessura, tracejado);
                else if (p.T == "C" && p.V.Length >= 3)
                {
                    double d = Math.Max(1.5, p.V[2] * s * 2);
                    var c = P(p.V[0], p.V[1]);
                    var el = new Ellipse { Width = d, Height = d, Stroke = cor, StrokeThickness = espessura };
                    if (tracejado != null) el.StrokeDashArray = tracejado;
                    Canvas.SetLeft(el, c.X - d / 2); Canvas.SetTop(el, c.Y - d / 2);
                    Tela.Children.Add(el);
                }
                else if (p.T == "A" && p.V.Length >= 4)
                {
                    var pl = new Polyline { Stroke = cor, StrokeThickness = espessura, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    if (tracejado != null) pl.StrokeDashArray = tracejado;
                    for (int i = 0; i + 1 < p.V.Length; i += 2) pl.Points.Add(P(p.V[i], p.V[i + 1]));
                    Tela.Children.Add(pl);
                }
            }
        }

        private void AddLinha(Point a, Point b, Brush cor, double espessura, DoubleCollection? tracejado)
        {
            var l = new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = cor, StrokeThickness = espessura, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            if (tracejado != null) l.StrokeDashArray = tracejado;
            Tela.Children.Add(l);
        }

        // ---------------------------------------------------------------- Revit: focar

        private async Task FocarAsync(DeteccaoFormaInfo d, bool silencioso)
        {
            int versao = ++_versaoFoco;
            try
            {
                var r = await _bridge.FocarDeteccaoAguaFria(d.Id);
                if (versao != _versaoFoco) return;   // o usuário já escolheu outra detecção
                if (!silencioso || !r.Sucesso) Mostrar((silencioso ? "Foco no Revit: " : "") + r.Mensagem, r.Sucesso);
            }
            catch (Exception ex)
            {
                if (versao == _versaoFoco) Mostrar("Não foi possível focar no Revit: " + ex.Message, false);
            }
        }

        private async void Focar_Click(object sender, RoutedEventArgs e)
        {
            var d = DeteccaoAtual;
            if (d == null) { Mostrar("Escolha uma detecção na aba \"Detecções na planta\" para localizá-la no Revit.", false); return; }
            DefinirOcupado(true);
            try { await FocarAsync(d, silencioso: false); }
            finally { DefinirOcupado(false); }
        }

        // ---------------------------------------------------------------- validar / remover

        /// <summary>Forma da seleção: a comparada pela detecção (aba 1) ou a da lista de formas (aba 2).</summary>
        private (string? Id, string Nome, bool Validada) FormaDaSelecao()
        {
            if (NaAbaDeteccoes)
            {
                var d = DeteccaoAtual;
                return d != null && !string.IsNullOrEmpty(d.FormaId) ? ((string?)d.FormaId, d.FormaNome, d.Validada) : ((string?)null, "", false);
            }
            var f = FormaAtual;
            return f != null ? ((string?)f.Id, f.Nome, f.Validada) : ((string?)null, "", false);
        }

        private async void Validar_Click(object sender, RoutedEventArgs e)
        {
            var (id, nome, validada) = FormaDaSelecao();
            if (id == null) { Mostrar("Selecione uma detecção com forma comparada, ou uma forma na aba \"Formas aprendidas\".", false); return; }
            DefinirOcupado(true);
            try
            {
                bool novo = !validada;
                var r = await _bridge.DefinirValidacaoFormaAguaFria(id, novo);
                Mostrar(r.Mensagem, r.Sucesso);
                if (r.Sucesso) AtualizarValidacaoNasDeteccoes(id, novo);
                await RecarregarFormasAsync(id);
            }
            catch (Exception ex) { Mostrar("Falha ao validar a forma: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }

        private void AtualizarValidacaoNasDeteccoes(string formaId, bool validada)
        {
            string? idSel = DeteccaoAtual?.Id;
            _atualizandoLista = true;
            for (int i = 0; i < _deteccoes.Count; i++)
                if (_deteccoes[i].FormaId == formaId) _deteccoes[i] = _deteccoes[i] with { Validada = validada };
            LstDeteccoes.SelectedItem = _deteccoes.FirstOrDefault(d => d.Id == idSel);
            _atualizandoLista = false;
            AtualizarVisao();
        }

        private async void Remover_Click(object sender, RoutedEventArgs e)
        {
            var (id, nome, _) = FormaDaSelecao();
            if (id == null) { Mostrar("Selecione uma detecção com forma comparada, ou uma forma na aba \"Formas aprendidas\".", false); return; }
            if (MessageBox.Show(this, $"Remover a forma \"{nome}\" da memória?\nEla deixará de ser reconhecida automaticamente.", "Smart Hidro BIM",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            DefinirOcupado(true);
            try
            {
                var r = await _bridge.RemoverFormaAguaFria(id);
                Mostrar(r.Mensagem + (r.Sucesso && _deteccoes.Any(d => d.FormaId == id) ? "\nRefaça \"Analisar planta\" para atualizar as detecções com a memória nova." : ""), r.Sucesso);
                await RecarregarFormasAsync(null);
            }
            catch (Exception ex) { Mostrar("Falha ao remover a forma: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }

        // ---------------------------------------------------------------- ensinar

        private bool ExigirNome(string acao)
        {
            if (NomeInformado().Length > 0) return true;
            Mostrar($"Informe o nome da forma (ex.: Vaso Sanitario, Pia ou Cuba, Chuveiro, Parede) antes de {acao}.", false);
            return false;
        }

        private async void EnsinarClique_Click(object sender, RoutedEventArgs e)
        {
            if (!ExigirNome("ensinar por clique")) return;
            if (ChkDwgExterno.IsChecked == true && DwgExterno() == null) { Mostrar("Escolha o arquivo DWG externo ou desmarque a opção.", false); return; }
            DefinirOcupado(true);
            Mostrar("Lendo as fontes... depois clique, no Revit, sobre a forma a ensinar (ESC cancela).");
            try
            {
                var r = await _bridge.EnsinarFormaAguaFria(NomeInformado(), TipoInformado(), FonteTag(), DwgExterno());
                Mostrar(r.Mensagem, r.Sucesso);
                await RecarregarFormasAsync(null);
                AposEnsinar();
            }
            catch (Exception ex) { Mostrar("Falha ao ensinar a forma: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }

        private async void EnsinarLinhas_Click(object sender, RoutedEventArgs e)
        {
            if (!ExigirNome("ensinar linhas selecionadas")) return;
            DefinirOcupado(true);
            Mostrar("Usando a seleção atual do Revit. Sem elementos selecionados (ou com DWG), aponte as linhas/arcos da forma no Revit e clique em Concluir.");
            try
            {
                var r = await _bridge.EnsinarLinhasSelecionadasAguaFria(NomeInformado(), TipoInformado());
                Mostrar(r.Mensagem, r.Sucesso);
                await RecarregarFormasAsync(null);
                AposEnsinar();
            }
            catch (Exception ex) { Mostrar("Falha ao ensinar as linhas selecionadas: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }

        private async void EnsinarDeteccao_Click(object sender, RoutedEventArgs e)
        {
            var d = DeteccaoAtual;
            if (d == null) { Mostrar("Escolha uma detecção na aba \"Detecções na planta\" para ensiná-la.", false); return; }
            if (!ExigirNome("ensinar esta detecção")) return;
            DefinirOcupado(true);
            try
            {
                var r = await _bridge.EnsinarDeteccaoAguaFria(d.Id, NomeInformado(), TipoInformado());
                Mostrar(r.Mensagem, r.Sucesso);
                await RecarregarFormasAsync(null);
                AposEnsinar();
            }
            catch (Exception ex) { Mostrar("Falha ao ensinar a detecção: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }

        private void AposEnsinar()
        {
            var f = _formas.FirstOrDefault(x => string.Equals(x.Nome, NomeInformado(), StringComparison.OrdinalIgnoreCase));
            if (f != null)
            {
                TabLista.SelectedIndex = 1;
                LstFormas.SelectedItem = f;
                LstFormas.ScrollIntoView(f);
            }
        }

        // ---------------------------------------------------------------- inserir

        private async void InserirSelecionadas_Click(object sender, RoutedEventArgs e)
        {
            var sel = LstDeteccoes.SelectedItems.Cast<DeteccaoFormaInfo>().ToList();
            var ids = sel.Where(d => !EhParedeDet(d)).Select(d => d.Id).ToList();   // paredes são só referência de posição
            if (sel.Count > 0 && ids.Count == 0 && NaAbaDeteccoes) { Mostrar("As detecções escolhidas são PAREDES (▭): servem de referência de posição e não recebem joelho. Escolha detecções de bocal/aparelho.", false); return; }
            if (ids.Count == 0 || !NaAbaDeteccoes) { Mostrar("Escolha, na aba \"Detecções na planta\", a(s) detecção(ões) onde inserir o bocal (Ctrl/Shift para várias).", false); return; }
            await InserirAsync(ids);
        }

        private async void InserirTodos_Click(object sender, RoutedEventArgs e)
        {
            int n = _deteccoes.Count(d => d.Reconhecida && !EhParedeDet(d));
            if (n == 0) { Mostrar("Nenhuma detecção reconhecida. Analise a planta, valide/ensine formas ou escolha detecções específicas.", false); return; }
            if (MessageBox.Show(this, $"Inserir o Joelho LR da Amanco em {n} detecção(ões) reconhecida(s)?\nPontos que já têm o joelho não serão duplicados.", "Smart Hidro BIM",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await InserirAsync(new List<string>());
        }

        private async Task InserirAsync(IReadOnlyList<string> ids)
        {
            DefinirOcupado(true);
            Mostrar("Inserindo o Joelho LR da Amanco (sem duplicar no mesmo ponto)...");
            try
            {
                var r = await _bridge.InserirBocaisDeteccoesAguaFria(ids);
                Mostrar(r.Mensagem, r.Sucesso);
            }
            catch (Exception ex) { Mostrar("Falha ao inserir os bocais: " + ex.Message, false); }
            finally { DefinirOcupado(false); }
        }
    }
}
