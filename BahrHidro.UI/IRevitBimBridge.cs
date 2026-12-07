using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Windows;
using BahrHidro.Core.Hydraulic.Network;
using BahrHidro.Core.Reporting;

namespace BahrHidro.UI
{
        public sealed record RevitReservoirElementInfo(
        long ElementId,
        string Name,
        double ElevationMeters,
        double ModeledVolumeLiters,
        bool IsLowerCistern);

    public sealed record RevitReservoirScanResult(
        List<RevitReservoirElementInfo> Reservoirs,
        bool HasStreetFeedPipe,
        double StreetFeedLowestElevationMeters,
        string Summary);

    public sealed record RevitNetworkImportData(
        HydraulicNetwork Network,
        Dictionary<Guid, double> OriginalDiametersMm,
        string Summary = "",
        List<string>? SubNetworkOptions = null,
        int SelectedSubNetworkIndex = 0,
        bool IsStreetFeedNetwork = false,
        double SuggestedInletPressureMca = 0.0,
        Dictionary<Guid, List<long>>? PipeIdsBySegment = null,
        Dictionary<Guid, string>? SystemBySegment = null);

    public sealed record RevitRoofData(
        string RoofName,
        double AreaM2,
        double WidthMeters,
        double ProjectionMeters,
        double HeightMeters);

    public sealed record RevitPopulationEstimate(
        int EstimatedPeople,
        int BedroomCount,
        int TotalRoomsCount,
        string Summary);

    public sealed record RevitLookupItem(long Id, string Name);

    public sealed record RevitJoelhoInfo(long Id, string Familia, string Tipo, double? AnguloGraus, List<string> TiposDeTuboQueUsam);

    public sealed record RevitLevelLookupItem(long Id, string Name, double ElevationMeters);

    public sealed record RevitTemplateRoutingOptions(
        List<RevitLookupItem> PipeTypes,
        List<RevitLookupItem> PipingSystemTypes,
        List<RevitLevelLookupItem> Levels);

    public sealed class DetectedRoutingPoint
    {
        public bool IsSelected { get; set; } = true;
        public string Name { get; set; } = "";
        public string FixtureCategory { get; set; } = "";
        public string SourceType { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double BaseZ { get; set; }
        public double PointHeightMeters { get; set; } = 0.60;
        public double OutwardDirX { get; set; } = 0.0;
        public double OutwardDirY { get; set; } = 1.0;
        public double Weight { get; set; } = 0.4;
        public long? HostElementId { get; set; }
        public string CoordinatesDisplay => $"X:{X:F2} Y:{Y:F2}";
    }

    public sealed record RevitAutoRoutingRequest(
        string DisciplineMode,
        long PipeTypeId,
        long PipingSystemTypeId,
        long? LevelId,
        bool RouteFromAbove,
        double TrunkOffsetMeters,
        double InitialDiameterMm,
        bool AvoidSteelFrameClashes,
        bool InsertValvesAutomatically,
        List<DetectedRoutingPoint> Points,
        bool UsarMotorCore = true,
        string ModoDistribuicao = "Automatico",
        PontoCaixaUi? PontoCaixa = null);

    /// <summary>
    /// Ponto da caixa d'água definido na UI. Modo: "Clicado" (PickPoint), "Existente" (família do projeto) ou "Automatico"
    /// (centro de carga, calculado no traçado — coordenadas NaN). Coordenadas em metros, sistema do projeto.
    /// </summary>
    public sealed record PontoCaixaUi(string Modo, double XM, double YM, double ZM, string Descricao, string NivelNome, long? ElementId = null)
    {
        public bool TemCoordenadas => double.IsFinite(XM) && double.IsFinite(YM) && double.IsFinite(ZM);
    }

    public sealed record RevitAutoRoutingResult(
        int FixturesConnected,
        int PipesCreated,
        int FittingsCreated,
        int SteelClashesAvoided,
        double TotalLengthMeters,
        string Summary,
        List<string> Logs);

    public sealed record ClashCheckSummaryResult(
        int TotalElementsChecked,
        int ClashesFound,
        string Summary,
        List<string> ClashDetails);

    public sealed record SheetGenerationResult(
        int SheetsCreated,
        int ViewportsPlaced,
        string Summary);

    public sealed record VisualAuditSummaryResult(
        int ApprovedCount,
        int HighVelocityCount,
        int LowPressureCount,
        string Summary);

    public sealed record LsfPunchingAuditResult(
        int TotalHoles,
        int ApprovedHoles,
        int WarningHoles,
        string Summary,
        List<string> HoleDetails);

    public sealed record MultilevelRiserResult(
        int RisersCreated,
        int LevelsConnected,
        int PipesCreated,
        int FittingsCreated,
        int ClashesAvoided,
        string Summary,
        List<string> Details);

    public sealed record SpatialCacheStatsResult(
        int StudsIndexed,
        int WallsIndexed,
        int ObstaclesIndexed,
        double ElapsedMs,
        bool WasCacheHit,
        string Summary);

    public sealed record NetworkCleanupResult(
        int PipesDeleted,
        int FittingsDeleted,
        int ViewsDeleted,
        string Summary);

    public sealed record Sewer3DRiserSummary(
        string RiserName,
        string Classification,
        int AccumulatedUhc,
        int DiameterMm,
        double SlopePercent,
        double HeightMeters);

    public sealed record Sewer3DCalculationResult(
        int PipesAnalyzed,
        int PipesUpdated,
        int FixturesDetected,
        int TotalUhc,
        int MainCollectorDiameterMm,
        double MainCollectorSlopePercent,
        string Summary,
        List<Sewer3DRiserSummary> Risers);

    public sealed record VerticalRiserSchematicResult(
        string ViewName,
        int RisersDrawn,
        int LevelsDrawn,
        string Summary);

    public sealed record Executive3DDocResult(
        int IsometricViewsCreated,
        int TagsPlaced,
        string SheetNumber,
        string Summary,
        int SchedulesCreated = 0,
        int Isometric2DViewsCreated = 0);

    public sealed record ClashItem3DInfo(
        int Index,
        long PipeElementId,
        string PipeSystem,
        int DiameterMm,
        string StructuralCategory,
        string StructuralElementName,
        string SourceModel,
        string LevelName,
        double ElevationMeters,
        string RecommendedSleeve);

    public sealed record ClashAudit3DResult(
        int PipesAnalyzed,
        int StructuralElementsScanned,
        int ClashesFound,
        List<ClashItem3DInfo> Clashes,
        string Summary);

    public sealed record HydraulicDiagnostic3DResult(
        int CompliantPipes,
        int HighVelocityPipes,
        int CriticalPressurePipes,
        string Summary);

    public sealed record EquipmentPlacement3DResult(
        int ElementsCreated,
        string Summary);

    public sealed record TemplateCheckItem(
        string Category,
        string ItemName,
        string Status,
        string CurrentState,
        string Recommendation);

    public sealed record TemplateCalibrationAuditResult(
        int ReadinessPercent,
        string OverallBadge,
        string Summary,
        List<TemplateCheckItem> Items);

    public sealed record RevitFamilySymbolItem(
        long SymbolId,
        long FamilyId,
        string FamilyName,
        string TypeName,
        string CategoryName)
    {
        public string DisplayName => $"{FamilyName} : {TypeName}";
    }

    public sealed record RevitSewerManualPickResult(
        long? ElementId,
        string ElementDescription,
        double XM,
        double YM,
        double ZM);

    /// <summary>Resultado do carregamento de uma biblioteca de fabricante (PipeType Soldável + Joelho 90° Soldável LR).</summary>
    public sealed record RevitBibliotecaCarregadaInfo(
        bool Sucesso, string Biblioteca, string NomePipeType, string NomeJoelhoLR, string Status, string Mensagem);

    /// <summary>Resultado do reconhecimento geométrico de bocais / ensino de forma. <c>Mensagem</c> é o texto explicativo completo.</summary>
    public sealed record RevitReconhecimentoGeometriaInfo(bool Sucesso, string Mensagem, int Candidatos, int Reconhecidos, int Inseridos);

    /// <summary>Forma da memória de formas (aba "Formas Aprendidas"). <c>Descricao</c> resume o padrão; <c>Detalhe</c> o explica por extenso.</summary>
    public sealed record FormaAprendidaInfo(
        string Id, string Nome, string Tipo, int Amostras, bool Validada, string Status, string Descricao, string Origens, string Detalhe = "",
        IReadOnlyList<PrimitivaPreviaInfo>? Previa = null, bool BaseInicial = false);

    /// <summary>Primitiva do desenho normalizado (centro na origem, maior eixo em X, unidade = meia-diagonal): T = "L" (V = x1,y1,x2,y2), "C" (V = cx,cy,r) ou "A" (V = x,y,x,y,... pontos).</summary>
    public sealed record PrimitivaPreviaInfo(string T, double[] V);

    /// <summary>Critério da comparação de padrão (valor 0–1 e peso) exibido na janela de revisão.</summary>
    public sealed record CriterioSimilaridadeInfo(string Nome, double Valor, double Peso, string Detalhe);

    /// <summary>Forma lida na planta e o que a memória achou dela. <c>Previa</c> é o desenho lido; <c>PreviaFormaAprendida</c>, o da forma comparada.</summary>
    public sealed record DeteccaoFormaInfo(
        string Id, string Titulo, string Origem, string Tratamento, string Detalhe,
        string FormaId, string FormaNome, double Similaridade, bool Reconhecida, bool Validada,
        string Motivo, string Padrao,
        IReadOnlyList<PrimitivaPreviaInfo> Previa, IReadOnlyList<PrimitivaPreviaInfo> PreviaFormaAprendida,
        IReadOnlyList<CriterioSimilaridadeInfo> Criterios,
        double XM, double YM, double ZM, bool TemParede, bool Selecionavel);

    public sealed record AnaliseFormasInfo(bool Sucesso, string Mensagem, int Candidatos, int Reconhecidos, IReadOnlyList<DeteccaoFormaInfo> Deteccoes);

    public interface IRevitBimBridge
    {
        /// <summary>Seleciona e enquadra no Revit os tubos (ElementIds) de uma linha da tabela de dimensionamento.</summary>
        Task<int> SelecionarTubosNoRevit(IReadOnlyList<long> elementIds);
        /// <summary>Define o ponto da caixa d'água: modo "Clicar" (PickPoint), "Existente" (detecta/clica a família) ou "Automatico". Retorna null se o usuário cancelar.</summary>
        Task<PontoCaixaUi?> DefinirPontoCaixaAgua(Window ownerWindow, string modo);

        /// <summary>Carrega arquivos de família (.rfa) no projeto aberto. Famílias já existentes são mantidas. Devolve o resumo para exibir.</summary>
        Task<string> CarregarFamiliasNoProjeto(IReadOnlyList<string> caminhosRfa);
        /// <summary>Resumo da última aplicação do dimensionamento no modelo (peças reconstruídas, marcas, tags).</summary>
        string UltimoResumoAplicacao { get; }
        Task<RevitNetworkImportData> ImportNetworkAutomaticallyFromRevit(int subNetworkIndex = -1, double streetPressureMca = 15.0);
        Task<RevitReservoirScanResult> ScanReservoirsAndStreetFeed();Task ImportNetworkFromRevit(Window ownerWindow, Action<RevitNetworkImportData> onNetworkImported);Task<int> ApplyDiametersToRevit(NetworkCalculationResult result);Task<(string ProjectName, string ClientName, string Address, string Author)> GetProjectInfo();Task SaveProjectInfo(string projectName, string clientName, string address, string author);Task<string> GetModelOverviewSummary();Task<Dictionary<string, int>> ImportAllSewerFixturesFromRevit();Task<Dictionary<string, int>> ImportSewerFixturesFromRevit(Window ownerWindow);Task<RevitRoofData?> CaptureAllRoofsFromRevit();Task<RevitRoofData?> CaptureRoofFromRevit(Window ownerWindow);Task<RevitPopulationEstimate> EstimateBuildingPopulation();Task<RevitTemplateRoutingOptions> GetRoutingTemplateOptions();Task<List<DetectedRoutingPoint>> DetectRoutingPointsFromModel(long? levelId);Task<DetectedRoutingPoint?> PickManualRoutingPoint(Window ownerWindow, string fixtureCategory, long? levelId);Task<RevitAutoRoutingResult> ExecuteAutomaticPipeRouting(RevitAutoRoutingRequest request);Task<BimMaterialTakeoff> ExtractBomFromRevit(string projectName, double wasteMarginPercent);Task<(int TaggedCount, string Message)> TagPipesInActiveView();Task<(int ViewsCreated, int TotalTagsPlaced, string Summary)> GenerateWetZoneIsometricViews();Task<ClashCheckSummaryResult> RunHydraulicClashCheck();Task<SheetGenerationResult> GenerateHydraulicSheets();Task<(int ViewsCreated, int TotalTagsPlaced, string Summary)> GenerateHydraulicWallElevations();Task<(int DeletedCount, string Summary)> ClearGeneratedRouting(string disciplineMode);Task<VisualAuditSummaryResult> ApplyHydraulicVisualAudit(NetworkCalculationResult result);Task<(int ClearedCount, string Summary)> ClearHydraulicVisualAudit();Task<LsfPunchingAuditResult> AuditLsfStudPunching();Task<(int ViewsAnnotated, int CalloutsPlaced, string Summary)> ApplyFabricationCoordinatesToElevations();Task<MultilevelRiserResult> GenerateMultilevelRisers();
Task<SpatialCacheStatsResult> RebuildSpatialCache();
Task<NetworkCleanupResult> CleanGeneratedNetwork();
    
        Task<string> RunOrderedFullAutomationAsync();
        Task<string> RunColdWaterOnlyAsync();
        Task<string> RunHotWaterOnlyAsync();
        Task<string> RunSanitaryOnlyAsync();
        Task<string> OpenLiveViewByNameAsync(string viewName);
        Task<Sewer3DCalculationResult> CalculateAndApplySewer3D();
        Task<VerticalRiserSchematicResult> GenerateVerticalRiserSchematic();
        Task<Executive3DDocResult> GenerateIsometricsAndAbntSheet(bool createIsometrics, bool createAbntSheet, bool createNativeSchedules = true, bool createIsometrics2D = true);
        Task<ClashAudit3DResult> RunStructuralAndLsfClashAudit();
        Task FocusElementIn3DView(long elementId);
        Task<HydraulicDiagnostic3DResult> ApplyHydraulicDiagnosticColorMap(BahrHidro.Core.Hydraulic.Network.NetworkCalculationResult? coldWaterResult);
        Task<string> ExtractSpatialWetAreaJson();
        Task<int> ExecuteAutoRoutingPlanJson(string planJson);
        Task<EquipmentPlacement3DResult> PlaceReservoirsIn3D(BahrHidro.Core.Hydraulic.Pumping.ReservoirPumpingResult res);
        Task<EquipmentPlacement3DResult> PlaceSewageTreatmentTrainIn3D(BahrHidro.Core.Hydraulic.SewageTreatment.SewageTreatmentResult res);
        Task<TemplateCalibrationAuditResult> RunTemplateCalibrationAudit();
        Task<string> AutoFixTemplateBasics();
        Task<List<RevitJoelhoInfo>> ListarJoelhosDoProjeto();
        Task<string> CatalogarJoelho(long pipeTypeId, long symbolId);
        Task<List<BahrHidro.Core.Catalog.TuboExistenteUi>> ListarTubosDoProjeto();
        Task<List<RevitFamilySymbolItem>> ListarTiposFamiliaPorFiltro(string categoriaFiltro);
        Task<EquipmentPlacement3DResult> InserirFamiliaNoPonto3D(Window ownerWindow, long symbolId, string? observacao = null);
        Task<RevitSewerManualPickResult?> ApontarTuboOuPontoEsgoto(Window ownerWindow, string finalidadeDescricao);
        /// <summary>Nomes das bibliotecas de Água Fria encontradas em Familias\ (padrão "Agua Fria - Fabricante").</summary>
        Task<List<string>> ListarBibliotecasAguaFria();
        /// <summary>Carrega no projeto ativo o PipeType Soldável e o Joelho 90° Soldável LR da biblioteca escolhida.</summary>
        Task<RevitBibliotecaCarregadaInfo> CarregarBibliotecaAguaFria(string nomeBiblioteca);
        /// <summary>Lê DWG/IFC/Revit (agrupado ou explodido), reconhece formas pela memória aprendida e insere o Joelho LR da Amanco. fonte: Auto, Dwg, DwgExterno, Ifc, Revit.</summary>
        Task<RevitReconhecimentoGeometriaInfo> DetectarEInserirBocaisAguaFria(string fonte, string? caminhoDwgExterno);
        /// <summary>O usuário clica sobre a forma no Revit e ela é gravada na memória de formas com o nome informado.</summary>
        Task<RevitReconhecimentoGeometriaInfo> EnsinarFormaAguaFria(string nomeForma, string tipoForma, string fonte, string? caminhoDwgExterno);
        /// <summary>Ensinar Linhas Selecionadas: usa a seleção atual do Revit (ou pede para apontar linhas/arcos, inclusive em DWG) e grava a assinatura conjunta.</summary>
        Task<RevitReconhecimentoGeometriaInfo> EnsinarLinhasSelecionadasAguaFria(string nomeForma, string tipoForma);
        Task<List<FormaAprendidaInfo>> ListarFormasAprendidasAguaFria();
        Task<RevitReconhecimentoGeometriaInfo> DefinirValidacaoFormaAguaFria(string id, bool validada);
        Task<RevitReconhecimentoGeometriaInfo> RemoverFormaAguaFria(string id);
        /// <summary>Janela de revisão: lê as fontes e compara com a memória SEM inserir; devolve as detecções com desenho normalizado e motivo.</summary>
        Task<AnaliseFormasInfo> AnalisarFormasAguaFria(string fonte, string? caminhoDwgExterno);
        /// <summary>Seleciona (se possível) e enquadra no Revit a detecção escolhida na janela de revisão.</summary>
        Task<RevitReconhecimentoGeometriaInfo> FocarDeteccaoAguaFria(string idDeteccao);
        /// <summary>Ensina a detecção escolhida como amostra da forma indicada (sem clicar no Revit).</summary>
        Task<RevitReconhecimentoGeometriaInfo> EnsinarDeteccaoAguaFria(string idDeteccao, string nomeForma, string tipoForma);
        /// <summary>Insere o Joelho LR da Amanco nas detecções indicadas (vazio = todas as reconhecidas), sem duplicar no mesmo ponto.</summary>
        Task<RevitReconhecimentoGeometriaInfo> InserirBocaisDeteccoesAguaFria(IReadOnlyList<string> idsDeteccoes);
}
}
