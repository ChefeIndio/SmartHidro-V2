using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Reporting;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    public class RevitBimBridge : IRevitBimBridge
    {
        
        
        private RevitNetworkExtractionResult? _ultimaExtracao;

        
        private readonly RevitExternalEventRunner _runner;
        private UIDocument _uidoc = null!;
        private Document _doc = null!;

        public RevitBimBridge(UIApplication uiApp, RevitExternalEventRunner runner)
        {
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            if (uiApp.ActiveUIDocument != null)
            {
                _uidoc = uiApp.ActiveUIDocument;
                _doc = _uidoc.Document;
            }
        }

        public Task<(string ProjectName, string ClientName, string Address, string Author)> GetProjectInfo()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return GetProjectInfoCore();
            });
        }

        private (string ProjectName, string ClientName, string Address, string Author) GetProjectInfoCore()
        {
            var info = _doc.ProjectInformation;
            if (info == null) return ("", "", "", "");
            return (
                info.Name ?? "",
                info.ClientName ?? "",
                info.Address ?? "",
                info.Author ?? ""
            );
        
                    }

        public Task SaveProjectInfo(string projectName, string clientName, string address, string author)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            using (Transaction tx = SmartHidroTransacoes.Criar(_doc, "Smart Hidro - Atualizar Dados do Projeto"))
            {
                tx.Start();
                var info = _doc.ProjectInformation;
                if (info != null)
                {
                    info.Name = projectName;
                    info.ClientName = clientName;
                    info.Address = address;
                    info.Author = author;
                }
                tx.ConfirmarOuFalhar();
            }
        
                return true;
            });
        }

        public Task<string> GetModelOverviewSummary()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            try
            {
                int tubos = new FilteredElementCollector(_doc).OfClass(typeof(Pipe)).WhereElementIsNotElementType().GetElementCount();
                int aparelhos = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_PlumbingFixtures).WhereElementIsNotElementType().GetElementCount();
                int telhados = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Roofs).WhereElementIsNotElementType().GetElementCount();
                int ambientes = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().GetElementCount();
                return $"Raio-X do Modelo 3D: {tubos} tubo(s) | {aparelhos} aparelho(s) sanitário(s) | {telhados} telhado(s) | {ambientes} ambiente(s).";
            }
            catch
            {
                return "Modelo Revit pronto para detecção automática.";
            }
        
            });
        }

        public Task<RevitReservoirScanResult> ScanReservoirsAndStreetFeed()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitNetworkExtractor.ScanReservoirsInDocument(_doc);
            });
        }

        public Task<RevitNetworkImportData> ImportNetworkAutomaticallyFromRevit(int subNetworkIndex = -1, double streetPressureMca = 15.0)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                _ultimaExtracao = RevitNetworkExtractor.ExtractAutomaticFromDocument(_doc, subNetworkIndex, streetPressureMca);
                GravarNomesDosTubos(_doc, _ultimaExtracao);
                return CriarDadosDeImportacao(_ultimaExtracao);
            });
        }

        public Task ImportNetworkFromRevit(Window ownerWindow, Action<RevitNetworkImportData> onNetworkImported)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            try
            {
                ownerWindow.Hide();

                Reference pickedRef = _uidoc.Selection.PickObject(
                    ObjectType.Element,
                    "Selecione o Reservatório ou o tubo inicial de saída:");

                Element startElement = _doc.GetElement(pickedRef);
                _ultimaExtracao = RevitNetworkExtractor.ExtractFromStartElement(_doc, startElement);

                GravarNomesDosTubos(_doc, _ultimaExtracao);
                onNetworkImported(CriarDadosDeImportacao(_ultimaExtracao));
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
            }
            finally
            {
                ownerWindow.Show();
            }
        
                return true;
            });
        }

        private static RevitNetworkImportData CriarDadosDeImportacao(RevitNetworkExtractionResult e) => new(
            e.Network,
            e.OriginalDiametersMmBySegmentId,
            e.DetectionSummary,
            e.SubNetworkOptions,
            e.SelectedSubNetworkIndex,
            e.IsStreetFeedNetwork,
            e.SuggestedInletPressureMca,
            e.PipeIdsBySegmentId,
            e.SistemaBySegmentId);

        /// <summary>Grava "Tubo NN" na Marca (ALL_MODEL_MARK) logo após a leitura, para a tabela da UI e o modelo mostrarem o mesmo nome.</summary>
        private static void GravarNomesDosTubos(Document doc, RevitNetworkExtractionResult extracao)
        {
            if (extracao.NomesPorTubo.Count == 0) return;
            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Identificar tubos (Tubo NN)");
            tx.Start();
            try
            {
                NomeacaoTubosRevit.GravarNomes(doc, extracao.NomesPorTubo);
                tx.ConfirmarOuFalhar();
            }
            catch (System.Exception ex)
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                RelatorioOperacao.Registrar(ex, "Marcas 'Tubo NN' não gravadas");
            }
        }

        public Task<int> ApplyDiametersToRevit(NetworkCalculationResult result)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                if (_ultimaExtracao == null)
                    throw new InvalidOperationException("Importe uma rede do modelo 3D do Revit antes de aplicar os diâmetros.");

                // Rede inteira, uma transação, 4 etapas (topologia → diâmetros/marcas → peças → tags).
                var r = Services.AtualizacaoRedeRevitService.Aplicar(_doc, _ultimaExtracao, result);
                UltimoResumoAplicacao = r.Resumo;
                return r.TubosAtualizados;
            });
        }

        public string UltimoResumoAplicacao { get; private set; } = "";

        private sealed class IdsSelectionFilter : ISelectionFilter
        {
            private readonly HashSet<long> _ids;
            public IdsSelectionFilter(IEnumerable<long> ids) => _ids = new HashSet<long>(ids);
            public bool AllowElement(Element elem) => _ids.Contains(elem.Id.Value);
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        public Task<PontoCaixaUi?> DefinirPontoCaixaAgua(Window ownerWindow, string modo)
        {
            return _runner.RunAsync<PontoCaixaUi?>(uiApp =>
            {
                var uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _uidoc = uidoc; _doc = uidoc.Document;
                var doc = uidoc.Document;
                const double FtParaM = 0.3048;

                string NivelDe(double zFt)
                {
                    var niveis = Floor3DAndRiserContinuityService.ListarNiveis(doc);
                    var abaixo = niveis.Where(l => l.Elevation <= zFt + 0.05).OrderByDescending(l => l.Elevation).FirstOrDefault();
                    return (abaixo ?? niveis.FirstOrDefault())?.Name ?? "—";
                }

                if (string.Equals(modo, "Automatico", StringComparison.OrdinalIgnoreCase))
                    return new PontoCaixaUi("Automatico", double.NaN, double.NaN, double.NaN,
                        "Automático: centro de carga dos shafts, na cota da cobertura/barrilete (calculado ao gerar o traçado).", "cobertura/barrilete");

                if (string.Equals(modo, "Clicar", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var vista = uidoc.ActiveView;
                        if (vista is not ViewPlan && vista is not View3D)
                            throw new InvalidOperationException("Abra no Revit a planta do pavimento da caixa d'água (ex.: Cobertura/Barrilete) ou uma vista 3D e clique em 'Clicar Ponto no Revit' de novo. A vista ativa não aceita clique de ponto.");
                        ownerWindow.Hide();
                        XYZ p = uidoc.Selection.PickPoint(
                            ObjectSnapTypes.Endpoints | ObjectSnapTypes.Midpoints | ObjectSnapTypes.Centers | ObjectSnapTypes.Intersections,
                            "Clique o ponto de saída da caixa d'água / início do barrilete (ESC cancela). A cota é a do nível da vista ativa:");
                        string nivel = (vista as ViewPlan)?.GenLevel?.Name ?? NivelDe(p.Z);
                        bool marcado = MarcadorCaixaAgua.Criar(doc, p);
                        return new PontoCaixaUi("Clicado", p.X * FtParaM, p.Y * FtParaM, p.Z * FtParaM,
                            "Ponto clicado no Revit" + (marcado ? " (cruz de marcação provisória criada no modelo; é removida ao gerar o traçado)" : "") + ".", nivel);
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return null; }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                    {
                        throw new InvalidOperationException("O Revit não permitiu clicar nesta vista. Use uma planta de pavimento (ou 3D com plano de trabalho definido) e tente de novo.");
                    }
                    finally { ownerWindow.Show(); }
                }

                if (string.Equals(modo, "Existente", StringComparison.OrdinalIgnoreCase))
                {
                    var scan = RevitNetworkExtractor.ScanReservoirsInDocument(doc);
                    var altas = scan.Reservoirs.Where(r => !r.IsLowerCistern).OrderByDescending(r => r.ElevationMeters).ToList();
                    if (altas.Count == 0)
                        throw new InvalidOperationException("Nenhuma caixa d'água (reservatório superior) foi encontrada no modelo. Use 'Clicar Ponto no Revit' ou 'Automático'.");

                    long escolhido = altas[0].ElementId;
                    if (altas.Count > 1)
                    {
                        try
                        {
                            ownerWindow.Hide();
                            var r = uidoc.Selection.PickObject(ObjectType.Element, new IdsSelectionFilter(altas.Select(a => a.ElementId)),
                                $"Há {altas.Count} reservatórios superiores: clique na caixa d'água que alimenta a rede:");
                            escolhido = r.ElementId.Value;
                        }
                        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return null; }
                        finally { ownerWindow.Show(); }
                    }

                    var fi = doc.GetElement(new ElementId(escolhido)) as FamilyInstance
                        ?? throw new InvalidOperationException("O elemento escolhido não é uma família de reservatório.");
                    XYZ? saida = null;
                    var conns = fi.MEPModel?.ConnectorManager?.Connectors;
                    if (conns != null)
                        foreach (Connector c in conns)
                            if (c.Domain == Domain.DomainPiping && (saida == null || c.Origin.Z < saida.Z)) saida = c.Origin;
                    string aviso = "";
                    if (saida == null)
                    {
                        var bb = fi.get_BoundingBox(null) ?? throw new InvalidOperationException("A caixa d'água não tem geometria.");
                        saida = new XYZ((bb.Min.X + bb.Max.X) / 2, (bb.Min.Y + bb.Max.Y) / 2, bb.Min.Z + 0.65);
                        aviso = " (sem conector de tubulação: saída estimada na base da caixa)";
                    }
                    string nome = $"{fi.Symbol?.FamilyName ?? "Caixa d'água"} ({fi.Name})";
                    return new PontoCaixaUi("Existente", saida.X * FtParaM, saida.Y * FtParaM, saida.Z * FtParaM,
                        $"Caixa existente: {nome}{aviso}.", NivelDe(saida.Z), escolhido);
                }

                throw new ArgumentException($"Modo de definição da caixa d'água desconhecido: '{modo}'.");
            });
        }

        public Task<List<string>> ListarBibliotecasAguaFria()
        {
            // Só lê pastas do disco (não toca no documento): dispensa o ExternalEvent.
            return Task.FromResult(BahrHidro.Revit.Services.CarregadorBibliotecaFabricante.ListarAguaFria().Select(b => b.Nome).ToList());
        }

        public Task<RevitBibliotecaCarregadaInfo> CarregarBibliotecaAguaFria(string nomeBiblioteca)
        {
            return _runner.RunAsync<RevitBibliotecaCarregadaInfo>(uiApp =>
            {
                var doc = uiApp.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                var r = BahrHidro.Revit.Services.CarregadorBibliotecaFabricante.Carregar(doc, nomeBiblioteca);
                return new RevitBibliotecaCarregadaInfo(r.Sucesso, r.Biblioteca, r.NomePipeType, r.NomeJoelhoLR, r.Status, r.Mensagem);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> DetectarEInserirBocaisAguaFria(string fonte, string? caminhoDwgExterno)
        {
            return _runner.RunAsync<RevitReconhecimentoGeometriaInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.DetectarEInserirBocais(uiApp, fonte, caminhoDwgExterno);
                return new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> EnsinarFormaAguaFria(string nomeForma, string tipoForma, string fonte, string? caminhoDwgExterno)
        {
            return _runner.RunAsync<RevitReconhecimentoGeometriaInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.EnsinarForma(uiApp, nomeForma, tipoForma, fonte, caminhoDwgExterno);
                return new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> EnsinarLinhasSelecionadasAguaFria(string nomeForma, string tipoForma)
        {
            return _runner.RunAsync<RevitReconhecimentoGeometriaInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.EnsinarLinhasSelecionadas(uiApp, nomeForma, tipoForma);
                return new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos);
            });
        }

        // Memória de formas: só lê/grava o JSON local (não toca no documento), dispensa o ExternalEvent.
        public Task<List<FormaAprendidaInfo>> ListarFormasAprendidasAguaFria()
        {
            var formas = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.ListarFormas(out string? erro);
            if (erro != null) return Task.FromException<List<FormaAprendidaInfo>>(new InvalidOperationException(erro));
            return Task.FromResult(formas.Select(f => new FormaAprendidaInfo(
                f.Id, f.Nome, string.IsNullOrWhiteSpace(f.Tipo) ? "—" : f.Tipo, f.Amostras, f.Validada,
                BahrHidro.Core.Recognition.MemoriaFormasStore.StatusValidacao(f),
                BahrHidro.Core.Recognition.MemoriaFormasStore.Descrever(f),
                string.Join("; ", f.Origens),
                BahrHidro.Core.Recognition.MemoriaFormasStore.DescreverDetalhado(f),
                PreviaUi(f.Previa), f.BaseInicial)).ToList());
        }

        private static List<PrimitivaPreviaInfo> PreviaUi(IEnumerable<BahrHidro.Core.Recognition.PrimitivaNorm>? prims) =>
            (prims ?? Enumerable.Empty<BahrHidro.Core.Recognition.PrimitivaNorm>()).Select(p => new PrimitivaPreviaInfo(p.T, p.V)).ToList();

        public Task<AnaliseFormasInfo> AnalisarFormasAguaFria(string fonte, string? caminhoDwgExterno)
        {
            return _runner.RunAsync<AnaliseFormasInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.AnalisarFormas(uiApp, fonte, caminhoDwgExterno);
                var dets = r.Deteccoes.Select(d => new DeteccaoFormaInfo(
                    d.Id, d.Titulo, d.Origem, d.Tratamento, d.Detalhe, d.FormaId, d.FormaNome, d.Similaridade, d.Reconhecida, d.Validada,
                    d.Motivo, d.Padrao, PreviaUi(d.Previa), PreviaUi(d.PreviaForma),
                    d.Criterios.Select(c => new CriterioSimilaridadeInfo(c.Nome, c.Valor, c.Peso, c.Detalhe)).ToList(),
                    d.XM, d.YM, d.ZM, d.TemParede, d.Selecionavel)).ToList();
                return new AnaliseFormasInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, dets);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> FocarDeteccaoAguaFria(string idDeteccao)
        {
            return _runner.RunAsync<RevitReconhecimentoGeometriaInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.FocarDeteccao(uiApp, idDeteccao);
                return new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> EnsinarDeteccaoAguaFria(string idDeteccao, string nomeForma, string tipoForma)
        {
            var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.EnsinarDeteccao(idDeteccao, nomeForma, tipoForma);
            return Task.FromResult(new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos));
        }

        public Task<RevitReconhecimentoGeometriaInfo> InserirBocaisDeteccoesAguaFria(IReadOnlyList<string> idsDeteccoes)
        {
            return _runner.RunAsync<RevitReconhecimentoGeometriaInfo>(uiApp =>
            {
                var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.InserirDeteccoes(uiApp, idsDeteccoes);
                return new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, r.Candidatos, r.Reconhecidos, r.Inseridos);
            });
        }

        public Task<RevitReconhecimentoGeometriaInfo> DefinirValidacaoFormaAguaFria(string id, bool validada)
        {
            var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.DefinirValidacaoForma(id, validada);
            return Task.FromResult(new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, 0, 0, 0));
        }

        public Task<RevitReconhecimentoGeometriaInfo> RemoverFormaAguaFria(string id)
        {
            var r = BahrHidro.Revit.Services.ReconhecedorGeometriaHidraulicaService.RemoverForma(id);
            return Task.FromResult(new RevitReconhecimentoGeometriaInfo(r.Sucesso, r.Mensagem, 0, 0, 0));
        }

        private sealed class OpcoesCarregarFamilia : IFamilyLoadOptions
        {
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues) { overwriteParameterValues = false; return true; }   // mantém a que já está no projeto
            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            { source = FamilySource.Family; overwriteParameterValues = false; return true; }
        }

        public Task<string> CarregarFamiliasNoProjeto(IReadOnlyList<string> caminhosRfa)
        {
            return _runner.RunAsync<string>(uiApp =>
            {
                var uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                var doc = uidoc.Document;
                int novas = 0, jaExistiam = 0;
                var falhas = new List<string>();
                var indicadas = new HashSet<long>();   // famílias que o usuário apontou agora: são as que o traçado deve usar
                using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Carregar famílias");
                tx.Start();
                foreach (var caminho in caminhosRfa)
                {
                    try
                    {
                        if (!System.IO.File.Exists(caminho) || !caminho.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                        { falhas.Add($"{System.IO.Path.GetFileName(caminho)}: não é um arquivo .rfa existente"); continue; }
                        bool carregou = doc.LoadFamily(caminho, new OpcoesCarregarFamilia(), out Family? famCarregada);
                        if (carregou) novas++; else jaExistiam++;
                        famCarregada ??= new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                            .FirstOrDefault(f => string.Equals(f.Name, System.IO.Path.GetFileNameWithoutExtension(caminho), StringComparison.OrdinalIgnoreCase));
                        if (famCarregada != null) indicadas.Add(famCarregada.Id.Value);
                    }
                    catch (System.Exception ex)
                    {
                        RelatorioOperacao.Registrar(ex, $"Família não carregada: {System.IO.Path.GetFileName(caminho)}");
                        falhas.Add($"{System.IO.Path.GetFileName(caminho)}: {ex.Message}");
                    }
                }
                // famílias .rfa só trazem PEÇAS: cria/vincula um tipo de tubo que as use (senão a lista continua só com "Default")
                string preparo = "";
                if (indicadas.Count > 0)
                {
                    try { preparo = PipeRoutingProfileService.PrepararAposCarga(doc, indicadas); }
                    catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, "Preparar tipo de tubo após carregar famílias"); preparo = "Não foi possível preparar o tipo de tubo: " + ex.Message; }
                }
                tx.ConfirmarOuFalhar();
                var texto = $"Famílias carregadas: {novas}. Já existiam no projeto: {jaExistiam}.";
                if (preparo.Length > 0) texto += "\n" + preparo;
                if (falhas.Count > 0) texto += $"\nNão carregadas ({falhas.Count}):\n• " + string.Join("\n• ", falhas);
                return texto;
            });
        }

        public Task<int> SelecionarTubosNoRevit(IReadOnlyList<long> elementIds)
        {
            return _runner.RunAsync(uiApp =>
            {
                var uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                var ids = elementIds.Select(i => new ElementId(i)).Where(id => uidoc.Document.GetElement(id) != null).ToList();
                uidoc.Selection.SetElementIds(ids);
                if (ids.Count > 0)
                {
                    try { uidoc.ShowElements(ids); } catch (System.Exception ex) { RelatorioOperacao.Registrar(ex); }
                }
                return ids.Count;
            });
        }

        public Task<Dictionary<string, int>> ImportAllSewerFixturesFromRevit()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            var contagem = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var fixtures = new FilteredElementCollector(_doc)
                .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (Element elem in fixtures)
            {
                string familia = (elem as FamilyInstance)?.Symbol?.FamilyName ?? "";
                string tipo = elem.Name ?? "";
                string categoria = MapearAparelhoEsgoto($"{familia} {tipo}");

                if (!string.IsNullOrEmpty(categoria))
                {
                    contagem[categoria] = contagem.TryGetValue(categoria, out int atual) ? atual + 1 : 1;
                }
            }

            return contagem;
        
            });
        }

        public Task<Dictionary<string, int>> ImportSewerFixturesFromRevit(Window ownerWindow)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            var contagem = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            try
            {
                ownerWindow.Hide();

                IList<Reference> refs = _uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new CategorySelectionFilter(BuiltInCategory.OST_PlumbingFixtures),
                    "Selecione os aparelhos sanitários do ramal de esgoto e clique em 'Concluir' na barra superior:");

                foreach (Reference r in refs)
                {
                    Element elem = _doc.GetElement(r);
                    if (elem == null) continue;

                    string familia = (elem as FamilyInstance)?.Symbol?.FamilyName ?? "";
                    string tipo = elem.Name ?? "";
                    string categoria = MapearAparelhoEsgoto($"{familia} {tipo}");

                    if (!string.IsNullOrEmpty(categoria))
                    {
                        contagem[categoria] = contagem.TryGetValue(categoria, out int atual) ? atual + 1 : 1;
                    }
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
            }
            finally
            {
                ownerWindow.Show();
            }

            return contagem;
        
            });
        }

        public Task<RevitRoofData?> CaptureAllRoofsFromRevit()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            var roofs = new FilteredElementCollector(_doc)
                .OfCategory(BuiltInCategory.OST_Roofs)
                .WhereElementIsNotElementType()
                .ToElements();

            if (roofs.Count == 0) return null;

            double areaTotalM2 = 0;
            double maiorLarguraM = 0;
            double maiorAlturaM = 0;

            foreach (Element roof in roofs)
            {
                Parameter? areaParam = roof.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
                if (areaParam != null && areaParam.HasValue)
                    areaTotalM2 += UnitUtils.ConvertFromInternalUnits(areaParam.AsDouble(), UnitTypeId.SquareMeters);

                BoundingBoxXYZ? bb = roof.get_BoundingBox(null);
                if (bb != null)
                {
                    double dx = UnitUtils.ConvertFromInternalUnits(bb.Max.X - bb.Min.X, UnitTypeId.Meters);
                    double dy = UnitUtils.ConvertFromInternalUnits(bb.Max.Y - bb.Min.Y, UnitTypeId.Meters);
                    double dz = UnitUtils.ConvertFromInternalUnits(bb.Max.Z - bb.Min.Z, UnitTypeId.Meters);
                    maiorLarguraM = Math.Max(maiorLarguraM, Math.Max(dx, dy));
                    maiorAlturaM = Math.Max(maiorAlturaM, dz);
                }
            }

            if (maiorLarguraM <= 0) maiorLarguraM = 10.0;
            double projM = areaTotalM2 > 0 ? Math.Round(areaTotalM2 / maiorLarguraM, 2) : 6.0;
            if (areaTotalM2 <= 0) areaTotalM2 = maiorLarguraM * projM;

            return new RevitRoofData(
                $"{roofs.Count} Cobertura(s) do Projeto",
                areaTotalM2,
                Math.Round(maiorLarguraM, 2),
                projM,
                Math.Round(maiorAlturaM, 2));
        
            });
        }

        public Task<RevitRoofData?> CaptureRoofFromRevit(Window ownerWindow)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            try
            {
                ownerWindow.Hide();

                Reference pickedRef = _uidoc.Selection.PickObject(
                    ObjectType.Element,
                    new CategorySelectionFilter(BuiltInCategory.OST_Roofs),
                    "Selecione o telhado / cobertura no modelo 3D:");

                Element roof = _doc.GetElement(pickedRef);
                if (roof == null) return null;

                double areaM2 = 0;
                Parameter? areaParam = roof.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
                if (areaParam != null && areaParam.HasValue)
                {
                    areaM2 = UnitUtils.ConvertFromInternalUnits(areaParam.AsDouble(), UnitTypeId.SquareMeters);
                }

                double widthM = 10.0;
                double projM = 6.0;
                double heightM = 1.0;

                BoundingBoxXYZ? bb = roof.get_BoundingBox(null);
                if (bb != null)
                {
                    double dx = UnitUtils.ConvertFromInternalUnits(bb.Max.X - bb.Min.X, UnitTypeId.Meters);
                    double dy = UnitUtils.ConvertFromInternalUnits(bb.Max.Y - bb.Min.Y, UnitTypeId.Meters);
                    double dz = UnitUtils.ConvertFromInternalUnits(bb.Max.Z - bb.Min.Z, UnitTypeId.Meters);

                    widthM = Math.Max(0.5, Math.Max(dx, dy));
                    double menorLado = Math.Max(0.5, Math.Min(dx, dy));
                    projM = areaM2 > 0 ? Math.Round(areaM2 / widthM, 2) : menorLado;
                    heightM = Math.Max(0.0, Math.Round(dz, 2));
                }

                if (areaM2 <= 0) areaM2 = widthM * projM;

                return new RevitRoofData(roof.Name, areaM2, Math.Round(widthM, 2), projM, heightM);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
            finally
            {
                ownerWindow.Show();
            }
        
            });
        }

        public Task<List<BahrHidro.Core.Catalog.TuboExistenteUi>> ListarTubosDoProjeto()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return CatalogoExistenteRevitService.ListarTubosDoProjeto(_doc);
            });
        }

        public Task<List<RevitJoelhoInfo>> ListarJoelhosDoProjeto()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return CatalogoJoelhosService.Listar(_doc);
            });
        }

        public Task<string> CatalogarJoelho(long pipeTypeId, long symbolId)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return CatalogoJoelhosService.Aplicar(_doc, pipeTypeId, symbolId);
            });
        }

        public Task<RevitTemplateRoutingOptions> GetRoutingTemplateOptions()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitAutoRouter.GetTemplateOptions(_doc);
        
            });
        }

        public Task<List<DetectedRoutingPoint>> DetectRoutingPointsFromModel(long? levelId)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitAutoRouter.DetectAllPoints(_doc, levelId);
        
            });
        }

        public Task<DetectedRoutingPoint?> PickManualRoutingPoint(Window ownerWindow, string fixtureCategory, long? levelId)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitAutoRouter.PickManualPoint(_uidoc, ownerWindow, fixtureCategory, levelId);
        
            });
        }

        public Task<(int TaggedCount, string Message)> TagPipesInActiveView()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitDocumentationGenerator.TagPipesInActiveView(_uidoc);
        
            });
        }

        public Task<ClashCheckSummaryResult> RunHydraulicClashCheck()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitClashAndSheetGenerator.RunHydraulicClashCheck(_doc);
        
            });
        }

        public Task<(int ViewsCreated, int TotalTagsPlaced, string Summary)> GenerateHydraulicWallElevations()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitDocumentationGenerator.GenerateHydraulicWallElevations(_uidoc);
        
            });
        }

        public Task<VisualAuditSummaryResult> ApplyHydraulicVisualAudit(NetworkCalculationResult result)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitVisualAuditManager.ApplyOverrides(_uidoc, result, new Dictionary<Guid, ElementId>());
        
            });
        }

        public Task<LsfPunchingAuditResult> AuditLsfStudPunching()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitLsfFabricationManager.RunLsfPunchingAudit(_doc);
        
            });
        }

        public Task<NetworkCleanupResult> CleanGeneratedNetwork()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitCleanupManager.CleanGeneratedNetwork(_uidoc);
            });
        }

        public Task<SpatialCacheStatsResult> RebuildSpatialCache()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitSpatialCache.RebuildAndGetStats(_doc);
            });
        }

        public Task<MultilevelRiserResult> GenerateMultilevelRisers()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitMultilevelRiserManager.GenerateMultilevelRisers(_doc);
        
            });
        }

        public Task<(int ViewsAnnotated, int CalloutsPlaced, string Summary)> ApplyFabricationCoordinatesToElevations()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitLsfFabricationManager.ApplyFabricationCoordinatesToElevations(_uidoc);
        
            });
        }

        public Task<(int ClearedCount, string Summary)> ClearHydraulicVisualAudit()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitVisualAuditManager.ClearOverrides(_uidoc);
        
            });
        }

        public Task<(int DeletedCount, string Summary)> ClearGeneratedRouting(string disciplineMode)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitDocumentationGenerator.ClearGeneratedRouting(_doc, disciplineMode);
        
            });
        }

        public Task<SheetGenerationResult> GenerateHydraulicSheets()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            var info = GetProjectInfoCore();
            return RevitClashAndSheetGenerator.GenerateHydraulicSheets(_uidoc, info.ProjectName);
        
            });
        }

        public Task<(int ViewsCreated, int TotalTagsPlaced, string Summary)> GenerateWetZoneIsometricViews()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitDocumentationGenerator.GenerateWetZoneIsometricViews(_uidoc);
        
            });
        }

        public Task<BimMaterialTakeoff> ExtractBomFromRevit(string projectName, double wasteMarginPercent)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitBomExtractor.ExtractFromDocument(_doc, projectName, wasteMarginPercent);
        
            });
        }

        public Task<RevitAutoRoutingResult> ExecuteAutomaticPipeRouting(RevitAutoRoutingRequest request)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            return RevitAutoRouter.ExecuteRouting(_doc, request);
        
            });
        }

        public Task<RevitPopulationEstimate> EstimateBuildingPopulation()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
            var rooms = new FilteredElementCollector(_doc)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .OfType<Room>()
                .Where(r => r.Area > 0)
                .ToList();

            if (rooms.Count == 0)
            {
                return new RevitPopulationEstimate(
                    5, 0, 0,
                    "Nenhum ambiente (Room) inserido no modelo Revit. Mantida estimativa padrão de 5 pessoas.");
            }

            int dormitorios = 0;
            foreach (Room room in rooms)
            {
                string nomeNorm = RemoverAcentos(room.Name ?? "").ToLowerInvariant();
                if (nomeNorm.Contains("quarto") ||
                    nomeNorm.Contains("dormitorio") ||
                    nomeNorm.Contains("suite") ||
                    nomeNorm.Contains("bedroom"))
                {
                    dormitorios++;
                }
            }

            int pessoas = dormitorios > 0 ? dormitorios * 2 : Math.Max(2, rooms.Count);
            string resumo = dormitorios > 0
                ? $"Encontrados {dormitorios} dormitório(s)/suíte(s) em {rooms.Count} ambiente(s) do projeto.\nPopulação estimada (NBR 5626 — 2 pessoas/dormitório): {pessoas} pessoas."
                : $"Encontrados {rooms.Count} ambiente(s) no modelo (sem dormitórios nomeados).\nPopulação estimada: {pessoas} pessoas.";

            return new RevitPopulationEstimate(pessoas, dormitorios, rooms.Count, resumo);
        
            });
        }

        private static string MapearAparelhoEsgoto(string nomeBruto)
        {
            // Auditoria C10: nomes da Tabela 3 da NBR 8160 (fonte única no Core), classificação por
            // palavras inteiras. Ralos/caixas sifonadas retornam vazio: não são aparelhos com UHC próprias.
            return BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.ClassificarAparelho(nomeBruto)?.Nome ?? "";
        }

        private static string RemoverAcentos(string texto)
        {
            var normalized = texto.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private sealed class CategorySelectionFilter : ISelectionFilter
        {
            private readonly BuiltInCategory _category;
            public CategorySelectionFilter(BuiltInCategory category) => _category = category;
            public bool AllowElement(Element elem) => elem?.Category != null && elem.Category.Id.Value == (long)_category;
            public bool AllowReference(Reference reference, XYZ position) => false;
        }
    
        internal RevitBimBridge(UIApplication uiApp)
        {
            _runner = null!;
            if (uiApp.ActiveUIDocument != null)
            {
                _uidoc = uiApp.ActiveUIDocument;
                _doc = _uidoc.Document;
            }
        }

        internal VisualAuditSummaryResult ExecuteVisualAuditSync()
        {
            if (_doc == null)
                throw new InvalidOperationException("Abra um projeto no Revit antes de executar a auditoria.");
            NetworkCalculationResult result = default!;
            return RevitVisualAuditManager.ApplyOverrides(_uidoc, result, new Dictionary<Guid, ElementId>());
        }

        internal SheetGenerationResult ExecuteSheetGenerationSync()
        {
            if (_uidoc == null || _doc == null)
                throw new InvalidOperationException("Abra um projeto no Revit antes de gerar as pranchas.");

            var info = GetProjectInfoCore();
            return RevitClashAndSheetGenerator.GenerateHydraulicSheets(_uidoc, info.ProjectName);
        }


        public Task<string> RunOrderedFullAutomationAsync()
        {
            return _runner.RunAsync(uiApp =>
            {
                var doc = uiApp.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Abra um projeto no Revit.");
                var pipes = SmartHydraulicRoutingEngine.GenerateOrthogonalLsfNetwork(doc);
                ActivateViewSafe(uiApp.ActiveUIDocument, LsfPanelElevationGenerator.View3DCombinedName);
                return $"Sequência completa (1º Água Fria → 2º Água Quente → 3º Esgoto) concluída! {pipes.Count} trechos gerados + 4 Vistas 3D ao Vivo + Seção Geral.";
            });
        }

        public Task<string> RunColdWaterOnlyAsync()
        {
            return _runner.RunAsync(uiApp =>
            {
                var doc = uiApp.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Abra um projeto no Revit.");
                var pipes = SmartHydraulicRoutingEngine.GenerateColdWaterOnly(doc);
                ActivateViewSafe(uiApp.ActiveUIDocument, LsfPanelElevationGenerator.View3DColdWaterName);
                return $"1º Água Fria (NBR 5626) concluída: {pipes.Count} trechos gerados. Vista '{LsfPanelElevationGenerator.View3DColdWaterName}' ativada.";
            });
        }

        public Task<string> RunHotWaterOnlyAsync()
        {
            return _runner.RunAsync(uiApp =>
            {
                var doc = uiApp.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Abra um projeto no Revit.");
                var pipes = SmartHydraulicRoutingEngine.GenerateHotWaterOnly(doc);
                ActivateViewSafe(uiApp.ActiveUIDocument, LsfPanelElevationGenerator.View3DHotWaterName);
                return $"2º Água Quente Isolada (NBR 5626:2020) concluída: {pipes.Count} trechos gerados. Vista '{LsfPanelElevationGenerator.View3DHotWaterName}' ativada.";
            });
        }

        public Task<string> RunSanitaryOnlyAsync()
        {
            return _runner.RunAsync(uiApp =>
            {
                var doc = uiApp.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Abra um projeto no Revit.");
                var pipes = SanitarySewerRoutingEngine.GenerateSanitaryNetworkOnly(doc, out var rep);
                ActivateViewSafe(uiApp.ActiveUIDocument, LsfPanelElevationGenerator.View3DSanitaryName);
                return $"3º Esgoto & Ventilação (NBR 8160) concluído: {pipes.Count} trechos ({rep.TotalUhc} UHC, Subcoletor DN{(int)rep.MaxCollectorDnMm}). Vista '{LsfPanelElevationGenerator.View3DSanitaryName}' ativada.";
            });
        }

        public Task<string> OpenLiveViewByNameAsync(string viewName)
        {
            return _runner.RunAsync(uiApp =>
            {
                var uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Abra um projeto no Revit.");
                bool ok = ActivateViewSafe(uidoc, viewName);
                return ok
                    ? $"Vista '{viewName}' aberta ao vivo no Revit."
                    : $"Vista '{viewName}' ainda não foi gerada. Execute o traçado 3D primeiro.";
            });
        }

        private static bool ActivateViewSafe(UIDocument? uidoc, string viewName)
        {
            if (uidoc?.Document == null) return false;
            var target = new FilteredElementCollector(uidoc.Document)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name.Equals(viewName, StringComparison.OrdinalIgnoreCase));
            if (target == null) return false;
            if (target is View3D v3d && v3d.DetailLevel != ViewDetailLevel.Fine)
            {
                // Vista 3D do SmartHidro sempre em Detalhe Fino (evita tubos deformados/linhas).
                try
                {
                    using var txFino = SmartHidroTransacoes.Criar(uidoc.Document, "Smart Hidro - Detalhe Fino 3D");
                    txFino.Start();
                    v3d.DetailLevel = ViewDetailLevel.Fine;
                    txFino.Commit();
                }
                catch (Exception exFino) { RelatorioOperacao.Registrar(exFino); }
            }
            uidoc.ActiveView = target;
            return true;
        }

        public Task<Sewer3DCalculationResult> CalculateAndApplySewer3D()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (res, _) = RevitSewer3DProcessor.CalculateAndApplySewer3D(_doc);
                return res;
            });
        }

        public Task<VerticalRiserSchematicResult> GenerateVerticalRiserSchematic()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (res, viewId) = RevitSewer3DProcessor.GenerateVerticalRiserSchematic(_doc);
                if (_doc.GetElement(viewId) is View schematicView)
                {
                    _uidoc.ActiveView = schematicView;
                }
                return res;
            });
        }

        public Task<Executive3DDocResult> GenerateIsometricsAndAbntSheet(bool createIsometrics, bool createAbntSheet, bool createNativeSchedules = true, bool createIsometrics2D = true)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (res, viewId) = RevitDocumentation3DProcessor.GenerateIsometricsAndAbntSheet(_doc, createIsometrics, createAbntSheet, createNativeSchedules, createIsometrics2D);
                if (viewId != ElementId.InvalidElementId && _doc.GetElement(viewId) is View targetView)
                {
                    _uidoc.ActiveView = targetView;
                }
                return res;
            });
        }

        public Task<ClashAudit3DResult> RunStructuralAndLsfClashAudit()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (res, viewId) = RevitAdvanced3DAuditProcessor.RunStructuralAndLsfClashAudit(_doc);
                if (viewId != ElementId.InvalidElementId && _doc.GetElement(viewId) is View targetView)
                    _uidoc.ActiveView = targetView;
                return res;
            });
        }

        public Task FocusElementIn3DView(long elementId)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var id = new ElementId(elementId);
                if (_doc.GetElement(id) != null)
                {
                    _uidoc.Selection.SetElementIds(new List<ElementId> { id });
                    _uidoc.ShowElements(id);
                }
                return true;
            });
        }

        public Task<HydraulicDiagnostic3DResult> ApplyHydraulicDiagnosticColorMap(BahrHidro.Core.Hydraulic.Network.NetworkCalculationResult? coldWaterResult)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (res, viewId) = RevitAdvanced3DAuditProcessor.ApplyHydraulicDiagnosticColorMap(_doc, coldWaterResult);
                if (viewId != ElementId.InvalidElementId && _doc.GetElement(viewId) is View targetView)
                    _uidoc.ActiveView = targetView;
                return res;
            });
        }

        public Task<string> ExtractSpatialWetAreaJson()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitAdvanced3DAuditProcessor.ExtractSpatialWetAreaJson(_doc);
            });
        }

        public Task<int> ExecuteAutoRoutingPlanJson(string planJson)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitAdvanced3DAuditProcessor.ExecuteAutoRoutingPlanJson(_doc, planJson);
            });
        }

        public Task<EquipmentPlacement3DResult> PlaceReservoirsIn3D(BahrHidro.Core.Hydraulic.Pumping.ReservoirPumpingResult res)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (result, ids) = RevitParametricEquipmentPlacer.PlaceReservoirsIn3D(_doc, res);
                if (ids.Count > 0)
                {
                    _uidoc.Selection.SetElementIds(ids);
                    _uidoc.ShowElements(ids);
                }
                return result;
            });
        }

        public Task<EquipmentPlacement3DResult> PlaceSewageTreatmentTrainIn3D(BahrHidro.Core.Hydraulic.SewageTreatment.SewageTreatmentResult res)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                var (result, ids) = RevitParametricEquipmentPlacer.PlaceSewageTreatmentTrainIn3D(_doc, res);
                if (ids.Count > 0)
                {
                    _uidoc.Selection.SetElementIds(ids);
                    _uidoc.ShowElements(ids);
                }
                return result;
            });
        }

        public Task<TemplateCalibrationAuditResult> RunTemplateCalibrationAudit()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitTemplateCalibrationAuditor.RunAudit(_doc);
            });
        }

        public Task<string> AutoFixTemplateBasics()
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;
                return RevitTemplateCalibrationAuditor.AutoFixTemplateBasics(_doc);
            });
        }

        public Task<List<RevitFamilySymbolItem>> ListarTiposFamiliaPorFiltro(string categoriaFiltro)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;

                var allSymbols = new FilteredElementCollector(_doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .Where(fs => fs.Family != null && fs.Category != null)
                    .ToList();

                string[] keywords = categoriaFiltro?.ToLowerInvariant() switch
                {
                    "reservatorio" => new[] { "reservat", "caixa", "cisterna", "tanque", "tank", "agua", "água" },
                    "bomba" => new[] { "bomba", "pressuriz", "pump", "recalque", "grundfos", "rowa", "komeco", "schneider", "syllent", "dancor", "thebe", "lorenzetti", "texius", "motobomba" },
                    "esgoto" => new[] { "esgoto", "sifonad", "gordura", "inspec", "inspeç", "fossa", "filtro", "sumidouro", "sanit", "caixa", "ralo", "vaso", "lavat", "pia", "tanque", "ventil" },
                    _ => Array.Empty<string>()
                };

                bool CategoryAllowed(FamilySymbol fs)
                {
                    long catId = fs.Category.Id.Value;
                    return catId == (long)BuiltInCategory.OST_PlumbingFixtures ||
                           catId == (long)BuiltInCategory.OST_MechanicalEquipment ||
                           catId == (long)BuiltInCategory.OST_PipeAccessory ||
                           catId == (long)BuiltInCategory.OST_GenericModel;
                }

                var allowed = allSymbols.Where(CategoryAllowed).ToList();
                var matched = keywords.Length > 0
                    ? allowed.Where(fs =>
                        keywords.Any(k =>
                            fs.FamilyName.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                            fs.Name.Contains(k, StringComparison.OrdinalIgnoreCase))).ToList()
                    : allowed;

                var finalSet = matched.Count > 0 ? matched : allowed;

                return finalSet
                    .Select(fs => new RevitFamilySymbolItem(
                        fs.Id.Value,
                        fs.Family.Id.Value,
                        fs.FamilyName,
                        fs.Name,
                        fs.Category?.Name ?? "Família"))
                    .OrderBy(i => i.FamilyName)
                    .ThenBy(i => i.TypeName)
                    .ToList();
            });
        }

        public Task<EquipmentPlacement3DResult> InserirFamiliaNoPonto3D(Window ownerWindow, long symbolId, string? observacao = null)
        {
            return _runner.RunAsync(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;

                var symbol = _doc.GetElement(new ElementId(symbolId)) as FamilySymbol
                    ?? throw new InvalidOperationException("Tipo de família selecionado não encontrado no projeto.");

                XYZ picked;
                try
                {
                    ownerWindow.Hide();

                    if (_doc.ActiveView.SketchPlane == null)
                    {
                        using var txPlane = SmartHidroTransacoes.Criar(_doc, "Smart Hidro - Plano de Trabalho");
                        txPlane.Start();
                        double zPlane = _doc.ActiveView.GenLevel?.Elevation ?? 0.0;
                        var plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, zPlane));
                        _doc.ActiveView.SketchPlane = SketchPlane.Create(_doc, plane);
                        txPlane.ConfirmarOuFalhar();
                    }

                    picked = _uidoc.Selection.PickPoint($"Clique no local para inserir '{symbol.FamilyName} : {symbol.Name}':");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return new EquipmentPlacement3DResult(0, "Inserção cancelada pelo usuário.");
                }
                finally
                {
                    ownerWindow.Show();
                    ownerWindow.Activate();
                }

                var levels = new FilteredElementCollector(_doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => Math.Abs(l.Elevation - picked.Z))
                    .ToList();

                Level targetLevel = _doc.ActiveView.GenLevel
                    ?? levels.FirstOrDefault()
                    ?? throw new InvalidOperationException("Nenhum nível encontrado no projeto.");

                ElementId createdId;
                using (var tx = SmartHidroTransacoes.Criar(_doc, $"Smart Hidro - Inserir {symbol.FamilyName}"))
                {
                    tx.Start();
                    if (!symbol.IsActive)
                    {
                        symbol.Activate();
                        _doc.Regenerate();
                    }

                    FamilyInstance inst = _doc.Create.NewFamilyInstance(
                        picked,
                        symbol,
                        targetLevel,
                        Autodesk.Revit.DB.Structure.StructuralType.NonStructural);

                    if (!string.IsNullOrWhiteSpace(observacao))
                    {
                        try { inst.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(observacao); }
                        catch (System.Exception ex) { RelatorioOperacao.Registrar(ex); }
                    }

                    createdId = inst.Id;
                    tx.ConfirmarOuFalhar();
                }

                _uidoc.Selection.SetElementIds(new List<ElementId> { createdId });
                try { _uidoc.ShowElements(createdId); } catch (System.Exception ex) { RelatorioOperacao.Registrar(ex); }

                return new EquipmentPlacement3DResult(
                    1,
                    $"Família '{symbol.FamilyName} : {symbol.Name}' inserida no nível '{targetLevel.Name}' (ID {createdId.Value}).");
            });
        }

        public Task<RevitSewerManualPickResult?> ApontarTuboOuPontoEsgoto(Window ownerWindow, string finalidadeDescricao)
        {
            return _runner.RunAsync<RevitSewerManualPickResult?>(uiApp =>
            {
                _uidoc = uiApp.ActiveUIDocument ?? throw new InvalidOperationException("Nenhum projeto aberto no Revit.");
                _doc = _uidoc.Document;

                try
                {
                    ownerWindow.Hide();

                    try
                    {
                        Reference pickedRef = _uidoc.Selection.PickObject(
                            Autodesk.Revit.UI.Selection.ObjectType.Element,
                            $"Selecione o tubo/elemento para '{finalidadeDescricao}' (ou pressione ESC para clicar um ponto livre):");

                        Element el = _doc.GetElement(pickedRef);
                        XYZ pt = XYZ.Zero;
                        if (el.Location is LocationCurve lc)
                            pt = lc.Curve.Evaluate(0.5, true);
                        else if (el.Location is LocationPoint lp)
                            pt = lp.Point;
                        else if (el.get_BoundingBox(null) is BoundingBoxXYZ bb)
                            pt = (bb.Min + bb.Max) * 0.5;

                        return new RevitSewerManualPickResult(
                            el.Id.Value,
                            $"{el.Name} ({el.Category?.Name ?? "Elemento"})",
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.X, UnitTypeId.Meters), 3),
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Y, UnitTypeId.Meters), 3),
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Z, UnitTypeId.Meters), 3));
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        if (_doc.ActiveView.SketchPlane == null)
                        {
                            using var txPlane = SmartHidroTransacoes.Criar(_doc, "Smart Hidro - Plano de Trabalho Esgoto");
                            txPlane.Start();
                            double zPlane = _doc.ActiveView.GenLevel?.Elevation ?? 0.0;
                            var plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, zPlane));
                            _doc.ActiveView.SketchPlane = SketchPlane.Create(_doc, plane);
                            txPlane.ConfirmarOuFalhar();
                        }

                        XYZ pt = _uidoc.Selection.PickPoint($"Clique no ponto de início do trecho '{finalidadeDescricao}' (ESC para cancelar):");
                        return new RevitSewerManualPickResult(
                            null,
                            "Ponto manual na vista",
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.X, UnitTypeId.Meters), 3),
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Y, UnitTypeId.Meters), 3),
                            Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Z, UnitTypeId.Meters), 3));
                    }
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return null;
                }
                finally
                {
                    ownerWindow.Show();
                    ownerWindow.Activate();
                }
            });
        }
}
}
