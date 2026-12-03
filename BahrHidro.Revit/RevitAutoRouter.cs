using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using Autodesk.Revit.DB;
using BahrHidro.Core.Routing;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    public static class RevitAutoRouter
    {
        private const double MinSegmentFeet = 0.065; // ~2 cm
        private const double ConnectorToleranceFeet = 0.03; // ~9 mm

        public static RevitTemplateRoutingOptions GetTemplateOptions(Document doc) { var perfisSalvos = PipeRoutingProfileService.CarregarPerfis(); // somente leitura: preparar o tipo de tubo (importar/gravar regras) acontece ao TRAÇAR, nunca ao abrir a janela
            var pipeTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(PipeType))
                .Cast<PipeType>()
                .OrderBy(p => global::BahrHidro.Revit.PipeRoutingProfileService.PrioridadeExibicao(p, perfisSalvos))
                .ThenBy(p => p.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(p => p.Name)
                .Select(p => new RevitLookupItem(p.Id.Value, p.Name))
                .ToList();

            var systemTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(PipingSystemType))
                .Cast<PipingSystemType>()
                .OrderByDescending(s => (s.SystemClassification == MEPSystemClassification.DomesticColdWater || s.SystemClassification == MEPSystemClassification.OtherPipe || s.SystemClassification == MEPSystemClassification.UndefinedSystemClassification))
                .ThenBy(s => s.Name)
                .Select(s => new RevitLookupItem(s.Id.Value, s.Name))
                .ToList();

            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .Select(l => new RevitLevelLookupItem(
                    l.Id.Value,
                    l.Name,
                    Math.Round(UnitUtils.ConvertFromInternalUnits(l.Elevation, UnitTypeId.Meters), 3)))
                .ToList();

            return new RevitTemplateRoutingOptions(pipeTypes, systemTypes, levels);
        }

        public static List<DetectedRoutingPoint> DetectAllPoints(Document doc, long? levelId)
        {
            var rawPoints = new List<DetectedRoutingPoint>();

            Level? baseLevel = levelId.HasValue
                ? doc.GetElement(new ElementId(levelId.Value)) as Level
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();

            double baseLevelZ = baseLevel != null
                ? UnitUtils.ConvertFromInternalUnits(baseLevel.Elevation, UnitTypeId.Meters)
                : 0.0;

            CollectFromDocumentElements(doc, Transform.Identity, "Revit", baseLevelZ, isHostDocument: true, rawPoints);

            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;
                Transform linkTransform = link.GetTotalTransform();
                string linkLabel = link.Name.Contains(".ifc", StringComparison.OrdinalIgnoreCase) ? "IFC" : "Vínculo RVT";
                CollectFromDocumentElements(linkDoc, linkTransform, linkLabel, baseLevelZ, isHostDocument: false, rawPoints);
            }

            var imports = new FilteredElementCollector(doc)
                .OfClass(typeof(ImportInstance))
                .Cast<ImportInstance>()
                .ToList();

            foreach (var imp in imports)
            {
                CollectFromDwgImport(doc, imp, baseLevelZ, rawPoints);
            }

            var filteredByLevel = levelId.HasValue
                ? rawPoints.Where(p => p.BaseZ >= baseLevelZ - 0.60 && p.BaseZ <= baseLevelZ + 3.20).ToList()
                : rawPoints;

            if (filteredByLevel.Count == 0 && rawPoints.Count > 0)
                filteredByLevel = rawPoints;

            var deduplicated = new List<DetectedRoutingPoint>();
            foreach (var pt in filteredByLevel)
            {
                bool duplicate = deduplicated.Any(existing =>
                    existing.FixtureCategory == pt.FixtureCategory &&
                    Math.Sqrt(Math.Pow(existing.X - pt.X, 2) + Math.Pow(existing.Y - pt.Y, 2)) < 0.25);

                if (!duplicate)
                {
                    int index = deduplicated.Count(x => x.FixtureCategory == pt.FixtureCategory) + 1;
                    pt.Name = $"{pt.FixtureCategory} {index:D2}";
                    deduplicated.Add(pt);
                }
            }

            return deduplicated;
        }

        public static DetectedRoutingPoint? PickManualPoint(UIDocument uidoc, Window ownerWindow, string fixtureCategory, long? levelId)
        {
            Document doc = uidoc.Document;
            Level? baseLevel = levelId.HasValue
                ? doc.GetElement(new ElementId(levelId.Value)) as Level
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();

            double baseZ = baseLevel != null
                ? Math.Round(UnitUtils.ConvertFromInternalUnits(baseLevel.Elevation, UnitTypeId.Meters), 3)
                : 0.0;

            var spec = ClassifyFixture(fixtureCategory) ?? ("Ponto Hidráulico", 0.60, 0.4);

            try
            {
                ownerWindow.Hide();

                using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Plano de Trabalho"))
                {
                    tx.Start();
                    if (doc.ActiveView.SketchPlane == null)
                    {
                        double zFeet = baseLevel?.Elevation ?? 0.0;
                        Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, zFeet));
                        doc.ActiveView.SketchPlane = SketchPlane.Create(doc, plane);
                    }
                    tx.ConfirmarOuFalhar();
                }

                XYZ picked = uidoc.Selection.PickPoint($"Clique no local onde fica '{spec.Category}' no DWG/3D:");

                // O clique indica o LADO da parede onde fica o ponto hidrossanitário: a direção parede → clique segue para o traçado
                // (antes era (0; 1) fixo: com o clique sobre o eixo, o tubo ia sempre para +Y, qualquer que fosse o lado clicado).
                double xM = UnitUtils.ConvertFromInternalUnits(picked.X, UnitTypeId.Meters);
                double yM = UnitUtils.ConvertFromInternalUnits(picked.Y, UnitTypeId.Meters);
                double zM = UnitUtils.ConvertFromInternalUnits(picked.Z, UnitTypeId.Meters);
                var lado = BahrHidro.Core.Routing.ProjetorParede.LadoClicado(xM, yM, zM > baseZ ? zM : baseZ + spec.DefaultHeightM,
                    ExtratorCenaRevit.ParedesDoContexto(BuildArchitecturalAndSteelContext(doc)));
                if (!lado.Determinado)
                    RelatorioOperacao.RegistrarAviso(lado.ParedeId == null
                        ? $"'{spec.Category}': nenhuma parede perto do clique; o lado do ponto não pôde ser definido."
                        : $"'{spec.Category}': o clique caiu sobre o eixo da parede e não indica o lado. Clique na face (borda) da parede, do lado do aparelho.");

                return new DetectedRoutingPoint
                {
                    IsSelected = true,
                    Name = $"{spec.Category} (Manual)",
                    FixtureCategory = spec.Category,
                    SourceType = "Manual",
                    X = Math.Round(UnitUtils.ConvertFromInternalUnits(picked.X, UnitTypeId.Meters), 3),
                    Y = Math.Round(UnitUtils.ConvertFromInternalUnits(picked.Y, UnitTypeId.Meters), 3),
                    BaseZ = baseZ,
                    PointHeightMeters = spec.DefaultHeightM,
                    OutwardDirX = Math.Round(lado.NormalX, 4),
                    OutwardDirY = Math.Round(lado.NormalY, 4),
                    Weight = spec.Weight
                };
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
        }

        public static RevitAutoRoutingResult ExecuteRouting(Document doc, RevitAutoRoutingRequest request)
        {
            if (string.Equals(request.DisciplineMode, "HotWater", StringComparison.OrdinalIgnoreCase))
                return ExecuteHotWaterRouting(doc, request);

            if (string.Equals(request.DisciplineMode, "SanitarySewer", StringComparison.OrdinalIgnoreCase))
                return ExecuteSanitarySewerRouting(doc, request);

            if (string.Equals(request.DisciplineMode, "Ventilation", StringComparison.OrdinalIgnoreCase))
                return ExecuteVentilationRouting(doc, request);

            if (string.Equals(request.DisciplineMode, "StormDrainage", StringComparison.OrdinalIgnoreCase))
                return ExecuteStormDrainageRouting(doc, request);

            return ExecuteColdWaterRouting(doc, request);
        }

        // =====================================================================
        // 1. ÁGUA FRIA 3D GUIADA POR PAREDES + DESVIO DE PORTAS/JANELAS E LSF
        // =====================================================================
        private static RevitAutoRoutingResult ExecuteColdWaterRouting(Document doc, RevitAutoRoutingRequest request)
        {
            var logs = new List<string>();
            var activePoints = request.Points.Where(p => p.IsSelected).ToList();

            if (activePoints.Count == 0)
                throw new InvalidOperationException("Nenhum ponto selecionado na lista. Detecte os pontos (IFC/DWG) ou adicione pontos manualmente antes de traçar.");

            var pipeTypeId = new ElementId(request.PipeTypeId); var systemTypeId = new ElementId(request.PipingSystemTypeId); if (doc.GetElement(pipeTypeId) is not PipeType ptChk || ptChk.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) || !PipeRoutingProfileService.PipeTypeEstaPronto(ptChk)) { var stChk = doc.GetElement(systemTypeId) as PipingSystemType; string sisChk = (stChk?.SystemClassification == MEPSystemClassification.Sanitary || stChk?.SystemClassification == MEPSystemClassification.Vent) ? "Esgoto" : (stChk?.SystemClassification == MEPSystemClassification.DomesticHotWater ? "AguaQuente" : "AguaFria"); var ptAuto = PipeRoutingProfileService.ObterOuPrepararPipeType(doc, sisChk); if (ptAuto != null) { pipeTypeId = ptAuto.Id; logs.Add("[Smart Hidro] Tubo ajustado: " + ptAuto.Name); RelatorioOperacao.RegistrarAviso($"O tipo de tubo escolhido não tinha joelho/tê nas Preferências de Roteamento (ou era 'Default'): foi usado '{ptAuto.Name}'."); } }

            if (doc.GetElement(pipeTypeId) is not PipeType)
                throw new InvalidOperationException("Selecione um Tipo de Tubo válido do template.");
            if (doc.GetElement(systemTypeId) is not PipingSystemType)
                throw new InvalidOperationException("Selecione um Sistema de Tubulação válido do template.");

            // ---------------------------------------------------------------------------------
            // Auditoria C5: o tronco e o registro eram posicionados a partir do nível escolhido
            // (ou do MAIS BAIXO do projeto, se nenhum fosse escolhido), não do piso real dos aparelhos.
            // Agora a referência é o piso dos próprios pontos; pontos em pavimentos diferentes geram
            // erro explícito em vez de tubos no pavimento errado.
            // ---------------------------------------------------------------------------------
            var pisosM = AgruparCotasDePiso(activePoints.Select(p => p.BaseZ), toleranciaM: 1.00);
            // Caixa d'água → Piso 2 → Piso 1: vários pavimentos (ou caixa definida pelo usuário) usam o gerador multi-piso do Core.
            bool pedidoAguaQuente = string.Equals(request.DisciplineMode, "HotWater", StringComparison.OrdinalIgnoreCase);
            bool usarMultiPiso = request.UsarMotorCore && !pedidoAguaQuente && (pisosM.Count > 1 || request.PontoCaixa != null);
            double pisoBaseM = pisosM.Min();
            if (pisosM.Count > 1 && !usarMultiPiso)
                throw new InvalidOperationException(
                    $"Os pontos selecionados estão em {pisosM.Count} pavimentos diferentes (pisos a " +
                    string.Join("; ", pisosM.Select(z => $"{z:F2} m")) +
                    "). Trace um pavimento por vez: filtre a lista pelo nível desejado.");

            double pisoFeet = UnitUtils.ConvertToInternalUnits(pisoBaseM, UnitTypeId.Meters);

            Level? nivelEscolhido = request.LevelId.HasValue
                ? doc.GetElement(new ElementId(request.LevelId.Value)) as Level
                : null;
            Level? baseLevel = RevitLevelResolver.NivelImediatamenteAbaixo(doc, pisoFeet) ?? nivelEscolhido;

            if (baseLevel == null)
                throw new InvalidOperationException("Nenhum Nível (Level) encontrado no projeto Revit.");

            if (nivelEscolhido != null && nivelEscolhido.Id != baseLevel.Id)
                logs.Add($"[Nível] Os pontos estão no piso do nível '{baseLevel.Name}' (cota {pisoBaseM:F2} m); " +
                         $"o nível '{nivelEscolhido.Name}' escolhido na lista foi substituído para não criar tubos no pavimento errado.");

            var context = request.AvoidSteelFrameClashes
                ? BuildArchitecturalAndSteelContext(doc)
                : new RoutingSpatialContext(new List<WorldBox>(), new List<WorldBox>(), new List<WallAxisSegment>());

            if (request.AvoidSteelFrameClashes)
            {
                logs.Add($"Contexto BIM: {context.Walls.Count} parede(s), {context.OpeningObstacles.Count} porta(s)/janela(s) e {context.SteelObstacles.Count} perfil(is) Steel Frame mapeados.");
            }

            double offsetFeet = UnitUtils.ConvertToInternalUnits(request.TrunkOffsetMeters, UnitTypeId.Meters);
            double trunkZ = pisoFeet + offsetFeet;
            double diameterFeet = UnitUtils.ConvertToInternalUnits(request.InitialDiameterMm, UnitTypeId.Millimeters);
            double clearanceFeet = (diameterFeet / 2.0) + UnitUtils.ConvertToInternalUnits(0.035, UnitTypeId.Meters);

            bool aguaQuente = string.Equals(request.DisciplineMode, "HotWater", StringComparison.OrdinalIgnoreCase);
            var supplyInfo = FindSupplyConnector(doc, aguaQuente);
            if (aguaQuente && !supplyInfo.HasValue)
                logs.Add("[Água Quente] Nenhum aquecedor/boiler com conector livre foi encontrado: a origem do tronco será criada a 0,80 m do primeiro ramal - ligue-a ao aquecedor depois. (A água quente não usa mais o reservatório/hidrômetro de água fria como origem, o que sobrepunha as duas redes.)");

            // Motor novo (3 camadas): Extrator -> Cérebro (Core, testado) -> Construtor fino. Se falhar por erro do Revit,
            // a transação é desfeita e o motor anterior (abaixo) assume, com aviso no log.
            if (request.UsarMotorCore)
            {
                try
                {
                    var viaCore = TentarTracadoPeloCore(doc, request, activePoints, baseLevel, pisoBaseM, aguaQuente, supplyInfo,
                        pipeTypeId, systemTypeId, diameterFeet, context, logs, usarMultiPiso);
                    if (viaCore != null) return viaCore;
                    // sem motor anterior de reserva: ele ignora o lado clicado e os ambientes e poria tubos do lado errado da parede
                    throw new InvalidOperationException(usarMultiPiso
                        ? "O gerador multi-piso não produziu trechos. Confira os pontos selecionados e o ponto da caixa d'água."
                        : "O motor de traçado não produziu trechos. Confira os pontos selecionados, as paredes e os ambientes (Rooms) do modelo.");
                }
                catch (InvalidOperationException) { throw; }   // erros de validação para o usuário (ex.: sem joelho/tê no tipo de tubo)
                catch (System.Exception ex) when (usarMultiPiso)
                {
                    // o motor anterior só sabe traçar UM pavimento: não é alternativa para a distribuição vertical
                    RelatorioOperacao.Registrar(ex, "Traçado multi-piso (Core) falhou");
                    throw new InvalidOperationException($"O traçado vertical Caixa → Pisos falhou e nada foi criado: {ex.Message}\n\nDetalhe técnico (envie ao suporte): {ex.GetType().Name} em {ResumoPilha(ex)}", ex);
                }
                catch (System.Exception ex)
                {
                    RelatorioOperacao.Registrar(ex, "Motor de traçado (Core) falhou");
                    throw new InvalidOperationException($"O traçado falhou e nada foi criado: {ex.Message}\n\nDetalhe técnico (envie ao suporte): {ex.GetType().Name} em {ResumoPilha(ex)}", ex);
                }
            }

            // Alinha cada ponto ao eixo da parede mais próxima (se existir parede até 85 cm)
            var resolvedTargets = new List<(DetectedRoutingPoint Pt, double WallXFeet, double WallYFeet, XYZ OutDir, bool SnappedToWall)>();
            foreach (var pt in activePoints)
            {
                double rawX = UnitUtils.ConvertToInternalUnits(pt.X, UnitTypeId.Meters);
                double rawY = UnitUtils.ConvertToInternalUnits(pt.Y, UnitTypeId.Meters);
                double rawZ = UnitUtils.ConvertToInternalUnits(pt.BaseZ + pt.PointHeightMeters, UnitTypeId.Meters);

                XYZ defaultDir = new XYZ(pt.OutwardDirX, pt.OutwardDirY, 0);
                defaultDir = defaultDir.GetLength() < 0.05 ? XYZ.BasisY : defaultDir.Normalize();

                if (request.AvoidSteelFrameClashes &&
                    TrySnapPointToNearestWall(rawX, rawY, rawZ, defaultDir, context.Walls, out double snapX, out double snapY, out XYZ wallOutDir))
                {
                    resolvedTargets.Add((pt, snapX, snapY, wallOutDir, true));
                }
                else
                {
                    resolvedTargets.Add((pt, rawX, rawY, defaultDir, false));
                }
            }

            int snappedCount = resolvedTargets.Count(r => r.SnappedToWall);
            if (snappedCount > 0)
                logs.Add($"[Paredes] {snappedCount} ponto(s) alinhado(s) automaticamente ao eixo interno das paredes hidráulicas.");

            // ---------------------------------------------------------------------------------
            // Traçado limpo (sem API): planejamento geométrico em BahrHidro.Core.Routing.
            // Antes: um caminho independente por aparelho até um tronco reto na coordenada MÉDIA, nos eixos globais
            // X/Y, com "jogos" de 10 cm, origem da água quente = reservatório de água fria e tubos de 2 cm.
            // Agora: um ramal por parede (uma prumada e um tê por aparelho), tronco acompanhando uma parede,
            // ligações únicas no tronco, quadro alinhado às paredes e água quente separada da fria.
            // ---------------------------------------------------------------------------------
            const double FtParaM = 0.3048;
            double theta = QuadroOrtogonal.EstimarAngulo(resolvedTargets.Select(r => (r.OutDir.X, r.OutDir.Y, 1.0)));
            if (Math.Abs(theta) > 0)
                logs.Add($"[Traçado] Prédio girado {theta * 180.0 / Math.PI:F1}° em relação aos eixos do projeto: tubos alinhados às paredes.");
            double cosT = Math.Cos(theta), sinT = Math.Sin(theta);

            Ponto2 ParaLocalFt(double xFt, double yFt) => QuadroOrtogonal.ParaLocal(xFt * FtParaM, yFt * FtParaM, theta);
            XYZ ParaMundoFt(double uM, double vM, double zFt)
            {
                var (mx, my) = QuadroOrtogonal.ParaMundo(uM, vM, theta);
                return new XYZ(mx / FtParaM, my / FtParaM, zFt);
            }

            var alvosPlano = new List<AlvoRamalAF>();
            for (int i = 0; i < resolvedTargets.Count; i++)
            {
                var r = resolvedTargets[i];
                Ponto2 lp = ParaLocalFt(r.WallXFeet, r.WallYFeet);
                double dirU = r.OutDir.X * cosT + r.OutDir.Y * sinT;
                double dirV = -r.OutDir.X * sinT + r.OutDir.Y * cosT;
                alvosPlano.Add(new AlvoRamalAF(i.ToString(CultureInfo.InvariantCulture), lp.U, lp.V, dirU, dirV));
            }

            if (!aguaQuente && activePoints.Any(pt => RegraDescarga.Classificar(pt.FixtureCategory, pt.Name) == TipoDescarga.ValvulaDescarga))
                logs.Add("[NBR 5626][Aviso] O motor anterior não separa a coluna da válvula de descarga: bacias com válvula podem ter dividido tubo com outros pontos. Use o motor novo (padrão) ou corrija manualmente.");

            Ponto2? origemLocal = supplyInfo.HasValue ? ParaLocalFt(supplyInfo.Value.Origin.X, supplyInfo.Value.Origin.Y) : null;
            var plano = PlanejadorRamaisAguaFria.Planejar(alvosPlano, origemLocal,
                new OpcoesPlanejamentoAF { OffsetLateralM = aguaQuente ? 0.15 : 0.0 });
            foreach (var alerta in plano.Alertas) logs.Add("[Planejamento] " + alerta);
            if (supplyInfo.HasValue)
            {
                double menorDistM = resolvedTargets.Min(rt => Math.Sqrt(Math.Pow(rt.WallXFeet - supplyInfo.Value.Origin.X, 2) + Math.Pow(rt.WallYFeet - supplyInfo.Value.Origin.Y, 2))) * 0.3048;
                logs.Add($"[Origem] '{supplyInfo.Value.Name}' ({(aguaQuente ? "aquecedor" : "reservatório/hidrômetro")}), a {menorDistM:F1} m do aparelho mais próximo.");
                if (menorDistM > 8.0)
                    logs.Add("[Aviso] A origem está longe dos aparelhos: confira se é a origem correta. Uma origem errada cria uma linha longa sem necessidade.");
            }
            if (plano.Tronco == null)
                logs.Add("[Traçado] Um único ramal e nenhuma origem de água encontrada: o tronco não foi criado. Ligue o ramal à origem (reservatório/aquecedor) manualmente.");

            // Água quente: 15 cm lateral (já no planejador) e 15 cm de cota, do lado dos aparelhos, para que as
            // prumadas de uma rede nunca cruzem as linhas da outra.
            double separacaoAguaQuenteFeet = UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);
            double zLinha = !aguaQuente ? trunkZ : (request.RouteFromAbove ? trunkZ - separacaoAguaQuenteFeet : trunkZ + separacaoAguaQuenteFeet);

            int pipesCreated = 0;
            int fittingsCreated = 0;
            int clashesAvoided = 0;
            double totalLengthFeet = 0;

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Traçado Água Fria 3D (Paredes & LSF)"))
            {
                tx.Start();

                // Antes de criar qualquer tubo: o Revit consegue criar joelho e tê para este tipo de tubo e este diâmetro?
                // Sem isso o traçado sai com tubos soltos ou ligados em canto vivo, sem nenhuma mensagem.
                var testeConexoes = PipeFittingAutoConnector.VerificarConexoes(doc, pipeTypeId, systemTypeId, baseLevel.Id, diameterFeet); if (!testeConexoes.Ok) { foreach (var ptAlt in PipeRoutingProfileService.ListarPipeTypesProntos(doc)) { if (ptAlt.Id == pipeTypeId) continue; var tAlt = PipeFittingAutoConnector.VerificarConexoes(doc, ptAlt.Id, systemTypeId, baseLevel.Id, diameterFeet); if (tAlt.Ok) { pipeTypeId = ptAlt.Id; testeConexoes = tAlt; break; } } } if (!testeConexoes.Ok)
                    throw new InvalidOperationException(
                        $"O Revit não conseguiu criar joelho/tê para o tipo de tubo '{doc.GetElement(pipeTypeId)?.Name}' (Ø {request.InitialDiameterMm:F0} mm): {testeConexoes.Detalhe}\n\n" +
                        "Sem essas peças o traçado ficaria com tubos soltos ou em canto vivo, por isso nada foi criado.\n" +
                        "Confira, nas Preferências de Roteamento do tipo de tubo, se há joelho e tê/derivação cadastrados para esse diâmetro " +
                        "e se as famílias correspondentes estão carregadas no projeto.");

                var todosTubos = new List<Pipe>();
                var trunkJunctions = new List<TrunkJunction>();
                bool troncoAoLongoDeU = plano.Tronco?.AoLongoDeU ?? true;
                double kTronco = plano.Tronco?.CoordM ?? 0.0;

                // ponto no mundo a partir de (posição ao longo da parede, coordenada da linha) de um ramal
                XYZ PRamal(RamalPlanejado rp, double along, double coord, double zFt)
                    => rp.ParedeAoLongoDeU ? ParaMundoFt(along, coord, zFt) : ParaMundoFt(coord, along, zFt);

                int numeroRamal = 0;
                foreach (var ramal in plano.Ramais)
                {
                    numeroRamal++;
                    string rotuloRamal = $"ramal {numeroRamal}";
                    bool alongX = ramal.ParedeAoLongoDeU ? Math.Abs(cosT) >= 0.7071 : Math.Abs(sinT) >= 0.7071;

                    // 1) posição final de cada prumada: desvio de steel frame/esquadrias e espaçamento mínimo
                    var finais = new List<(int Idx, double Along, double AlongOriginal)>();
                    foreach (var pr in ramal.Prumadas)
                    {
                        int idxAlvo = int.Parse(pr.AlvoId, CultureInfo.InvariantCulture);
                        var alvo = resolvedTargets[idxAlvo];
                        double zAlvoFeet = UnitUtils.ConvertToInternalUnits(alvo.Pt.BaseZ + alvo.Pt.PointHeightMeters, UnitTypeId.Meters);
                        double alongPrumada = pr.AlongM;

                        if (request.AvoidSteelFrameClashes && (context.SteelObstacles.Count > 0 || context.OpeningObstacles.Count > 0))
                        {
                            XYZ planejado = PRamal(ramal, alongPrumada, ramal.CoordParedeM, zAlvoFeet);
                            bool deslocou = FindSafeVerticalDrop(
                                planejado.X, planejado.Y, Math.Min(zAlvoFeet, zLinha), Math.Max(zAlvoFeet, zLinha), clearanceFeet, alongX,
                                context.SteelObstacles, context.OpeningObstacles, out double seguroX, out double seguroY, out string motivo);
                            if (deslocou)
                            {
                                Ponto2 pSeguro = ParaLocalFt(seguroX, seguroY);
                                double novoAlong = ramal.ParedeAoLongoDeU ? pSeguro.U : pSeguro.V;
                                clashesAvoided++;
                                logs.Add($"[{motivo}] '{alvo.Pt.Name}': prumada deslocada {Math.Abs(novoAlong - alongPrumada) * 100.0:F1} cm ao longo da parede para vão livre.");
                                alongPrumada = novoAlong;
                            }
                        }
                        finais.Add((idxAlvo, alongPrumada, pr.AlongOriginalM));
                    }

                    bool EhChuveiro(string cat) => cat.Contains("Chuveiro", StringComparison.OrdinalIgnoreCase) || cat.Contains("Ducha", StringComparison.OrdinalIgnoreCase);
                    var paresEspelhados = new Dictionary<int, int>();
                    var semRetornoEspelhado = new HashSet<int>();
                    var finaisFiltrados = new List<(int Idx, double Along, double AlongOriginal)>();
                    var consumidos = new HashSet<int>();
                    for (int gi = 0; gi < finais.Count; gi++) {
                        if (consumidos.Contains(gi)) continue;
                        var fa = finais[gi]; var itA = resolvedTargets[fa.Idx];
                        double zA = itA.Pt.BaseZ + itA.Pt.PointHeightMeters;
                        int matchJ = -1;
                        for (int gj = gi + 1; gj < finais.Count; gj++) {
                            if (consumidos.Contains(gj)) continue;
                            var fb = finais[gj]; var itB = resolvedTargets[fb.Idx];
                            double zB = itB.Pt.BaseZ + itB.Pt.PointHeightMeters;
                            if (Math.Abs(fa.AlongOriginal - fb.AlongOriginal) <= 0.18 && Math.Abs(zA - zB) <= 0.12 && itA.OutDir.DotProduct(itB.OutDir) < -0.5) { matchJ = gj; break; }
                        }
                        finaisFiltrados.Add(fa);
                        if (matchJ >= 0) {
                            var fb = finais[matchJ]; var itB = resolvedTargets[fb.Idx]; consumidos.Add(matchJ);
                            if (!EhChuveiro(itA.Pt.FixtureCategory) && !EhChuveiro(itB.Pt.FixtureCategory)) paresEspelhados[fa.Idx] = fb.Idx;
                            else { semRetornoEspelhado.Add(fa.Idx); semRetornoEspelhado.Add(fb.Idx); finaisFiltrados.Add(fb); }
                        }
                    }
                    finais = finaisFiltrados.OrderBy(f => f.Along).ToList();
                    double[] espacadas = PlanejadorRamaisAguaFria.ResolverEspacamento(finais.Select(f => f.Along).ToList(), semRetornoEspelhado.Count > 0 ? 0.16 : 0.12);
                    for (int ix = 0; ix < finais.Count; ix++)
                        finais[ix] = (finais[ix].Idx, espacadas[ix], finais[ix].AlongOriginal);

                    // 2) ponto de ligação ao tronco (acompanha as prumadas se elas foram deslocadas)
                    double alongLigacao = ramal.AlongLigacaoM;
                    if (ramal.Ligacao == LigacaoRamal.DerivacaoPerpendicular)
                    {
                        if (finais.Count == 1)
                        {
                            if (Math.Abs(ramal.AlongLigacaoM - ramal.Prumadas[0].AlongM) < 1e-6) alongLigacao = finais[0].Along;
                        }
                        else
                        {
                            double minA = finais.Min(f => f.Along), maxA = finais.Max(f => f.Along);
                            if (ramal.LadoLigacao > 0 && alongLigacao < maxA + 0.15 - 1e-6) alongLigacao = maxA + 0.15;
                            if (ramal.LadoLigacao < 0 && alongLigacao > minA - 0.15 + 1e-6) alongLigacao = minA - 0.15;
                        }
                    }

                    bool cadeiaUnica = finais.Count == 1 && ramal.Ligacao != LigacaoRamal.NoTronco &&
                        (ramal.Ligacao != LigacaoRamal.DerivacaoPerpendicular || Math.Abs(alongLigacao - finais[0].Along) < 1e-6);
                    bool temLinha = ramal.Ligacao != LigacaoRamal.NoTronco && !cadeiaUnica;
                    var junctionsLinha = new List<TrunkJunction>();

                    // 3) prumada de cada aparelho: so passos ortogonais (um eixo por vez), nunca diagonais
                    foreach (var (idxP, along, alongOriginal) in finais)
                    {
                        var item = resolvedTargets[idxP];
                        var pt = item.Pt;
                        double zPointFeet = UnitUtils.ConvertToInternalUnits(pt.BaseZ + pt.PointHeightMeters, UnitTypeId.Meters);

                        XYZ pWallFixture = new XYZ(item.WallXFeet, item.WallYFeet, zPointFeet);
                        XYZ pStub = pWallFixture + item.OutDir * UnitUtils.ConvertToInternalUnits(0.08, UnitTypeId.Meters);
                        XYZ pNaLinhaDaParede = PRamal(ramal, alongOriginal, ramal.CoordParedeM, zPointFeet);
                        XYZ pDropBottom = PRamal(ramal, along, ramal.CoordParedeM, zPointFeet);
                        XYZ pDropTop = PRamal(ramal, along, ramal.CoordParedeM, zLinha);
                        XYZ pJog = PRamal(ramal, along, ramal.CoordLinhaM, zLinha);

                        // Se a linha do ramal fica do lado do ambiente em relação ao ponto do aparelho, o tubo voltaria sobre
                        // o próprio stub (retorno de 180°, tubos sobrepostos): nesse caso o stub é dispensado e a prumada
                        // parte do ponto do aparelho, que é onde está o conector.
                        XYZ desvioParaLinha = pNaLinhaDaParede - pWallFixture;
                        bool linhaParaODentro = desvioParaLinha.GetLength() > MinSegmentFeet && desvioParaLinha.DotProduct(item.OutDir) > 0;
                        List<XYZ> pontosPrumada;
                        if (paresEspelhados.ContainsKey(idxP))
                            pontosPrumada = new List<XYZ> { pDropBottom, pDropTop, pJog };
                        else if (semRetornoEspelhado.Contains(idxP)) {
                            XYZ dirS = new XYZ(item.OutDir.X, item.OutDir.Y, 0.0);
                            dirS = dirS.GetLength() > 1e-6 ? dirS.Normalize() : XYZ.BasisX;
                            double lenS = Math.Max(Math.Abs((pWallFixture - pNaLinhaDaParede).DotProduct(dirS)) + UnitUtils.ConvertToInternalUnits(0.08, UnitTypeId.Meters), UnitUtils.ConvertToInternalUnits(0.14, UnitTypeId.Meters));
                            pontosPrumada = new List<XYZ> { pDropBottom + dirS * lenS, pDropBottom, pDropTop, pJog };
                        } else
                            pontosPrumada = linhaParaODentro
                                ? new List<XYZ> { pWallFixture, pNaLinhaDaParede, pDropBottom, pDropTop, pJog }
                                : new List<XYZ> { pStub, pWallFixture, pNaLinhaDaParede, pDropBottom, pDropTop, pJog };
                        XYZ? pFimTronco = null;
                        if (cadeiaUnica)
                        {
                            if (ramal.Ligacao == LigacaoRamal.ProlongamentoAteTronco)
                                pFimTronco = PRamal(ramal, kTronco, ramal.CoordLinhaM, zLinha);
                            else if (ramal.Ligacao == LigacaoRamal.DerivacaoPerpendicular)
                                pFimTronco = PRamal(ramal, alongLigacao, kTronco, zLinha);
                            if (pFimTronco != null) pontosPrumada.Add(pFimTronco);
                        }

                        var branchPipes = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, diameterFeet, BuildCleanPolyline(pontosPrumada), ref fittingsCreated);
                        todosTubos.AddRange(branchPipes);
                        if (branchPipes.Count == 0)
                        {
                            logs.Add($"[Aviso] '{pt.Name}': trecho curto demais, nenhuma prumada criada.");
                            continue;
                        }
                        if (paresEspelhados.TryGetValue(idxP, out int idxPar)) {
                            var itemPar = resolvedTargets[idxPar];
                            XYZ dirA = new XYZ(item.OutDir.X, item.OutDir.Y, 0.0);
                            dirA = dirA.GetLength() > 1e-6 ? dirA.Normalize() : XYZ.BasisX;
                            double extFt = UnitUtils.ConvertToInternalUnits(0.08, UnitTypeId.Meters), minFt = UnitUtils.ConvertToInternalUnits(0.14, UnitTypeId.Meters);
                            XYZ pStubA = pDropBottom + dirA * Math.Max(Math.Abs((pWallFixture - pDropBottom).DotProduct(dirA)) + extFt, minFt);
                            XYZ pStubB = pDropBottom - dirA * Math.Max(Math.Abs((new XYZ(itemPar.WallXFeet, itemPar.WallYFeet, zPointFeet) - pDropBottom).DotProduct(-dirA)) + extFt, minFt);
                            Pipe sA = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, pDropBottom, pStubA);
                            Pipe sB = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, pDropBottom, pStubB);
                            SetPipeDiameter(sA, diameterFeet); SetPipeDiameter(sB, diameterFeet);
                            SetPipeComment(sA, $"BahrHidro|{pt.Name}|{pt.Weight.ToString("F2", CultureInfo.InvariantCulture)}|H={pt.PointHeightMeters.ToString("F2", CultureInfo.InvariantCulture)}m|Disc={request.DisciplineMode}");
                            SetPipeComment(sB, $"BahrHidro|{itemPar.Pt.Name}|{itemPar.Pt.Weight.ToString("F2", CultureInfo.InvariantCulture)}|H={itemPar.Pt.PointHeightMeters.ToString("F2", CultureInfo.InvariantCulture)}m|Disc={request.DisciplineMode}");
                            todosTubos.Add(sA); todosTubos.Add(sB);
                            pipesCreated += 2; totalLengthFeet += GetPipeLengthFeet(sA) + GetPipeLengthFeet(sB);
                            Connector? cA = GetClosestConnector(sA, pDropBottom), cB = GetClosestConnector(sB, pDropBottom), cD = GetClosestConnector(branchPipes[0], pDropBottom);
                            if (cA != null && cB != null && cD != null) { try { doc.Create.NewTeeFitting(cA, cB, cD); fittingsCreated++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); } }
                            logs.Add($"[Parede Geminada] '{pt.Name}' + '{itemPar.Pt.Name}': prumada unica com Te bilateral.");
                        }

                        for (int bpIdx = 1; bpIdx < branchPipes.Count; bpIdx++)
                            SetPipeComment(branchPipes[bpIdx], $"BahrHidroAuto|Disc={request.DisciplineMode}");
                        pipesCreated += branchPipes.Count;
                        totalLengthFeet += branchPipes.Sum(GetPipeLengthFeet);

                        SetPipeComment(branchPipes[0], $"BahrHidro|{pt.Name}|{pt.Weight.ToString("F2", CultureInfo.InvariantCulture)}|H={pt.PointHeightMeters.ToString("F2", CultureInfo.InvariantCulture)}m|Disc={request.DisciplineMode}");

                        // Inserção automática de Registo de Pressão na descida de Chuveiro (H = 1,10 m)
                        if (request.InsertValvesAutomatically &&
                            (pt.FixtureCategory.Contains("Chuveiro", StringComparison.OrdinalIgnoreCase) ||
                             pt.FixtureCategory.Contains("Ducha", StringComparison.OrdinalIgnoreCase)))
                        {
                            double valveZFeet = pisoFeet + UnitUtils.ConvertToInternalUnits(1.10, UnitTypeId.Meters);
                            Pipe? verticalPipe = branchPipes.FirstOrDefault(bp => IsVerticalPipeCoveringZ(bp, valveZFeet));
                            if (verticalPipe != null && TryInsertValveOnPipe(doc, verticalPipe, new XYZ(pDropBottom.X, pDropBottom.Y, valveZFeet), baseLevel, preferPressureValve: true, out string valveName))
                            {
                                fittingsCreated++;
                                logs.Add($"[NBR 5626] Registo de Pressão ('{valveName}') inserido a H = 1,10 m para '{pt.Name}'.");
                            }
                        }

                        if (pt.HostElementId.HasValue && doc.GetElement(new ElementId(pt.HostElementId.Value)) is FamilyInstance hostFi)
                        {
                            Connector? cwConn = FindColdWaterConnector(hostFi);
                            Connector? startConn = GetClosestConnector(branchPipes[0], pWallFixture);
                            if (cwConn != null && !cwConn.IsConnected && startConn != null && !startConn.IsConnected)
                            {
                                try { startConn.ConnectTo(cwConn); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                            }
                        }

                        Pipe ultimoTubo = branchPipes[^1];
                        if (cadeiaUnica)
                        {
                            if (pFimTronco != null)
                            {
                                double coordNoTronco = ramal.Ligacao == LigacaoRamal.ProlongamentoAteTronco ? ramal.CoordLinhaM : alongLigacao;
                                trunkJunctions.Add(new TrunkJunction(coordNoTronco, pFimTronco, GetClosestConnector(ultimoTubo, pFimTronco), false));
                            }
                        }
                        else if (temLinha)
                        {
                            junctionsLinha.Add(new TrunkJunction(along, pJog, GetClosestConnector(ultimoTubo, pJog), false));
                        }
                        else
                        {
                            // linha do ramal coincide com o tronco: a prumada liga direto nele
                            trunkJunctions.Add(new TrunkJunction(along, pJog, GetClosestConnector(ultimoTubo, pJog), false));
                        }

                        logs.Add($"Traçado AF: {pt.Name} [{pt.SourceType}] (H = {pt.PointHeightMeters:F2} m | ΣP = {pt.Weight:F2}) → {branchPipes.Count} tubo(s) no {rotuloRamal}.");
                    }

                    // 4) linha do ramal (um tê por prumada) e ligação ao tronco
                    if (temLinha)
                    {
                        XYZ? pNoTronco = null;
                        if (ramal.Ligacao == LigacaoRamal.DerivacaoPerpendicular)
                        {
                            XYZ pAtt = PRamal(ramal, alongLigacao, ramal.CoordLinhaM, zLinha);
                            XYZ pFimLigacao = PRamal(ramal, alongLigacao, kTronco, zLinha);
                            pNoTronco = pFimLigacao;
                            var subida = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, diameterFeet, BuildCleanPolyline(new List<XYZ> { pAtt, pFimLigacao }), ref fittingsCreated);
                            todosTubos.AddRange(subida);
                            if (subida.Count > 0)
                            {
                                pipesCreated += subida.Count;
                                totalLengthFeet += subida.Sum(GetPipeLengthFeet);
                                junctionsLinha.Add(new TrunkJunction(alongLigacao, pAtt, GetClosestConnector(subida[0], pAtt), false));
                                trunkJunctions.Add(new TrunkJunction(alongLigacao, pFimLigacao, GetClosestConnector(subida[^1], pFimLigacao), false));
                            }
                        }
                        else if (ramal.Ligacao == LigacaoRamal.ProlongamentoAteTronco)
                        {
                            pNoTronco = PRamal(ramal, kTronco, ramal.CoordLinhaM, zLinha);
                            junctionsLinha.Add(new TrunkJunction(kTronco, pNoTronco, null, false)); // a própria linha termina no tronco
                        }

                        var linha = ConnectTrunkSegments(doc, systemTypeId, pipeTypeId, baseLevel.Id, diameterFeet, junctionsLinha, ref pipesCreated, ref fittingsCreated, ref totalLengthFeet);
                        todosTubos.AddRange(linha);

                        if (ramal.Ligacao == LigacaoRamal.ProlongamentoAteTronco && pNoTronco != null && linha.Count > 0)
                        {
                            XYZ alvoTronco = pNoTronco;
                            Connector? conectorFim = linha.Select(sg => GetClosestConnector(sg, alvoTronco))
                                .FirstOrDefault(cn => cn != null && cn.Origin.DistanceTo(alvoTronco) <= ConnectorToleranceFeet);
                            trunkJunctions.Add(new TrunkJunction(ramal.CoordLinhaM, alvoTronco, conectorFim, false));
                        }

                        logs.Add($"[Ramal] {rotuloRamal}: {finais.Count} prumada(s) em linha única com tê por aparelho ({linha.Count} trecho(s) de linha).");
                    }
                }

                // 5) origem e tronco
                if (plano.Tronco != null)
                {
                    if (supplyInfo.HasValue)
                    {
                        XYZ s0 = supplyInfo.Value.Origin;
                        XYZ s1 = s0 + supplyInfo.Value.OutwardDirXY * UnitUtils.ConvertToInternalUnits(0.20, UnitTypeId.Meters);
                        XYZ s2 = new XYZ(s1.X, s1.Y, zLinha);
                        Ponto2 s2Local = ParaLocalFt(s2.X, s2.Y);

                        // entrada única no tronco: se coincidir com outra ligação, desloca (um único jogo, só neste caso raro)
                        double alongOrigem = troncoAoLongoDeU ? s2Local.U : s2Local.V;
                        double passoM = 0.15, jogM = 0.0;
                        for (int tent = 0; tent < 20 && trunkJunctions.Any(j => Math.Abs(j.CoordAlongTrunk - (alongOrigem + jogM)) < passoM * 0.8); tent++)
                            jogM += passoM;
                        double alongFinalOrigem = alongOrigem + jogM;

                        XYZ s2b = s2;
                        if (jogM > 0)
                            s2b = troncoAoLongoDeU ? ParaMundoFt(s2Local.U + jogM, s2Local.V, zLinha) : ParaMundoFt(s2Local.U, s2Local.V + jogM, zLinha);

                        XYZ sTrunk = troncoAoLongoDeU ? ParaMundoFt(alongFinalOrigem, kTronco, zLinha) : ParaMundoFt(kTronco, alongFinalOrigem, zLinha);
                        var supplyPoints = BuildCleanPolyline(new List<XYZ> { s0, s1, s2, s2b, sTrunk });
                        var supplyPipes = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, diameterFeet, supplyPoints, ref fittingsCreated);
                        todosTubos.AddRange(supplyPipes);

                        if (supplyPipes.Count > 0)
                        {
                            pipesCreated += supplyPipes.Count;
                            totalLengthFeet += supplyPipes.Sum(GetPipeLengthFeet);

                            Connector? sConn = GetClosestConnector(supplyPipes[0], s0);
                            if (sConn != null && !sConn.IsConnected && !supplyInfo.Value.Connector.IsConnected)
                            {
                                try { sConn.ConnectTo(supplyInfo.Value.Connector); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                            }

                            Connector? trunkEntryConn = GetClosestConnector(supplyPipes[^1], sTrunk);
                            trunkJunctions.Add(new TrunkJunction(alongFinalOrigem, sTrunk, trunkEntryConn, true));
                            logs.Insert(0, $"Alimentação conectada em '{supplyInfo.Value.Name}'.");
                        }
                    }
                    else if (trunkJunctions.Count > 0)
                    {
                        double primeiraCoord = trunkJunctions.Min(j => j.CoordAlongTrunk) - 0.80;
                        XYZ pSupplyStart = troncoAoLongoDeU ? ParaMundoFt(primeiraCoord, kTronco, zLinha) : ParaMundoFt(kTronco, primeiraCoord, zLinha);
                        trunkJunctions.Add(new TrunkJunction(primeiraCoord, pSupplyStart, null, true));
                        logs.Insert(0, "Origem da linha tronco criada a 0,80 m do primeiro ramal.");
                    }

                    var createdTrunkSegments = ConnectTrunkSegments(doc, systemTypeId, pipeTypeId, baseLevel.Id, diameterFeet, trunkJunctions, ref pipesCreated, ref fittingsCreated, ref totalLengthFeet);
                    todosTubos.AddRange(createdTrunkSegments);

                    // Inserção automática de Registo de Gaveta no início da distribuição do núcleo/pavimento
                    if (request.InsertValvesAutomatically && createdTrunkSegments.Count > 0)
                    {
                        Pipe firstTrunk = createdTrunkSegments[0];
                        if (firstTrunk.Location is LocationCurve tlc && tlc.Curve.Length >= UnitUtils.ConvertToInternalUnits(0.30, UnitTypeId.Meters))
                        {
                            XYZ gatePos = tlc.Curve.Evaluate(0.25, normalized: true);
                            if (TryInsertValveOnPipe(doc, firstTrunk, gatePos, baseLevel, preferPressureValve: false, out string gateName))
                            {
                                fittingsCreated++;
                                logs.Add($"[NBR 5626] Registo de Gaveta de manutenção ('{gateName}') inserido na linha de distribuição.");
                            }
                        }
                    }
                }

                // Passada final: reconecta o que ficou solto e informa, com os ids, onde NÃO há joelho/tê
                var tubosValidos = todosTubos.Where(t => t.IsValidObject).Distinct().ToList();
                if (tubosValidos.Count > 0)
                {
                    doc.Regenerate();
                    PipeFittingAutoConnector.ConnectPipesWithElbows(doc, tubosValidos);
                    var pendencias = PipeFittingAutoConnector.ListarProblemasDeConexao(tubosValidos.Where(t => t.IsValidObject).ToList());
                    foreach (var pendencia in pendencias) RelatorioOperacao.RegistrarAviso(pendencia.Motivo, pendencia.Id);
                    if (pendencias.Count > 0)
                        logs.Add($"[Conexões] {pendencias.Count} ponto(s) do traçado ficaram sem joelho/tê. Os ids estão no relatório da operação; verifique as Preferências de Roteamento do tipo de tubo.");
                }

                tx.ConfirmarOuFalhar();
            }

            double totalLengthMeters = Math.Round(UnitUtils.ConvertFromInternalUnits(totalLengthFeet, UnitTypeId.Meters), 2);
            string planoLabel = request.RouteFromAbove ? "Por Cima (Entreforro)" : "Por Baixo (Piso)";
            string summary = $"Água Fria 3D ({planoLabel}): {activePoints.Count} ponto(s) em {plano.Ramais.Count} ramal(is) por parede, {pipesCreated} tubo(s) ({totalLengthMeters:F2} m), {fittingsCreated} conexão(ões) e {clashesAvoided} desvio(s) de estrutura/esquadrias.";

            return new RevitAutoRoutingResult(activePoints.Count, pipesCreated, fittingsCreated, clashesAvoided, totalLengthMeters, summary, logs);
        }

        // =====================================================================
        // 1b. ÁGUA FRIA/QUENTE PELO MOTOR NOVO (Extrator -> Core -> Construtor)
        // =====================================================================
        /// <summary>Retorna null quando o Core não gerou nenhum trecho (o motor anterior assume).</summary>
        private static RevitAutoRoutingResult? TentarTracadoPeloCore(
            Document doc, RevitAutoRoutingRequest request, List<DetectedRoutingPoint> pontos, Level baseLevel, double pisoM,
            bool aguaQuente, (string Name, Connector Connector, XYZ Origin, XYZ OutwardDirXY)? supply,
            ElementId pipeTypeId, ElementId systemTypeId, double diameterFeet, RoutingSpatialContext contextoUsuario, List<string> logs,
            bool multiPiso = false)
        {
            const double FtParaM = 0.3048;
            var contexto = request.AvoidSteelFrameClashes ? contextoUsuario : BuildArchitecturalAndSteelContext(doc);

            (string, double, double, double, double, double)? origem = supply is { } sp
                ? (sp.Name, sp.Origin.X, sp.Origin.Y, sp.Origin.Z, sp.OutwardDirXY.X, sp.OutwardDirXY.Y)
                : null;

            // redes de outros sistemas já presentes (ex.: água fria ao traçar a quente): o Core escalona cotas e afastamentos para não interceptá-las
            var redesExistentes = multiPiso ? null : ExtratorCenaRevit.LerRedesExistentes(doc, systemTypeId, pisoM - 0.5, pisoM + 3.5);
            var cena = ExtratorCenaRevit.Extrair(contexto, pontos, pisoM, request.InitialDiameterMm, multiPiso ? null : origem, request.AvoidSteelFrameClashes, out var idParaPonto, redesExistentes);
            cena = cena with { Ambientes = GeometriaAmbiente.MarcarHidraulicos(ExtratorCenaRevit.LerAmbientes(doc), cena.Aparelhos) };

            const double SeparacaoAguaQuenteM = 0.05;   // prancha: AQ corre paralela à AF, ~3–5 cm acima, na mesma parede
            const double SeparacaoAguaQuenteLateralM = 0.05;
            var opcoes = new OpcoesTracadoAF
            {
                Cotas = new OpcoesCotas { Modo = ModoPlanoRamal.AlturaFixa, AlturaRamalM = Math.Max(request.TrunkOffsetMeters, 0.10) },
                Sistema = aguaQuente ? "Água Quente" : "Água Fria",
                DiametroMm = request.InitialDiameterMm,
                // a prumada de água quente fica DENTRO da parede (5 cm para o lado do ambiente), não 15 cm à frente dela;
                // a separação AF × AQ vem das cotas (±0,15 m) e da posição dos conectores (quente à esquerda, fria à direita)
                OffsetLateralM = aguaQuente ? SeparacaoAguaQuenteLateralM : 0.0,
                OffsetCotaM = aguaQuente ? (request.RouteFromAbove ? -SeparacaoAguaQuenteM : SeparacaoAguaQuenteM) : 0.0
            };

            PlanoDeTracado plano;
            Func<double, ElementId>? nivelPorCota = null;
            Func<SegmentoTracado, ElementId?>? sistemaDoSegmento = null;
            ResultadoMultiPiso? resultadoMulti = null;
            if (multiPiso)
            {
                var pc = request.PontoCaixa;
                PontoCaixaAgua? caixa = pc != null && pc.TemCoordenadas
                    ? new PontoCaixaAgua(pc.XM, pc.YM, pc.ZM, string.Equals(pc.Modo, "Existente", StringComparison.OrdinalIgnoreCase) ? OrigemPontoCaixa.CaixaExistente : OrigemPontoCaixa.PontoClicado, pc.Descricao)
                    : null;
                if (!Enum.TryParse<ModoDistribuicaoVertical>(request.ModoDistribuicao, true, out var modoVertical)) modoVertical = ModoDistribuicaoVertical.Automatico;
                var rm = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = caixa, Modo = modoVertical, Af = opcoes });
                plano = rm.Plano;
                resultadoMulti = rm;
                logs.Add($"[Vertical] {(rm.Terreo ? "Casa térrea" : $"{rm.Pavimentos.Count} pavimentos")}; distribuição: {(rm.Terreo ? "Caixa → Barrilete → Coluna → Piso 1" : rm.ModoAdotado.ToString())}; barrilete na cota {rm.CotaBarrileteM:F2} m.");
                var niveis = Floor3DAndRiserContinuityService.ListarNiveis(doc);
                nivelPorCota = zFt => Floor3DAndRiserContinuityService.ResolveLevelIdForZ(niveis, zFt, baseLevel.Id);
                ElementId? sistemaVentilacao = null;   // resolvido uma vez, dentro da transação do construtor
                sistemaDoSegmento = seg =>
                {
                    if (!seg.Sistema.StartsWith("Ventila", StringComparison.OrdinalIgnoreCase)) return null;
                    if (sistemaVentilacao == null || sistemaVentilacao == ElementId.InvalidElementId || doc.GetElement(sistemaVentilacao) == null)
                    {
                        sistemaVentilacao = PipeNetworkHelper.GetOrCreateSystemTypeId(doc, MEPSystemClassification.Vent, "Ventilação Sanitária - Smart Hidro");
                        if (sistemaVentilacao != ElementId.InvalidElementId) doc.Regenerate();
                    }
                    return sistemaVentilacao == ElementId.InvalidElementId ? null : sistemaVentilacao;
                };
            }
            else plano = CoordenadorSistemasParede.Gerar(cena, opcoes);
            foreach (var alerta in plano.Alertas) logs.Add("[Planejamento] " + alerta);
            if (plano.Segmentos.Count == 0)
            {
                logs.Add("[Motor] O motor novo não gerou trechos; usado o motor anterior.");
                return null;
            }
            int foraDoAmbiente = AnalisePlanoTracado.Executar(plano, resultadoMulti, logs, cena.Ambientes);
            if (foraDoAmbiente > 0)
            {
                // a auditoria acusou tubo em ambiente sem aparelho ou em área externa: o usuário decide antes de criar
                var dlg = new Autodesk.Revit.UI.TaskDialog("Smart Hidro - traçado fora do ambiente hidráulico")
                {
                    MainInstruction = $"{foraDoAmbiente} ponto(s) do traçado passam por ambiente sem aparelho ou por área externa.",
                    MainContent = "Veja os avisos [Auditoria do traçado] no relatório. Criar os tubos mesmo assim?",
                    CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Yes | Autodesk.Revit.UI.TaskDialogCommonButtons.No,
                    DefaultButton = Autodesk.Revit.UI.TaskDialogResult.No
                };
                if (dlg.Show() != Autodesk.Revit.UI.TaskDialogResult.Yes)
                    throw new InvalidOperationException("Traçado cancelado: passa por ambiente sem aparelho ou área externa. Ajuste os pontos/ambientes e tente de novo.");
            }
            // traçado gerado de novo por cima do anterior: a rede fica duplicada (mesmas marcas "Tubo NN") e o dimensionamento
            // passa a mexer nas duas — inclusive nos tubos quebrados da antiga
            try
            {
                int anteriores = new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>()
                    .Count(tb => SmartHidroStorage.LerIdentidade(tb).StartsWith("BahrHidro", StringComparison.Ordinal)
                                 && (tb.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() ?? ElementId.InvalidElementId) == systemTypeId);
                if (anteriores > 0)
                {
                    string msg = $"Já existem {anteriores} tubo(s) de um traçado anterior do Smart Hidro neste sistema. O novo traçado será criado POR CIMA (rede duplicada). Apague o traçado anterior antes de gerar de novo.";
                    logs.Insert(0, "[Atenção] " + msg);
                    RelatorioOperacao.RegistrarAviso(msg);
                }
            }
            catch (Exception exDup) { RelatorioOperacao.Registrar(exDup, "Verificação de traçado anterior"); }
            if (supply.HasValue)
                logs.Add($"[Origem] '{supply.Value.Name}' ({(aguaQuente ? "aquecedor" : "reservatório/hidrômetro")}).");

            double pisoFeet = UnitUtils.ConvertToInternalUnits(pisoM, UnitTypeId.Meters);
            XYZ Pt(Ponto3 p) => new XYZ(p.X / FtParaM, p.Y / FtParaM, p.Z / FtParaM);
            int tubos = 0, conexoes = 0, tes = 0;
            double comprimentoM = 0;

            // 1ª tentativa: estrita (qualquer erro do Revit reverte tudo). Se o Revit reverter, 2ª tentativa tolerante: tubos recém-criados que o
            // Revit não consegue manter (trecho curto entre peças) são removidos e listados no relatório, em vez de perder o traçado inteiro.
            for (int tentativa = 0; ; tentativa++)
            {
            bool tolerante = tentativa > 0;
            tubos = 0; conexoes = 0; tes = 0; comprimentoM = 0;
            long idBase = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElementIds().Select(i => i.Value).DefaultIfEmpty(0L).Max();
            using (Transaction tx = tolerante
                ? SmartHidroTransacoes.CriarTolerante(doc, "Smart Hidro - Traçado Água 3D (motor Core)", id => id.Value > idBase)
                : SmartHidroTransacoes.Criar(doc, "Smart Hidro - Traçado Água 3D (motor Core)"))
            {
                tx.Start();

                var avisoTubo = GarantirConexoesPossiveis(doc, ref pipeTypeId, systemTypeId, baseLevel.Id, diameterFeet, request);
                if (avisoTubo != null) logs.Add(avisoTubo);

                var obra = ConstrutorRedeRevit.Construir(doc, plano, systemTypeId, pipeTypeId, baseLevel.Id, (seg, idx, tubo) =>
                {
                    if (seg.AparelhoId != null && idx == 0 && idParaPonto.TryGetValue(seg.AparelhoId, out var pt))
                        return $"BahrHidro|{pt.Name}|{pt.Weight.ToString("F2", CultureInfo.InvariantCulture)}|H={pt.PointHeightMeters.ToString("F2", CultureInfo.InvariantCulture)}m|Disc={request.DisciplineMode}";
                    return seg.AparelhoId != null ? $"BahrHidroAuto|Disc={request.DisciplineMode}" : FormatBahrHidroComment(tubo);
                }, nivelPorCota, sistemaDoSegmento);
                tubos = obra.Tubos.Count; conexoes = obra.Conexoes; tes = obra.Tes;
                comprimentoM = UnitUtils.ConvertFromInternalUnits(obra.ComprimentoFeet, UnitTypeId.Meters);

                // aparelhos sem trecho (já estão sobre o tubo): avisa, porque a identidade do ponto fica sem tubo
                var comTrecho = plano.Segmentos.Where(sg => sg.AparelhoId != null).Select(sg => sg.AparelhoId!).ToHashSet();
                foreach (var kv in idParaPonto.Where(kv => !comTrecho.Contains(kv.Key)))
                    logs.Add($"[Aviso] '{kv.Value.Name}': sem trecho próprio de ligação (o aparelho cai direto sobre a rede); confira a conexão.");

                // ligação real aos conectores: aparelhos e origem
                for (int s = 0; s < plano.Segmentos.Count; s++)
                {
                    var seg = plano.Segmentos[s];
                    var lista = obra.PorSegmento[s].Where(tb => tb.IsValidObject).ToList();
                    if (lista.Count == 0) continue;
                    XYZ inicio = Pt(seg.Pontos[0]);

                    if (seg.AparelhoId != null && idParaPonto.TryGetValue(seg.AparelhoId, out var ponto) &&
                        ponto.HostElementId.HasValue && doc.GetElement(new ElementId(ponto.HostElementId.Value)) is FamilyInstance fi)
                    {
                        Connector? alvo = aguaQuente ? ConectorQuenteDoAparelho(fi) : FindColdWaterConnector(fi);
                        // a ponta ligada ao aparelho é a mais perto do CONECTOR dele (a coluna exclusiva da descarga desce de cima até o ponto)
                        if (alvo == null)
                            logs.Add($"[Ponto de espera] '{ponto.Name}': a família não tem conector de água; o tubo termina no ponto da parede (ligação por flexível).");
                        else if (Math.Abs(alvo.CoordinateSystem.BasisZ.Z) > 0.7)
                            logs.Add($"[Ponto de espera] '{ponto.Name}': o conector da família aponta para {(alvo.CoordinateSystem.BasisZ.Z > 0 ? "cima" : "baixo")}; o tubo chega pela parede e a ligação ao aparelho é por flexível.");
                        XYZ referencia = alvo?.Origin ?? inicio;
                        Connector? ponta = lista.Select(tb => GetClosestConnector(tb, referencia)).Where(cn => cn != null)
                            .OrderBy(cn => cn!.Origin.DistanceTo(referencia)).FirstOrDefault();
                        LigarPontaAoConectorSeProximo(ponta, alvo, $"aparelho '{ponto.Name}'");
                    }
                    else if (seg.AparelhoId == null && supply.HasValue && s == 0 && seg.Rotulo.EndsWith("alimentação", StringComparison.Ordinal))
                    {
                        Connector? ponta = GetClosestConnector(lista[0], supply.Value.Origin);
                        LigarPontaAoConectorSeProximo(ponta, supply.Value.Connector, $"origem '{supply.Value.Name}'");
                        logs.Insert(0, $"Alimentação conectada em '{supply.Value.Name}'.");
                    }
                }

                // caixa d'água existente: liga a saída do barrilete ao conector da família
                if (multiPiso && request.PontoCaixa?.ElementId is long caixaId && doc.GetElement(new ElementId(caixaId)) is FamilyInstance caixaFi
                    && obra.PorSegmento.TryGetValue(0, out var listaSaida) && listaSaida.Count > 0)
                {
                    Connector? saidaCaixa = null;
                    var cs = caixaFi.MEPModel?.ConnectorManager?.Connectors;
                    if (cs != null) foreach (Connector c in cs) if (c.Domain == Domain.DomainPiping && (saidaCaixa == null || c.Origin.Z < saidaCaixa.Origin.Z)) saidaCaixa = c;
                    LigarPontaAoConectorSeProximo(GetClosestConnector(listaSaida[0], Pt(plano.Segmentos[0].Pontos[0])), saidaCaixa, "caixa d'água existente");
                }

                // registros: pressão na descida do chuveiro (1,10 m) e gaveta junto à origem
                if (request.InsertValvesAutomatically)
                {
                    for (int s = 0; s < plano.Segmentos.Count; s++)
                    {
                        var seg = plano.Segmentos[s];
                        if (seg.AparelhoId == null || !idParaPonto.TryGetValue(seg.AparelhoId, out var ponto)) continue;
                        double valveZFeet = UnitUtils.ConvertToInternalUnits(ponto.BaseZ + 1.10, UnitTypeId.Meters); // piso do próprio pavimento do ponto
                        bool chuveiro = ponto.FixtureCategory.Contains("Chuveiro", StringComparison.OrdinalIgnoreCase) || ponto.FixtureCategory.Contains("Ducha", StringComparison.OrdinalIgnoreCase);
                        if (!chuveiro) continue;
                        Pipe? vertical = obra.PorSegmento[s].FirstOrDefault(tb => tb.IsValidObject && IsVerticalPipeCoveringZ(tb, valveZFeet));
                        if (vertical?.Location is LocationCurve vlc &&
                            TryInsertValveOnPipe(doc, vertical, new XYZ(vlc.Curve.GetEndPoint(0).X, vlc.Curve.GetEndPoint(0).Y, valveZFeet), baseLevel, preferPressureValve: true, out string nomeValvula))
                        {
                            conexoes++;
                            logs.Add($"[NBR 5626] Registo de Pressão ('{nomeValvula}') inserido a H = 1,10 m para '{ponto.Name}'.");
                        }
                    }

                    // NBR 5626: registro de gaveta exclusivo na coluna de cada válvula de descarga
                    foreach (var reg in plano.Registros.Where(r => r.Tipo == "gaveta"))
                    {
                        XYZ alvoReg = Pt(reg.Ponto);
                        Pipe? tuboReg = obra.Tubos.Where(tb => tb.IsValidObject && tb.Location is LocationCurve lcr && lcr.Curve.Distance(alvoReg) < 0.02)
                            .FirstOrDefault();
                        if (tuboReg != null && TryInsertValveOnPipe(doc, tuboReg, alvoReg, baseLevel, preferPressureValve: false, out string nomeReg))
                        {
                            conexoes++;
                            logs.Add($"[NBR 5626] {reg.Rotulo}: '{nomeReg}' inserido.");
                        }
                        else logs.Add($"[Aviso] {reg.Rotulo}: não foi possível inserir o registro automaticamente; insira-o na coluna indicada.");
                    }

                    if (!multiPiso)
                    {
                    var raiz = plano.Segmentos[0].Pontos[^1];
                    XYZ raizFt = Pt(raiz);
                    Pipe? primeiro = obra.Tubos
                        .Where(tb => tb.IsValidObject && tb.Location is LocationCurve lc2 && lc2.Curve.Length >= UnitUtils.ConvertToInternalUnits(0.30, UnitTypeId.Meters)
                                     && Math.Abs(lc2.Curve.GetEndPoint(0).Z - lc2.Curve.GetEndPoint(1).Z) < 1e-3)
                        .OrderBy(tb => Math.Min(((LocationCurve)tb.Location).Curve.GetEndPoint(0).DistanceTo(raizFt), ((LocationCurve)tb.Location).Curve.GetEndPoint(1).DistanceTo(raizFt)))
                        .FirstOrDefault();
                    if (primeiro?.Location is LocationCurve plc &&
                        TryInsertValveOnPipe(doc, primeiro, plc.Curve.Evaluate(0.25, normalized: true), baseLevel, preferPressureValve: false, out string nomeGaveta))
                    {
                        conexoes++;
                        logs.Add($"[NBR 5626] Registo de Gaveta de manutenção ('{nomeGaveta}') inserido na linha de distribuição.");
                    }
                    }
                }

                var vivos = obra.Tubos.Where(tb => tb.IsValidObject).ToList();
                var pendencias = PipeFittingAutoConnector.ListarProblemasDeConexao(vivos);
                foreach (var pendencia in pendencias) RelatorioOperacao.RegistrarAviso(pendencia.Motivo, pendencia.Id);
                if (pendencias.Count > 0)
                    logs.Add($"[Conexões] {pendencias.Count} ponto(s) do traçado ficaram sem joelho/tê. Os ids estão no relatório da operação; verifique as Preferências de Roteamento do tipo de tubo.");

                if (multiPiso)
                {
                    try
                    {
                        MarcadorCaixaAgua.Remover(doc);   // a cruz provisória sai; a caixa 3D fica no ponto escolhido
                        bool caixaExistente = string.Equals(request.PontoCaixa?.Modo, "Existente", StringComparison.OrdinalIgnoreCase);
                        if (!caixaExistente && plano.Segmentos.Count > 0 && plano.Segmentos[0].Pontos.Count > 0)
                        {
                            var saidaCaixa3D = Pt(plano.Segmentos[0].Pontos[0]);
                            if (MarcadorCaixaAgua.CriarCaixaNaTransacao(doc, saidaCaixa3D) != null)
                                logs.Add($"[Caixa d'água] Bloco 3D criado em X={saidaCaixa3D.X * 0.3048:F2} m, Y={saidaCaixa3D.Y * 0.3048:F2} m, saída na cota {saidaCaixa3D.Z * 0.3048:F2} m; o barrilete parte dela.");
                        }
                    }
                    catch (System.Exception exMarc) { RelatorioOperacao.Registrar(exMarc); }
                }
                var estado = tx.Commit();
                if (estado == TransactionStatus.Committed)
                {
                    if (tolerante) RelatorioOperacao.RecuperadoPorNovaTentativa();
                    if (tolerante) logs.Add("[Recuperação] O Revit recusou a 1ª tentativa; o traçado foi refeito removendo os tubos curtos demais listados no relatório. Confira esses pontos e ligue-os manualmente.");
                    break;
                }
            }
            if (tolerante)
                throw new InvalidOperationException("O Revit reverteu o traçado mesmo após remover os trechos problemáticos. Nada foi criado. Veja o relatório (ids dos elementos) e o log em %APPDATA%\\BahrHidro\\Logs; ajuste os aparelhos muito próximos da parede/coluna e tente de novo.");
            logs.Add("[Recuperação] O Revit reverteu a 1ª tentativa (trechos curtos entre peças); refazendo em modo tolerante.");
            }

            string planoLabel = request.RouteFromAbove ? "Por Cima (Entreforro)" : "Por Baixo (Piso)";
            string summary = $"{(aguaQuente ? "Água Quente" : "Água Fria")} 3D ({planoLabel}, motor Core): {pontos.Count} ponto(s), {tubos} tubo(s) ({comprimentoM:F2} m), " +
                             $"{tes} tê(s), {conexoes} conexão(ões). Rede em árvore: trechos já traçados são reaproveitados, sem tubos paralelos.";
            return new RevitAutoRoutingResult(pontos.Count, tubos, conexoes, 0, Math.Round(comprimentoM, 2), summary, logs);
        }

        /// <summary>Teste prévio: o Revit cria joelho e tê para este tipo e diâmetro? Tenta outros tipos prontos antes de desistir.</summary>
        private static string? GarantirConexoesPossiveis(Document doc, ref ElementId pipeTypeId, ElementId systemTypeId, ElementId levelId, double diameterFeet, RevitAutoRoutingRequest request)
        {
            var escolhidoInicial = pipeTypeId;
            var teste = PipeFittingAutoConnector.VerificarConexoes(doc, pipeTypeId, systemTypeId, levelId, diameterFeet);
            if (!teste.Ok)
            {
                foreach (var alt in PipeRoutingProfileService.ListarPipeTypesProntos(doc))
                {
                    if (alt.Id == pipeTypeId) continue;
                    var t = PipeFittingAutoConnector.VerificarConexoes(doc, alt.Id, systemTypeId, levelId, diameterFeet);
                    if (t.Ok) { pipeTypeId = alt.Id; teste = t; break; }
                }
            }
            if (!teste.Ok)
                throw new InvalidOperationException(
                    $"O Revit não conseguiu criar joelho/tê para o tipo de tubo '{doc.GetElement(pipeTypeId)?.Name}' (Ø {request.InitialDiameterMm:F0} mm): {teste.Detalhe}\n\n" +
                    "Sem essas peças o traçado ficaria com tubos soltos ou em canto vivo, por isso nada foi criado.\n" +
                    "Confira, nas Preferências de Roteamento do tipo de tubo, se há joelho e tê/derivação cadastrados para esse diâmetro " +
                    "e se as famílias correspondentes estão carregadas no projeto.");
            return pipeTypeId != escolhidoInicial
                ? $"[Tubo] O tipo escolhido '{doc.GetElement(escolhidoInicial)?.Name}' não cria joelho/tê; foi usado '{doc.GetElement(pipeTypeId)?.Name}'. Complete as Preferências de Roteamento do tipo escolhido (Catálogo de Joelhos)."
                : null;
        }

        private static Connector? ConectorQuenteDoAparelho(FamilyInstance fi)
        {
            ConnectorSet? conns = fi.MEPModel?.ConnectorManager?.Connectors;
            if (conns == null) return null;
            foreach (Connector c in conns)
                if (c.Domain == Domain.DomainPiping && ConectorEhAguaQuente(c)) return c;
            return null;
        }

        /// <summary>Só liga quando as pontas estão a menos de 5 cm: ConnectTo entre conectores distantes deixaria a ligação lógica sem a física.</summary>
        private static void LigarPontaAoConectorSeProximo(Connector? ponta, Connector? alvo, string contexto)
        {
            if (ponta == null || alvo == null || ponta.IsConnected || alvo.IsConnected) return;
            if (ponta.Origin.DistanceTo(alvo.Origin) > UnitUtils.ConvertToInternalUnits(0.05, UnitTypeId.Meters))
            {
                RelatorioOperacao.RegistrarAviso($"Ligação ao {contexto} não feita: a ponta do tubo está a {UnitUtils.ConvertFromInternalUnits(ponta.Origin.DistanceTo(alvo.Origin), UnitTypeId.Centimeters):F1} cm do conector.");
                return;
            }
            // ligar direto só se o tubo chega de frente para o conector; em ângulo o Revit invalida a ligação ("direção oposta")
            // e pode desfazer a operação inteira — aí fica o ponto de espera, para ligar com flexível/joelho
            if (ponta.CoordinateSystem.BasisZ.DotProduct(alvo.CoordinateSystem.BasisZ) > -0.9)
            {
                RelatorioOperacao.RegistrarAviso($"Ligação ao {contexto} não feita: o tubo chega pela parede e o conector da família aponta em outra direção. Ponto de espera deixado no lugar (ligar por flexível).");
                return;
            }
            try { ponta.ConnectTo(alvo); } catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, $"Ligação ao {contexto}"); }
        }

        /// <summary>Esgoto pelo motor novo (Extrator -> Core NBR 8160 -> Construtor). Null = Core não gerou trechos.</summary>
        private static RevitAutoRoutingResult? TentarEsgotoPeloCore(
            Document doc, RevitAutoRoutingRequest request, List<DetectedRoutingPoint> pontos, Level baseLevel,
            ElementId pipeTypeId, ElementId systemTypeId, RoutingSpatialContext contexto, List<string> logs)
        {
            const double FtParaM = 0.3048;
            double pisoM = UnitUtils.ConvertFromInternalUnits(baseLevel.Elevation, UnitTypeId.Meters);
            if (pontos.Count > 0) pisoM = pontos.Min(p => p.BaseZ);

            var cena = ExtratorCenaRevit.Extrair(contexto, pontos, pisoM, 50, null, request.AvoidSteelFrameClashes, out var idParaPonto);
            var plano = GeradorTracadoEsgoto.Gerar(cena, new OpcoesTracadoEsgoto());
            foreach (var alerta in plano.Alertas) logs.Add("[Planejamento] " + alerta);
            if (plano.Segmentos.Count == 0)
            {
                logs.Add("[Motor] O motor novo de esgoto não gerou trechos; usado o motor anterior.");
                return null;
            }

            XYZ Pt(Ponto3 p) => new XYZ(p.X / FtParaM, p.Y / FtParaM, p.Z / FtParaM);
            var simbolo = FindSiphonedBoxFamilySymbol(doc);
            int tubos, conexoes, tes, caixasColocadas = 0;
            double comprimentoM;

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Esgoto 3D (motor Core, NBR 8160)"))
            {
                tx.Start();
                if (simbolo != null && !simbolo.IsActive) simbolo.Activate();
                var avisoTubo = GarantirConexoesPossiveis(doc, ref pipeTypeId, systemTypeId, baseLevel.Id, UnitUtils.ConvertToInternalUnits(100.0, UnitTypeId.Millimeters), request);
                if (avisoTubo != null) logs.Add(avisoTubo);

                var obra = ConstrutorRedeRevit.Construir(doc, plano, systemTypeId, pipeTypeId, baseLevel.Id, (seg, idx, tubo) =>
                    seg.AparelhoId != null && idx == 0 && idParaPonto.TryGetValue(seg.AparelhoId, out var pt)
                        ? $"BahrHidro|{pt.Name}|{pt.Weight.ToString("F2", CultureInfo.InvariantCulture)}|H={pt.PointHeightMeters.ToString("F2", CultureInfo.InvariantCulture)}m|Disc={request.DisciplineMode}"
                        : $"BahrHidroAuto|{seg.Rotulo}|DN{seg.DiametroMm:F0}|i={seg.CaimentoPercent:F1}%|Disc={request.DisciplineMode}");
                tubos = obra.Tubos.Count; conexoes = obra.Conexoes; tes = obra.Tes;
                comprimentoM = UnitUtils.ConvertFromInternalUnits(obra.ComprimentoFeet, UnitTypeId.Meters);

                // caixas sifonadas: família no piso, ligada aos tubos que chegam/saem (só se as pontas coincidem)
                foreach (var cx in plano.CaixasSifonadas)
                {
                    if (simbolo == null)
                    {
                        RelatorioOperacao.RegistrarAviso($"Caixa sifonada {cx.Id}: nenhuma família de caixa sifonada no projeto; carregue-a e insira no ponto indicado (o ramal termina na cota da entrada).");
                        continue;
                    }
                    try
                    {
                        var inst = doc.Create.NewFamilyInstance(Pt(cx.Topo), simbolo, baseLevel, StructuralType.NonStructural);
                        doc.Regenerate();
                        var (entradas, saida) = ConectoresDaCaixaSifonada(inst);
                        caixasColocadas++;
                        if (saida == null) { logs.Add($"[Aviso] A família '{simbolo.FamilyName}' não tem conectores identificáveis: {cx.Id} sem ligação."); continue; }
                        var tubosVivos = obra.Tubos.Where(tb => tb.IsValidObject).ToList();
                        foreach (var alvo in entradas.Append(saida))
                        {
                            var pipe = tubosVivos.OrderBy(tb => GetClosestConnector(tb, alvo.Origin)?.Origin.DistanceTo(alvo.Origin) ?? double.MaxValue).FirstOrDefault();
                            if (pipe != null) LigarPontaAoConectorSeProximo(GetClosestConnector(pipe, alvo.Origin), alvo, $"caixa sifonada {cx.Id}");
                        }
                    }
                    catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, $"Caixa sifonada {cx.Id}"); }
                }

                var vivos = obra.Tubos.Where(tb => tb.IsValidObject).ToList();
                var pendencias = PipeFittingAutoConnector.ListarProblemasDeConexao(vivos);
                foreach (var pendencia in pendencias) RelatorioOperacao.RegistrarAviso(pendencia.Motivo, pendencia.Id);
                if (pendencias.Count > 0)
                    logs.Add($"[Conexões] {pendencias.Count} ponto(s) do traçado ficaram sem conexão. Ids no relatório da operação; verifique as Preferências de Roteamento (joelho 45°/tê/Y).");
                tx.ConfirmarOuFalhar();
            }

            string summary = $"Esgoto 3D (motor Core, NBR 8160): {pontos.Count} ponto(s), {tubos} tubo(s) ({comprimentoM:F2} m), {plano.CaixasSifonadas.Count} caixa(s) sifonada(s) ({caixasColocadas} inserida(s)), " +
                             $"{tes} junção(ões), {conexoes} conexão(ões). Caimento contínuo até o coletor.";
            return new RevitAutoRoutingResult(pontos.Count, tubos, conexoes, 0, Math.Round(comprimentoM, 2), summary, logs);
        }

        // =====================================================================
        // 2. ESGOTO SANITÁRIO 3D COM CAIXA SIFONADA E DIMENSIONAMENTO POR UHC
        // =====================================================================
        private static RevitAutoRoutingResult ExecuteSanitarySewerRouting(Document doc, RevitAutoRoutingRequest request)
        {
            var logs = new List<string>();
            var activePoints = request.Points.Where(p => p.IsSelected).ToList();

            if (activePoints.Count == 0)
                throw new InvalidOperationException("Nenhum ponto selecionado na lista. Detecte os pontos (IFC/DWG) antes de traçar o esgoto.");

            var pipeTypeId = new ElementId(request.PipeTypeId); var systemTypeId = new ElementId(request.PipingSystemTypeId); if (doc.GetElement(pipeTypeId) is not PipeType ptChk || ptChk.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) || !PipeRoutingProfileService.PipeTypeEstaPronto(ptChk)) { var stChk = doc.GetElement(systemTypeId) as PipingSystemType; string sisChk = (stChk?.SystemClassification == MEPSystemClassification.Sanitary || stChk?.SystemClassification == MEPSystemClassification.Vent) ? "Esgoto" : (stChk?.SystemClassification == MEPSystemClassification.DomesticHotWater ? "AguaQuente" : "AguaFria"); var ptAuto = PipeRoutingProfileService.ObterOuPrepararPipeType(doc, sisChk); if (ptAuto != null) { pipeTypeId = ptAuto.Id; logs.Add("[Smart Hidro] Tubo ajustado: " + ptAuto.Name); RelatorioOperacao.RegistrarAviso($"O tipo de tubo escolhido não tinha joelho/tê nas Preferências de Roteamento (ou era 'Default'): foi usado '{ptAuto.Name}'."); } }

            if (doc.GetElement(pipeTypeId) is not PipeType)
                throw new InvalidOperationException("Selecione um Tipo de Tubo de Esgoto válido do template.");
            if (doc.GetElement(systemTypeId) is not PipingSystemType)
                throw new InvalidOperationException("Selecione um Sistema Sanitário válido do template.");

            Level? baseLevel = request.LevelId.HasValue
                ? doc.GetElement(new ElementId(request.LevelId.Value)) as Level
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();

            if (baseLevel == null)
                throw new InvalidOperationException("Nenhum Nível (Level) encontrado no projeto Revit.");

            var context = request.AvoidSteelFrameClashes
                ? BuildArchitecturalAndSteelContext(doc)
                : new RoutingSpatialContext(new List<WorldBox>(), new List<WorldBox>(), new List<WallAxisSegment>());

            if (request.UsarMotorCore)
            {
                try
                {
                    var viaCore = TentarEsgotoPeloCore(doc, request, activePoints, baseLevel, pipeTypeId, systemTypeId, context, logs);
                    if (viaCore != null) return viaCore;
                }
                catch (InvalidOperationException) { throw; }
                catch (System.Exception ex)
                {
                    RelatorioOperacao.Registrar(ex, "Motor Core de esgoto");
                    logs.Add("[Motor] Falha no motor novo de esgoto (" + ex.Message + "); usado o motor anterior.");
                }
            }

            // Cálculo total de UHC conforme ABNT NBR 8160
            int totalUhc = activePoints.Sum(GetFixtureUhc);
            bool hasToilet = activePoints.Any(IsToiletFixture);

            // Dimensionamento normativo pela soma de UHC — fonte única Nbr8160Tabelas (auditoria C10).
            // Até 160 UHC: Tabela 5 (ramal de esgoto); acima: Tabela 7 a 1% (subcoletor). Com bacia, DN ≥ 100.
            int dnMinimoSub = hasToilet ? 100 : 40;
            int dnSub = totalUhc <= 160
                ? BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.DnRamalDeEsgoto(totalUhc, dnMinimoSub)
                : BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.DnSubcoletor(totalUhc, 1.0);
            double subcollectorDnMm = dnSub;
            double subcollectorSlope = BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.DeclividadeMinimaPercent(dnSub) / 100.0;

            logs.Add($"Dimensionamento NBR 8160: Soma = {totalUhc} UHC → Subcoletor DN {subcollectorDnMm:F0} mm (declividade {(subcollectorSlope * 100):F1}%).");

            double collectorStartOffsetM = request.TrunkOffsetMeters < 0 ? request.TrunkOffsetMeters : -0.24;
            double collectorStartZ = baseLevel.Elevation + UnitUtils.ConvertToInternalUnits(collectorStartOffsetM, UnitTypeId.Meters);

            double diaSubcollectorFeet = UnitUtils.ConvertToInternalUnits(subcollectorDnMm, UnitTypeId.Millimeters);
            double dia100Feet = UnitUtils.ConvertToInternalUnits(100.0, UnitTypeId.Millimeters);
            double dia50Feet = UnitUtils.ConvertToInternalUnits(50.0, UnitTypeId.Millimeters);
            double dia40Feet = UnitUtils.ConvertToInternalUnits(40.0, UnitTypeId.Millimeters);

            var ptsFeet = activePoints.Select(p => new XYZ(
                UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters),
                UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters),
                UnitUtils.ConvertToInternalUnits(p.BaseZ, UnitTypeId.Meters))).ToList();

            double minX = ptsFeet.Min(p => p.X);
            double maxX = ptsFeet.Max(p => p.X);
            double minY = ptsFeet.Min(p => p.Y);
            double maxY = ptsFeet.Max(p => p.Y);

            bool trunkAlongX = (maxX - minX) >= (maxY - minY);
            double trunkConstCoord = trunkAlongX
                ? ptsFeet.Average(p => p.Y) + UnitUtils.ConvertToInternalUnits(0.45, UnitTypeId.Meters)
                : ptsFeet.Average(p => p.X) + UnitUtils.ConvertToInternalUnits(0.45, UnitTypeId.Meters);

            double firstAxisCoord = trunkAlongX ? minX : minY;

            // Separa aparelhos em 3 grupos normativos:
            // A) Vasos Sanitários (DN 100 direto no subcoletor)
            // B) Águas Servidas de Banheiro (Chuveiro, Lavatório, Bidê, Banheira -> Caixa Sifonada DN 40 -> Saída DN 50)
            // C) Cozinha / Lavanderia (Pia, Tanque, Máquina -> DN 50 direto no subcoletor/caixa de gordura)
            var toiletPoints = activePoints.Where(IsToiletFixture).ToList();
            var bathroomGreyPoints = activePoints.Where(IsBathroomGreywaterFixture).ToList();
            var kitchenLaundryPoints = activePoints
                .Except(toiletPoints)
                .Except(bathroomGreyPoints)
                .ToList();

            FamilySymbol? siphonedBoxSymbol = FindSiphonedBoxFamilySymbol(doc);

            int pipesCreated = 0;
            int fittingsCreated = 0;
            int clashesAvoided = 0;
            double totalLengthFeet = 0;

            var greyClusters = ClusterPointsByDistance(bathroomGreyPoints, 3.0);

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Esgoto 3D (Caixa Sifonada + UHC NBR 8160)"))
            {
                tx.Start();

                if (siphonedBoxSymbol != null && !siphonedBoxSymbol.IsActive)
                    siphonedBoxSymbol.Activate();

                var collectorNodes = new List<(double AxisCoord, XYZ Point, Connector? BranchConn)>();

                // --- GRUPO A: VASOS SANITÁRIOS (DN 100 mm, i = 1%) ---
                foreach (var pt in toiletPoints)
                {
                    int uhc = GetFixtureUhc(pt);
                    double origXFeet = UnitUtils.ConvertToInternalUnits(pt.X, UnitTypeId.Meters);
                    double origYFeet = UnitUtils.ConvertToInternalUnits(pt.Y, UnitTypeId.Meters);
                    double floorZFeet = UnitUtils.ConvertToInternalUnits(pt.BaseZ, UnitTypeId.Meters);
                    double subFloorZFeet = floorZFeet - UnitUtils.ConvertToInternalUnits(0.12, UnitTypeId.Meters);

                    double rawCoord = trunkAlongX ? origXFeet : origYFeet;
                    double adjCoord = EnsureUniqueTrunkCoord(rawCoord, collectorNodes.Select(n => n.AxisCoord).ToList());

                    double distAlongCollector = Math.Max(0, adjCoord - firstAxisCoord);
                    double collectorZAtJunction = collectorStartZ - (distAlongCollector * subcollectorSlope);

                    XYZ pCollector = trunkAlongX
                        ? new XYZ(adjCoord, trunkConstCoord, collectorZAtJunction)
                        : new XYZ(trunkConstCoord, adjCoord, collectorZAtJunction);

                    XYZ pFloor = new XYZ(origXFeet, origYFeet, floorZFeet);
                    XYZ pSubFloor = new XYZ(origXFeet, origYFeet, subFloorZFeet);
                    double horizDist = Math.Sqrt(Math.Pow(pCollector.X - pSubFloor.X, 2) + Math.Pow(pCollector.Y - pSubFloor.Y, 2));
                    double slopedEndZ = Math.Max(collectorZAtJunction + UnitUtils.ConvertToInternalUnits(0.03, UnitTypeId.Meters), subFloorZFeet - (horizDist * 0.01));
                    XYZ pBeforeDrop = new XYZ(pCollector.X, pCollector.Y, slopedEndZ);

                    var branchPoints = BuildCleanPolyline(new[] { pFloor, pSubFloor, pBeforeDrop, pCollector });
                    var branchPipes = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, dia100Feet, branchPoints, ref fittingsCreated);

                    if (branchPipes.Count > 0)
                    {
                        pipesCreated += branchPipes.Count;
                        totalLengthFeet += branchPipes.Sum(GetPipeLengthFeet);
                        Connector? endConn = GetClosestConnector(branchPipes[^1], pCollector);
                        collectorNodes.Add((adjCoord, pCollector, endConn));
                        logs.Add($"Ramal Primário: {pt.Name} ({uhc} UHC) → DN 100 mm (i = 1,0%).");
                    }
                }

                // --- GRUPO B: ÁGUAS SERVIDAS DE BANHEIRO -> CAIXA SIFONADA (DN 40 -> CS -> DN 50) ---
                for (int cIdx = 0; cIdx < greyClusters.Count; cIdx++)
                {
                    var cluster = greyClusters[cIdx];
                    double csXFeet = cluster.Average(p => UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters)) + UnitUtils.ConvertToInternalUnits(0.25, UnitTypeId.Meters);
                    double csYFeet = cluster.Average(p => UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters)) + UnitUtils.ConvertToInternalUnits(0.25, UnitTypeId.Meters);
                    double floorZFeet = UnitUtils.ConvertToInternalUnits(cluster[0].BaseZ, UnitTypeId.Meters);
                    double csBottomZFeet = floorZFeet - UnitUtils.ConvertToInternalUnits(0.14, UnitTypeId.Meters);

                    XYZ pBoxBottom = new XYZ(csXFeet, csYFeet, csBottomZFeet);
                    XYZ pBoxTop = new XYZ(csXFeet, csYFeet, floorZFeet);

                    // Auditoria E5: com família de caixa sifonada no template, os ramais chegam aos conectores de
                    // ENTRADA da família e a saída parte do conector de SAÍDA (ligação real). Antes a caixa era
                    // modelada também como um tubo DN 100 de 14 cm, contado no quantitativo como tubo, e os ramais
                    // terminavam no eixo desse tubo sem ligação.
                    var csEntradasLivres = new List<Connector>();
                    Connector? csSaida = null;
                    if (siphonedBoxSymbol != null)
                    {
                        try
                        {
                            var csInstancia = doc.Create.NewFamilyInstance(pBoxTop, siphonedBoxSymbol, baseLevel, StructuralType.NonStructural);
                            doc.Regenerate();
                            (csEntradasLivres, csSaida) = ConectoresDaCaixaSifonada(csInstancia);
                            if (csSaida == null)
                                logs.Add($"[Aviso] A família '{siphonedBoxSymbol.FamilyName}' não tem conectores de tubulação identificáveis: ramais não puderam ser ligados à caixa CS-{cIdx + 1:D2}.");
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh, $"Caixa sifonada CS-{cIdx + 1:D2}"); }
                    }

                    PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                    if (csSaida == null)
                    {
                        // Sem família com conectores: representação provisória (tubo DN 100) — sinalizada ao usuário
                        Pipe csBody = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, pBoxTop, pBoxBottom);
                        SetPipeDiameter(csBody, dia100Feet);
                        SetPipeComment(csBody, $"BahrHidro|Caixa Sifonada CS-{cIdx + 1:D2} (REPRESENTAÇÃO PROVISÓRIA — carregar família)|DN100x100x50|Disc={request.DisciplineMode}");
                        pipesCreated++;
                        totalLengthFeet += GetPipeLengthFeet(csBody);
                        RelatorioOperacao.RegistrarAviso($"Caixa sifonada CS-{cIdx + 1:D2} representada por tubo provisório (sem família com conectores no template): o quantitativo de tubos inclui esse trecho até a substituição.", csBody.Id);
                    }

                    int clusterUhc = cluster.Sum(GetFixtureUhc);
                    try
                    {
                        int dnCaixa = BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.DnCaixaSifonada(Math.Max(1, clusterUhc));
                        if (dnCaixa > 100)
                            logs.Add($"[NBR 8160 5.1.1.2] Caixa sifonada CS-{cIdx + 1:D2} recebe {clusterUhc} UHC: exige DN {dnCaixa} (DN 100 admite até 6 UHC).");
                    }
                    catch (BahrHidro.Core.Hydraulic.Sewer.NormativeLimitException ex)
                    {
                        logs.Add($"[NBR 8160 5.1.1.2] Caixa sifonada CS-{cIdx + 1:D2}: {ex.Message}");
                        RelatorioOperacao.RegistrarAviso($"Caixa sifonada CS-{cIdx + 1:D2}: {ex.Message}");
                    }
                    logs.Add($"[NBR 8160] Caixa Sifonada CS-{cIdx + 1:D2} (DN 100×100×50) criada para {cluster.Count} aparelho(s) ({clusterUhc} UHC).");

                    // Liga cada aparelho do banheiro na Caixa Sifonada com DN 40 mm (i = 2%)
                    foreach (var pt in cluster)
                    {
                        int uhc = GetFixtureUhc(pt);
                        double origXFeet = UnitUtils.ConvertToInternalUnits(pt.X, UnitTypeId.Meters);
                        double origYFeet = UnitUtils.ConvertToInternalUnits(pt.Y, UnitTypeId.Meters);

                        bool isFloorDrainFixture = pt.FixtureCategory.Contains("Chuveiro", StringComparison.OrdinalIgnoreCase) ||
                                                   pt.FixtureCategory.Contains("Banheira", StringComparison.OrdinalIgnoreCase);

                        double startZFeet = isFloorDrainFixture
                            ? floorZFeet
                            : floorZFeet + UnitUtils.ConvertToInternalUnits(0.50, UnitTypeId.Meters);

                        double dropXFeet = origXFeet;
                        double dropYFeet = origYFeet;

                        if (!isFloorDrainFixture && request.AvoidSteelFrameClashes)
                        {
                            if (TrySnapPointToNearestWall(origXFeet, origYFeet, startZFeet, XYZ.BasisY, context.Walls, out double sx, out double sy, out _))
                            {
                                dropXFeet = sx;
                                dropYFeet = sy;
                            }

                            double clearance = (dia40Feet / 2.0) + UnitUtils.ConvertToInternalUnits(0.035, UnitTypeId.Meters);
                            if (FindSafeVerticalDrop(dropXFeet, dropYFeet, csBottomZFeet, startZFeet, clearance, trunkAlongX,
                                context.SteelObstacles, context.OpeningObstacles, out double safeX, out double safeY, out string reason))
                            {
                                dropXFeet = safeX;
                                dropYFeet = safeY;
                                clashesAvoided++;
                                logs.Add($"[{reason}] Descida '{pt.Name}' deslocada para vão livre.");
                            }
                        }

                        double subFloorStartZ = floorZFeet - UnitUtils.ConvertToInternalUnits(0.08, UnitTypeId.Meters);
                        XYZ pSubFloor = new XYZ(dropXFeet, dropYFeet, subFloorStartZ);
                        double horizDist = Math.Sqrt(Math.Pow(pBoxBottom.X - pSubFloor.X, 2) + Math.Pow(pBoxBottom.Y - pSubFloor.Y, 2));
                        double entryZ = Math.Max(csBottomZFeet + UnitUtils.ConvertToInternalUnits(0.02, UnitTypeId.Meters), subFloorStartZ - (horizDist * 0.02));
                        XYZ pBoxEntry = new XYZ(pBoxBottom.X, pBoxBottom.Y, entryZ);
                        Connector? entradaUsada = null;
                        if (csEntradasLivres.Count > 0)
                        {
                            entradaUsada = csEntradasLivres.OrderBy(c => c.Origin.DistanceTo(pSubFloor)).First();
                            csEntradasLivres.Remove(entradaUsada);
                            pBoxEntry = entradaUsada.Origin;
                        }

                        var rawPts = new List<XYZ>();
                        if (!isFloorDrainFixture)
                            rawPts.Add(new XYZ(dropXFeet, dropYFeet, startZFeet));
                        rawPts.Add(pSubFloor);
                        rawPts.Add(pBoxEntry);

                        var greyBranch = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, dia40Feet, BuildCleanPolyline(rawPts), ref fittingsCreated);
                        if (greyBranch.Count > 0 && entradaUsada != null)
                            LigarPontaAoConector(greyBranch[^1], entradaUsada, $"ramal de {pt.Name} → CS-{cIdx + 1:D2}");
                        if (greyBranch.Count > 0)
                        {
                            pipesCreated += greyBranch.Count;
                            totalLengthFeet += greyBranch.Sum(GetPipeLengthFeet);
                            logs.Add($"  ↳ Ramal Descarga: {pt.Name} ({uhc} UHC) → Caixa Sifonada CS-{cIdx + 1:D2} em DN 40 mm (i = 2,0%).");
                        }
                    }

                    // Saída da Caixa Sifonada em DN 50 mm (i = 2%) até o Subcoletor Principal
                    double rawCsCoord = trunkAlongX ? pBoxBottom.X : pBoxBottom.Y;
                    double adjCsCoord = EnsureUniqueTrunkCoord(rawCsCoord, collectorNodes.Select(n => n.AxisCoord).ToList());

                    double distAlongCollector = Math.Max(0, adjCsCoord - firstAxisCoord);
                    double collectorZAtJunction = collectorStartZ - (distAlongCollector * subcollectorSlope);

                    XYZ pCollector = trunkAlongX
                        ? new XYZ(adjCsCoord, trunkConstCoord, collectorZAtJunction)
                        : new XYZ(trunkConstCoord, adjCsCoord, collectorZAtJunction);

                    double outHoriz = Math.Sqrt(Math.Pow(pCollector.X - pBoxBottom.X, 2) + Math.Pow(pCollector.Y - pBoxBottom.Y, 2));
                    double outEndZ = Math.Max(collectorZAtJunction + UnitUtils.ConvertToInternalUnits(0.02, UnitTypeId.Meters), csBottomZFeet - (outHoriz * 0.02));
                    XYZ pBeforeDrop = new XYZ(pCollector.X, pCollector.Y, outEndZ);

                    XYZ pInicioSaida = csSaida?.Origin ?? pBoxBottom;
                    var csOutletPts = BuildCleanPolyline(new[] { pInicioSaida, pBeforeDrop, pCollector });
                    var csOutletPipes = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, dia50Feet, csOutletPts, ref fittingsCreated);
                    if (csOutletPipes.Count > 0 && csSaida != null)
                        LigarPontaAoConector(csOutletPipes[0], csSaida, $"saída da CS-{cIdx + 1:D2}");

                    if (csOutletPipes.Count > 0)
                    {
                        pipesCreated += csOutletPipes.Count;
                        totalLengthFeet += csOutletPipes.Sum(GetPipeLengthFeet);
                        Connector? endConn = GetClosestConnector(csOutletPipes[^1], pCollector);
                        collectorNodes.Add((adjCsCoord, pCollector, endConn));
                    }
                }

                // --- GRUPO C: COZINHA / LAVANDERIA (DN 50 mm, i = 2% direto no Subcoletor) ---
                foreach (var pt in kitchenLaundryPoints)
                {
                    int uhc = GetFixtureUhc(pt);
                    double origXFeet = UnitUtils.ConvertToInternalUnits(pt.X, UnitTypeId.Meters);
                    double origYFeet = UnitUtils.ConvertToInternalUnits(pt.Y, UnitTypeId.Meters);
                    double floorZFeet = UnitUtils.ConvertToInternalUnits(pt.BaseZ, UnitTypeId.Meters);
                    double startZFeet = floorZFeet + UnitUtils.ConvertToInternalUnits(0.55, UnitTypeId.Meters);
                    double subFloorZFeet = floorZFeet - UnitUtils.ConvertToInternalUnits(0.10, UnitTypeId.Meters);

                    double dropXFeet = origXFeet;
                    double dropYFeet = origYFeet;

                    if (request.AvoidSteelFrameClashes)
                    {
                        if (TrySnapPointToNearestWall(origXFeet, origYFeet, startZFeet, XYZ.BasisY, context.Walls, out double sx, out double sy, out _))
                        {
                            dropXFeet = sx;
                            dropYFeet = sy;
                        }

                        double clearance = (dia50Feet / 2.0) + UnitUtils.ConvertToInternalUnits(0.035, UnitTypeId.Meters);
                        if (FindSafeVerticalDrop(dropXFeet, dropYFeet, subFloorZFeet, startZFeet, clearance, trunkAlongX,
                            context.SteelObstacles, context.OpeningObstacles, out double safeX, out double safeY, out string reason))
                        {
                            dropXFeet = safeX;
                            dropYFeet = safeY;
                            clashesAvoided++;
                            logs.Add($"[{reason}] Descida '{pt.Name}' deslocada para vão livre.");
                        }
                    }

                    double rawCoord = trunkAlongX ? dropXFeet : dropYFeet;
                    double adjCoord = EnsureUniqueTrunkCoord(rawCoord, collectorNodes.Select(n => n.AxisCoord).ToList());

                    double distAlongCollector = Math.Max(0, adjCoord - firstAxisCoord);
                    double collectorZAtJunction = collectorStartZ - (distAlongCollector * subcollectorSlope);

                    XYZ pCollector = trunkAlongX
                        ? new XYZ(adjCoord, trunkConstCoord, collectorZAtJunction)
                        : new XYZ(trunkConstCoord, adjCoord, collectorZAtJunction);

                    XYZ pWallStart = new XYZ(dropXFeet, dropYFeet, startZFeet);
                    XYZ pSubFloor = new XYZ(dropXFeet, dropYFeet, subFloorZFeet);
                    double horizDist = Math.Sqrt(Math.Pow(pCollector.X - pSubFloor.X, 2) + Math.Pow(pCollector.Y - pSubFloor.Y, 2));
                    double slopedEndZ = Math.Max(collectorZAtJunction + UnitUtils.ConvertToInternalUnits(0.02, UnitTypeId.Meters), subFloorZFeet - (horizDist * 0.02));
                    XYZ pBeforeDrop = new XYZ(pCollector.X, pCollector.Y, slopedEndZ);

                    var branchPoints = BuildCleanPolyline(new[] { pWallStart, pSubFloor, pBeforeDrop, pCollector });
                    var branchPipes = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, dia50Feet, branchPoints, ref fittingsCreated);

                    if (branchPipes.Count > 0)
                    {
                        pipesCreated += branchPipes.Count;
                        totalLengthFeet += branchPipes.Sum(GetPipeLengthFeet);
                        Connector? endConn = GetClosestConnector(branchPipes[^1], pCollector);
                        collectorNodes.Add((adjCoord, pCollector, endConn));
                        logs.Add($"Ramal Cozinha/Serviço: {pt.Name} ({uhc} UHC) → DN 50 mm (i = 2,0%).");
                    }
                }

                // --- SUBCOLETOR PRINCIPAL DIMENSIONADO POR UHC + TUBO DE QUEDA ---
                var orderedCollector = collectorNodes.OrderBy(n => n.AxisCoord).ToList();
                if (orderedCollector.Count > 0)
                {
                    var lastNode = orderedCollector[^1];
                    double outletCoord = lastNode.AxisCoord + UnitUtils.ConvertToInternalUnits(0.60, UnitTypeId.Meters);
                    double outletZ = lastNode.Point.Z - UnitUtils.ConvertToInternalUnits(0.60 * subcollectorSlope, UnitTypeId.Meters);
                    XYZ pOutletTop = trunkAlongX
                        ? new XYZ(outletCoord, trunkConstCoord, outletZ)
                        : new XYZ(trunkConstCoord, outletCoord, outletZ);

                    orderedCollector.Add((outletCoord, pOutletTop, null));

                    var collectorPipes = new List<Pipe>();
                    for (int i = 0; i < orderedCollector.Count - 1; i++)
                    {
                        XYZ a = orderedCollector[i].Point;
                        XYZ b = orderedCollector[i + 1].Point;
                        if (a.DistanceTo(b) < MinSegmentFeet) continue;

                        PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                        Pipe cPipe = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, a, b);
                        SetPipeDiameter(cPipe, diaSubcollectorFeet);
                        SetPipeComment(cPipe, $"BahrHidroAuto|Disc={request.DisciplineMode}");
                        collectorPipes.Add(cPipe);
                        pipesCreated++;
                        totalLengthFeet += GetPipeLengthFeet(cPipe);
                    }
                    PipeFittingAutoConnector.ConnectPipesWithElbows(doc, collectorPipes);


                    XYZ pDropDown = new XYZ(pOutletTop.X, pOutletTop.Y, pOutletTop.Z - UnitUtils.ConvertToInternalUnits(0.80, UnitTypeId.Meters));
                    PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                    Pipe dropPipe = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, pOutletTop, pDropDown);
                    SetPipeDiameter(dropPipe, diaSubcollectorFeet);
                    SetPipeComment(dropPipe, $"BahrHidroAuto|Disc={request.DisciplineMode}");
                    pipesCreated++;
                    totalLengthFeet += GetPipeLengthFeet(dropPipe);

                    if (collectorPipes.Count > 0)
                    {
                        Connector? c1 = GetClosestConnector(collectorPipes[^1], pOutletTop);
                        Connector? c2 = GetClosestConnector(dropPipe, pOutletTop);
                        if (c1 != null && c2 != null)
                        {
                            try { doc.Create.NewElbowFitting(c1, c2); fittingsCreated++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                    }

                    for (int i = 0; i < orderedCollector.Count; i++)
                    {
                        var node = orderedCollector[i];
                        if (node.BranchConn == null) continue;

                        var touching = new List<Connector>();
                        foreach (var cp in collectorPipes)
                        {
                            Connector? c = GetClosestConnector(cp, node.Point);
                            if (c != null && c.Origin.DistanceTo(node.Point) <= ConnectorToleranceFeet)
                                touching.Add(c);
                        }

                        if (touching.Count == 1)
                        {
                            try { doc.Create.NewElbowFitting(touching[0], node.BranchConn); fittingsCreated++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                        else if (touching.Count >= 2)
                        {
                            try { doc.Create.NewTeeFitting(touching[0], touching[1], node.BranchConn); fittingsCreated++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                    }
                }

                tx.ConfirmarOuFalhar();
            }

            double totalLengthMeters = Math.Round(UnitUtils.ConvertFromInternalUnits(totalLengthFeet, UnitTypeId.Meters), 2);
            string summary = $"Esgoto 3D NBR 8160 ({totalUhc} UHC → Subcoletor DN {subcollectorDnMm:F0}): {activePoints.Count} aparelho(s), {greyClusters.Count} Caixa(s) Sifonada(s), {pipesCreated} tubo(s) ({totalLengthMeters:F2} m).";

            return new RevitAutoRoutingResult(activePoints.Count, pipesCreated, fittingsCreated, clashesAvoided, totalLengthMeters, summary, logs);
        }

        // =====================================================================
        // 3. ÁGUA QUENTE 3D (ABNT NBR 5626:2020 — AFASTADA DA ÁGUA FRIA)
        // =====================================================================
        private static RevitAutoRoutingResult ExecuteHotWaterRouting(Document doc, RevitAutoRoutingRequest request)
        {
            var logs = new List<string>();
            var hotCategories = new[] { "Chuveiro", "Lavatório", "Pia de Cozinha", "Banheira", "Bidê" };

            var hotPoints = request.Points
                .Where(p => p.IsSelected && hotCategories.Any(c => p.FixtureCategory.Contains(c, StringComparison.OrdinalIgnoreCase)))
                .Select(p => new DetectedRoutingPoint
                {
                    IsSelected = true,
                    Name = $"{p.Name} (AQ)",
                    FixtureCategory = p.FixtureCategory,
                    SourceType = p.SourceType,
                    X = Math.Round(p.X + (Math.Abs(p.OutwardDirY) >= Math.Abs(p.OutwardDirX) ? 0.15 : 0.0), 3),
                    Y = Math.Round(p.Y + (Math.Abs(p.OutwardDirY) >= Math.Abs(p.OutwardDirX) ? 0.0 : 0.15), 3),
                    BaseZ = p.BaseZ,
                    PointHeightMeters = p.PointHeightMeters,
                    OutwardDirX = p.OutwardDirX,
                    OutwardDirY = p.OutwardDirY,
                    Weight = p.Weight,
                    HostElementId = null
                })
                .ToList();

            if (hotPoints.Count == 0)
                throw new InvalidOperationException("Nenhum aparelho consumidor de Água Quente (Chuveiro, Lavatório, Pia ou Banheira) foi encontrado na lista.");

            logs.Add($"Filtro NBR 5626:2020: {hotPoints.Count} ponto(s) de Água Quente selecionado(s) com afastamento lateral de 15 cm da rede fria.");

            var hwRequest = request with
            {
                DisciplineMode = "HotWater",
                Points = hotPoints
            };

            var baseRes = ExecuteColdWaterRouting(doc, hwRequest);
            logs.AddRange(baseRes.Logs);

            string planoLabel = request.RouteFromAbove ? "Por Cima (Entreforro)" : "Por Baixo (Piso)";
            string summary = $"Água Quente 3D ({planoLabel}): {hotPoints.Count} ponto(s), {baseRes.PipesCreated} tubo(s) ({baseRes.TotalLengthMeters:F2} m), {baseRes.FittingsCreated} conexão(ões) e {baseRes.SteelClashesAvoided} desvio(s).";

            return new RevitAutoRoutingResult(
                hotPoints.Count,
                baseRes.PipesCreated,
                baseRes.FittingsCreated,
                baseRes.SteelClashesAvoided,
                baseRes.TotalLengthMeters,
                summary,
                logs);
        }

        // =====================================================================
        // 4. VENTILAÇÃO SANITÁRIA 3D (ABNT NBR 8160 — DN 50 MM)
        // =====================================================================
        private static RevitAutoRoutingResult ExecuteVentilationRouting(Document doc, RevitAutoRoutingRequest request)
        {
            var logs = new List<string>();
            var activePoints = request.Points.Where(p => p.IsSelected).ToList();

            if (activePoints.Count == 0)
                throw new InvalidOperationException("Nenhum ponto selecionado. Detecte os aparelhos (IFC/DWG) antes de gerar a ventilação.");

            var pipeTypeId = new ElementId(request.PipeTypeId); var systemTypeId = new ElementId(request.PipingSystemTypeId); if (doc.GetElement(pipeTypeId) is not PipeType ptChk || ptChk.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) || !PipeRoutingProfileService.PipeTypeEstaPronto(ptChk)) { var stChk = doc.GetElement(systemTypeId) as PipingSystemType; string sisChk = (stChk?.SystemClassification == MEPSystemClassification.Sanitary || stChk?.SystemClassification == MEPSystemClassification.Vent) ? "Esgoto" : (stChk?.SystemClassification == MEPSystemClassification.DomesticHotWater ? "AguaQuente" : "AguaFria"); var ptAuto = PipeRoutingProfileService.ObterOuPrepararPipeType(doc, sisChk); if (ptAuto != null) { pipeTypeId = ptAuto.Id; logs.Add("[Smart Hidro] Tubo ajustado: " + ptAuto.Name); RelatorioOperacao.RegistrarAviso($"O tipo de tubo escolhido não tinha joelho/tê nas Preferências de Roteamento (ou era 'Default'): foi usado '{ptAuto.Name}'."); } }

            if (doc.GetElement(pipeTypeId) is not PipeType)
                throw new InvalidOperationException("Selecione um Tipo de Tubo válido do template.");
            if (doc.GetElement(systemTypeId) is not PipingSystemType)
                throw new InvalidOperationException("Selecione um Sistema de Ventilação/Sanitário válido do template.");

            Level? baseLevel = request.LevelId.HasValue
                ? doc.GetElement(new ElementId(request.LevelId.Value)) as Level
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();

            if (baseLevel == null)
                throw new InvalidOperationException("Nenhum Nível (Level) encontrado no projeto Revit.");

            var context = request.AvoidSteelFrameClashes
                ? BuildArchitecturalAndSteelContext(doc)
                : new RoutingSpatialContext(new List<WorldBox>(), new List<WorldBox>(), new List<WallAxisSegment>());

            var ventClusters = ClusterPointsByDistance(activePoints, 2.50).Select(c => c[0]).ToList();

            double dia50Feet = UnitUtils.ConvertToInternalUnits(50.0, UnitTypeId.Millimeters);
            double topVentZ = baseLevel.Elevation + UnitUtils.ConvertToInternalUnits(Math.Max(2.80, request.TrunkOffsetMeters), UnitTypeId.Meters);
            double bottomVentZ = baseLevel.Elevation - UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);

            int pipesCreated = 0;
            int fittingsCreated = 0;
            int clashesAvoided = 0;
            double totalLengthFeet = 0;

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Ventilação Sanitária 3D (NBR 8160)"))
            {
                tx.Start();

                for (int i = 0; i < ventClusters.Count; i++)
                {
                    var anchor = ventClusters[i];
                    double xFeet = UnitUtils.ConvertToInternalUnits(anchor.X, UnitTypeId.Meters);
                    double yFeet = UnitUtils.ConvertToInternalUnits(anchor.Y, UnitTypeId.Meters);

                    double safeX = xFeet + UnitUtils.ConvertToInternalUnits(0.20, UnitTypeId.Meters);
                    double safeY = yFeet;

                    if (request.AvoidSteelFrameClashes)
                    {
                        if (TrySnapPointToNearestWall(safeX, safeY, baseLevel.Elevation + 1.0, XYZ.BasisY, context.Walls, out double sx, out double sy, out _))
                        {
                            safeX = sx;
                            safeY = sy;
                        }

                        double clearance = (dia50Feet / 2.0) + UnitUtils.ConvertToInternalUnits(0.035, UnitTypeId.Meters);
                        bool shifted = FindSafeVerticalDrop(
                            safeX, safeY, bottomVentZ, topVentZ, clearance, preferShiftAlongX: true,
                            context.SteelObstacles, context.OpeningObstacles,
                            out double outX, out double outY, out string reason);

                        if (shifted)
                        {
                            safeX = outX;
                            safeY = outY;
                            clashesAvoided++;
                            logs.Add($"[{reason}] Coluna de Ventilação {i + 1:D2} deslocada para vão livre.");
                        }
                    }

                    XYZ pBottom = new XYZ(safeX, safeY, bottomVentZ);
                    XYZ pTop = new XYZ(safeX, safeY, topVentZ);

                    PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                    Pipe ventPipe = Pipe.Create(doc, systemTypeId, pipeTypeId, baseLevel.Id, pBottom, pTop);
                    SetPipeDiameter(ventPipe, dia50Feet);
                    SetPipeComment(ventPipe, $"BahrHidroAuto|Disc={request.DisciplineMode}");
                    pipesCreated++;
                    totalLengthFeet += GetPipeLengthFeet(ventPipe);

                    logs.Add($"Coluna de Ventilação {i + 1:D2} (DN 50 mm): subindo de -0,15 m até +{UnitUtils.ConvertFromInternalUnits(topVentZ - baseLevel.Elevation, UnitTypeId.Meters):F2} m.");
                }

                tx.ConfirmarOuFalhar();
            }

            double totalLengthMeters = Math.Round(UnitUtils.ConvertFromInternalUnits(totalLengthFeet, UnitTypeId.Meters), 2);
            string summary = $"Ventilação 3D (NBR 8160): {ventClusters.Count} coluna(s) DN 50 mm criada(s) ({totalLengthMeters:F2} m) e {clashesAvoided} desvio(s).";

            return new RevitAutoRoutingResult(ventClusters.Count, pipesCreated, fittingsCreated, clashesAvoided, totalLengthMeters, summary, logs);
        }

        // =====================================================================
        // 5. ÁGUAS PLUVIAIS 3D (ABNT NBR 10844 — CONDUTORES)
        // =====================================================================
        private static RevitAutoRoutingResult ExecuteStormDrainageRouting(Document doc, RevitAutoRoutingRequest request)
        {
            var logs = new List<string>();
            var pipeTypeId = new ElementId(request.PipeTypeId); var systemTypeId = new ElementId(request.PipingSystemTypeId); if (doc.GetElement(pipeTypeId) is not PipeType ptChk || ptChk.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) || !PipeRoutingProfileService.PipeTypeEstaPronto(ptChk)) { var stChk = doc.GetElement(systemTypeId) as PipingSystemType; string sisChk = (stChk?.SystemClassification == MEPSystemClassification.Sanitary || stChk?.SystemClassification == MEPSystemClassification.Vent) ? "Esgoto" : (stChk?.SystemClassification == MEPSystemClassification.DomesticHotWater ? "AguaQuente" : "AguaFria"); var ptAuto = PipeRoutingProfileService.ObterOuPrepararPipeType(doc, sisChk); if (ptAuto != null) { pipeTypeId = ptAuto.Id; logs.Add("[Smart Hidro] Tubo ajustado: " + ptAuto.Name); RelatorioOperacao.RegistrarAviso($"O tipo de tubo escolhido não tinha joelho/tê nas Preferências de Roteamento (ou era 'Default'): foi usado '{ptAuto.Name}'."); } }

            if (doc.GetElement(pipeTypeId) is not PipeType)
                throw new InvalidOperationException("Selecione um Tipo de Tubo válido do template.");
            if (doc.GetElement(systemTypeId) is not PipingSystemType)
                throw new InvalidOperationException("Selecione um Sistema de Tubulação válido do template.");

            Level? baseLevel = request.LevelId.HasValue
                ? doc.GetElement(new ElementId(request.LevelId.Value)) as Level
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();

            if (baseLevel == null)
                throw new InvalidOperationException("Nenhum Nível (Level) encontrado no projeto Revit.");

            var context = request.AvoidSteelFrameClashes
                ? BuildArchitecturalAndSteelContext(doc)
                : new RoutingSpatialContext(new List<WorldBox>(), new List<WorldBox>(), new List<WallAxisSegment>());

            var roofBoxes = new List<WorldBox>();
            CollectRoofsFromDoc(doc, Transform.Identity, roofBoxes);

            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;
                CollectRoofsFromDoc(linkDoc, link.GetTotalTransform(), roofBoxes);
            }

            double minX, maxX, minY, maxY, eaveZFeet;
            double roofAreaM2 = 0;

            if (roofBoxes.Count > 0)
            {
                minX = roofBoxes.Min(b => b.MinX);
                maxX = roofBoxes.Max(b => b.MaxX);
                minY = roofBoxes.Min(b => b.MinY);
                maxY = roofBoxes.Max(b => b.MaxY);
                eaveZFeet = roofBoxes.Min(b => b.MinZ);

                double dxM = UnitUtils.ConvertFromInternalUnits(maxX - minX, UnitTypeId.Meters);
                double dyM = UnitUtils.ConvertFromInternalUnits(maxY - minY, UnitTypeId.Meters);
                roofAreaM2 = Math.Round(dxM * dyM, 2);
                logs.Add($"Cobertura detectada ({roofBoxes.Count} elemento(s)): projeção de {dxM:F2} m × {dyM:F2} m ({roofAreaM2:F2} m²).");
            }
            else if (request.Points.Count > 0)
            {
                double eaveMargin = UnitUtils.ConvertToInternalUnits(0.60, UnitTypeId.Meters);
                minX = request.Points.Min(p => UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters)) - eaveMargin;
                maxX = request.Points.Max(p => UnitUtils.ConvertToInternalUnits(p.X, UnitTypeId.Meters)) + eaveMargin;
                minY = request.Points.Min(p => UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters)) - eaveMargin;
                maxY = request.Points.Max(p => UnitUtils.ConvertToInternalUnits(p.Y, UnitTypeId.Meters)) + eaveMargin;
                eaveZFeet = baseLevel.Elevation + UnitUtils.ConvertToInternalUnits(Math.Max(2.80, request.TrunkOffsetMeters), UnitTypeId.Meters);

                double dxM = UnitUtils.ConvertFromInternalUnits(maxX - minX, UnitTypeId.Meters);
                double dyM = UnitUtils.ConvertFromInternalUnits(maxY - minY, UnitTypeId.Meters);
                roofAreaM2 = Math.Round(dxM * dyM, 2);
                logs.Add($"Nenhuma cobertura explícita encontrada: projeção estimada pela planta ({dxM:F2} m × {dyM:F2} m).");
            }
            else
            {
                throw new InvalidOperationException("Nenhuma cobertura (Telhado) ou ponto de referência encontrado para posicionar os condutores pluviais.");
            }

            double insetFeet = UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);
            if ((maxX - minX) <= insetFeet * 3 || (maxY - minY) <= insetFeet * 3)
                insetFeet = 0;

            var corners = new[]
            {
                (Name: "Condutor Pluvial AP-01 (SO)", X: minX + insetFeet, Y: minY + insetFeet, OutDir: new XYZ(-1, -1, 0).Normalize()),
                (Name: "Condutor Pluvial AP-02 (SE)", X: maxX - insetFeet, Y: minY + insetFeet, OutDir: new XYZ(1, -1, 0).Normalize()),
                (Name: "Condutor Pluvial AP-03 (NO)", X: minX + insetFeet, Y: maxY - insetFeet, OutDir: new XYZ(-1, 1, 0).Normalize()),
                (Name: "Condutor Pluvial AP-04 (NE)", X: maxX - insetFeet, Y: maxY - insetFeet, OutDir: new XYZ(1, 1, 0).Normalize())
            };

            double diaMm = request.InitialDiameterMm >= 75 ? request.InitialDiameterMm : (roofAreaM2 > 120 ? 100.0 : 75.0);
            double diaFeet = UnitUtils.ConvertToInternalUnits(diaMm, UnitTypeId.Millimeters);
            double groundZFeet = baseLevel.Elevation - UnitUtils.ConvertToInternalUnits(0.10, UnitTypeId.Meters);
            double topZFeet = Math.Max(eaveZFeet, baseLevel.Elevation + UnitUtils.ConvertToInternalUnits(2.50, UnitTypeId.Meters));

            int pipesCreated = 0;
            int fittingsCreated = 0;
            int clashesAvoided = 0;
            double totalLengthFeet = 0;

            using (Transaction tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Condutores Pluviais 3D (NBR 10844)"))
            {
                tx.Start();

                foreach (var c in corners)
                {
                    double safeX = c.X;
                    double safeY = c.Y;

                    if (request.AvoidSteelFrameClashes)
                    {
                        double clearance = (diaFeet / 2.0) + UnitUtils.ConvertToInternalUnits(0.035, UnitTypeId.Meters);
                        bool shifted = FindSafeVerticalDrop(
                            safeX, safeY, groundZFeet, topZFeet, clearance, preferShiftAlongX: true,
                            context.SteelObstacles, context.OpeningObstacles,
                            out double outX, out double outY, out string reason);
                        if (shifted)
                        {
                            safeX = outX;
                            safeY = outY;
                            clashesAvoided++;
                            logs.Add($"[{reason}] {c.Name} deslocado para vão livre.");
                        }
                    }

                    XYZ pTop = new XYZ(safeX, safeY, topZFeet);
                    XYZ pBottom = new XYZ(safeX, safeY, groundZFeet);
                    XYZ pDischarge = pBottom + c.OutDir * UnitUtils.ConvertToInternalUnits(0.30, UnitTypeId.Meters);

                    var chainPts = BuildCleanPolyline(new[] { pTop, pBottom, pDischarge });
                    var created = CreatePipeChain(doc, systemTypeId, pipeTypeId, baseLevel.Id, diaFeet, chainPts, ref fittingsCreated);

                    if (created.Count > 0)
                    {
                        pipesCreated += created.Count;
                        totalLengthFeet += created.Sum(GetPipeLengthFeet);
                        logs.Add($"{c.Name}: DN {diaMm:F0} mm criado (H = {UnitUtils.ConvertFromInternalUnits(topZFeet - groundZFeet, UnitTypeId.Meters):F2} m).");
                    }
                }

                tx.ConfirmarOuFalhar();
            }

            double totalLengthMeters = Math.Round(UnitUtils.ConvertFromInternalUnits(totalLengthFeet, UnitTypeId.Meters), 2);
            string summary = $"Águas Pluviais 3D (NBR 10844): 4 condutores DN {diaMm:F0} mm criados ({totalLengthMeters:F2} m), {fittingsCreated} curva(s) e {clashesAvoided} desvio(s).";

            return new RevitAutoRoutingResult(4, pipesCreated, fittingsCreated, clashesAvoided, totalLengthMeters, summary, logs);
        }

        // =====================================================================
        // MOTOR ESPACIAL: PAREDES, ABERTURAS (PORTAS/JANELAS) E STEEL FRAME
        // =====================================================================
        internal static RoutingSpatialContext BuildArchitecturalAndSteelContext(Document doc)
        {
            var steel = new List<WorldBox>();
            var openings = new List<WorldBox>();
            var walls = new List<WallAxisSegment>();

            CollectContextFromDoc(doc, Transform.Identity, steel, openings, walls);

            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;
                CollectContextFromDoc(linkDoc, link.GetTotalTransform(), steel, openings, walls);
            }

            return new RoutingSpatialContext(steel, openings, walls);
        }

        private static void CollectContextFromDoc(
            Document targetDoc,
            Transform tr,
            List<WorldBox> steelOut,
            List<WorldBox> openingsOut,
            List<WallAxisSegment> wallsOut)
        {
            // 1. Coleta Eixos das Paredes (OST_Walls)
            var wallElems = new FilteredElementCollector(targetDoc)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType()
                .Cast<Wall>()
                .ToList();

            foreach (var w in wallElems)
            {
                if (w.Location is not LocationCurve lc || lc.Curve is not Line line) continue;
                BoundingBoxXYZ? bb = w.get_BoundingBox(null);
                if (bb == null) continue;

                WorldBox wb = TransformBoundingBox(bb, tr);
                XYZ p0 = tr.OfPoint(line.GetEndPoint(0));
                XYZ p1 = tr.OfPoint(line.GetEndPoint(1));

                wallsOut.Add(new WallAxisSegment(p0.X, p0.Y, p1.X, p1.Y, wb.MinZ, wb.MaxZ, w.Width));
            }

            // 2. Coleta Portas e Janelas (OST_Doors, OST_Windows) com margem lateral de 10 cm
            double openingMarginFeet = UnitUtils.ConvertToInternalUnits(0.10, UnitTypeId.Meters);
            var openingCats = new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows };
            var openingElems = new FilteredElementCollector(targetDoc)
                .WherePasses(new ElementMulticategoryFilter(openingCats))
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (var op in openingElems)
            {
                BoundingBoxXYZ? bb = op.get_BoundingBox(null);
                if (bb == null) continue;
                WorldBox wb = TransformBoundingBox(bb, tr);
                openingsOut.Add(new WorldBox(
                    wb.MinX - openingMarginFeet,
                    wb.MinY - openingMarginFeet,
                    wb.MinZ,
                    wb.MaxX + openingMarginFeet,
                    wb.MaxY + openingMarginFeet,
                    wb.MaxZ));
            }

            // 3. Coleta Perfis Steel Frame (OST_StructuralFraming, OST_StructuralColumns, GenericModel metálico)
            var steelCats = new[]
            {
                BuiltInCategory.OST_StructuralFraming,
                BuiltInCategory.OST_StructuralColumns,
                BuiltInCategory.OST_GenericModel
            };

            var steelElems = new FilteredElementCollector(targetDoc)
                .WherePasses(new ElementMulticategoryFilter(steelCats))
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (Element elem in steelElems)
            {
                if (elem.Category?.Id.Value == (long)BuiltInCategory.OST_GenericModel)
                {
                    string name = RemoverAcentos(BuildElementSearchString(elem)).ToLowerInvariant();
                    if (!name.Contains("stud") && !name.Contains("montante") && !name.Contains("perfil") &&
                        !name.Contains("steel") && !name.Contains("lsf") && !name.Contains("column") &&
                        !name.Contains("beam") && !name.Contains("member"))
                        continue;
                }

                BoundingBoxXYZ? bb = elem.get_BoundingBox(null);
                if (bb == null) continue;

                WorldBox wb = TransformBoundingBox(bb, tr);
                double dx = UnitUtils.ConvertFromInternalUnits(wb.MaxX - wb.MinX, UnitTypeId.Meters);
                double dy = UnitUtils.ConvertFromInternalUnits(wb.MaxY - wb.MinY, UnitTypeId.Meters);
                double dz = UnitUtils.ConvertFromInternalUnits(wb.MaxZ - wb.MinZ, UnitTypeId.Meters);

                if ((dx > 3.5 && dy > 3.5) || dz < 0.05) continue;

                steelOut.Add(wb);
            }
        }

        private static bool TrySnapPointToNearestWall(
            double xFeet,
            double yFeet,
            double zFeet,
            XYZ defaultOutDir,
            List<WallAxisSegment> walls,
            out double snappedXFeet,
            out double snappedYFeet,
            out XYZ outwardDir)
        {
            snappedXFeet = xFeet;
            snappedYFeet = yFeet;
            outwardDir = defaultOutDir;

            if (walls.Count == 0) return false;

            double maxSearchDistFeet = UnitUtils.ConvertToInternalUnits(0.85, UnitTypeId.Meters);
            double bestDist = double.MaxValue;
            double bestProjX = xFeet;
            double bestProjY = yFeet;

            foreach (var w in walls)
            {
                if (zFeet < w.MinZ - 1.5 || zFeet > w.MaxZ + 1.5) continue;

                double dx = w.X2 - w.X1;
                double dy = w.Y2 - w.Y1;
                double lenSq = dx * dx + dy * dy;
                if (lenSq < 1e-6) continue;

                double t = Math.Clamp(((xFeet - w.X1) * dx + (yFeet - w.Y1) * dy) / lenSq, 0.0, 1.0);
                double projX = w.X1 + t * dx;
                double projY = w.Y1 + t * dy;

                double dist = Math.Sqrt(Math.Pow(xFeet - projX, 2) + Math.Pow(yFeet - projY, 2));
                if (dist < bestDist && dist <= maxSearchDistFeet)
                {
                    bestDist = dist;
                    bestProjX = projX;
                    bestProjY = projY;
                }
            }

            if (bestDist > maxSearchDistFeet)
                return false;

            snappedXFeet = bestProjX;
            snappedYFeet = bestProjY;

            XYZ toFixture = new XYZ(xFeet - bestProjX, yFeet - bestProjY, 0);
            if (toFixture.GetLength() >= 0.05)
                outwardDir = toFixture.Normalize();

            return true;
        }

        private static bool FindSafeVerticalDrop(
            double xFeet,
            double yFeet,
            double zMinFeet,
            double zMaxFeet,
            double clearanceFeet,
            bool preferShiftAlongX,
            List<WorldBox> steelObstacles,
            List<WorldBox> openingObstacles,
            out double safeXFeet,
            out double safeYFeet,
            out string reason)
        {
            safeXFeet = xFeet;
            safeYFeet = yFeet;
            reason = "";

            bool hitsOpening = HasVerticalClash(xFeet, yFeet, zMinFeet, zMaxFeet, clearanceFeet, openingObstacles);
            bool hitsSteel = HasVerticalClash(xFeet, yFeet, zMinFeet, zMaxFeet, clearanceFeet, steelObstacles);

            if (!hitsOpening && !hitsSteel)
                return false;

            reason = hitsOpening ? "Vão Porta/Janela" : "Steel Frame";

            // Deslocamentos progressivos (até 90 cm para contornar larguras de portas/janelas)
            double[] offsetsCm = { 8, -8, 15, -15, 25, -25, 35, -35, 45, -45, 60, -60, 75, -75, 90, -90 };

            foreach (double cm in offsetsCm)
            {
                double delta = UnitUtils.ConvertToInternalUnits(cm / 100.0, UnitTypeId.Meters);
                double candX = preferShiftAlongX ? xFeet + delta : xFeet;
                double candY = preferShiftAlongX ? yFeet : yFeet + delta;

                if (!HasVerticalClash(candX, candY, zMinFeet, zMaxFeet, clearanceFeet, openingObstacles) &&
                    !HasVerticalClash(candX, candY, zMinFeet, zMaxFeet, clearanceFeet, steelObstacles))
                {
                    safeXFeet = candX;
                    safeYFeet = candY;
                    return true;
                }
            }

            foreach (double cm in offsetsCm)
            {
                double delta = UnitUtils.ConvertToInternalUnits(cm / 100.0, UnitTypeId.Meters);
                double candX = preferShiftAlongX ? xFeet : xFeet + delta;
                double candY = preferShiftAlongX ? yFeet + delta : yFeet;

                if (!HasVerticalClash(candX, candY, zMinFeet, zMaxFeet, clearanceFeet, openingObstacles) &&
                    !HasVerticalClash(candX, candY, zMinFeet, zMaxFeet, clearanceFeet, steelObstacles))
                {
                    safeXFeet = candX;
                    safeYFeet = candY;
                    return true;
                }
            }

            return false;
        }

        private static bool HasVerticalClash(
            double xFeet,
            double yFeet,
            double zMinFeet,
            double zMaxFeet,
            double clearanceFeet,
            List<WorldBox> obstacles)
        {
            double pMinX = xFeet - clearanceFeet;
            double pMaxX = xFeet + clearanceFeet;
            double pMinY = yFeet - clearanceFeet;
            double pMaxY = yFeet + clearanceFeet;

            foreach (var box in obstacles)
            {
                bool overlapX = pMinX <= box.MaxX && pMaxX >= box.MinX;
                bool overlapY = pMinY <= box.MaxY && pMaxY >= box.MinY;
                bool overlapZ = zMinFeet <= box.MaxZ && zMaxFeet >= box.MinZ;

                if (overlapX && overlapY && overlapZ)
                    return true;
            }
            return false;
        }

        // =====================================================================
        // AUXILIARES NBR 8160 (UHC E CAIXA SIFONADA) E DETECÇÃO BIM
        // =====================================================================
        /// <summary>Conectores de tubulação da família de caixa sifonada: saída (fluxo Out, ou a mais baixa) e entradas.</summary>
        private static (List<Connector> Entradas, Connector? Saida) ConectoresDaCaixaSifonada(FamilyInstance caixa)
        {
            var lista = new List<Connector>();
            var set = caixa.MEPModel?.ConnectorManager?.Connectors;
            if (set != null)
                foreach (Connector c in set)
                    if (c.Domain == Domain.DomainPiping && c.ConnectorType == ConnectorType.End) lista.Add(c);
            if (lista.Count == 0) return (lista, null);

            Connector saida = lista.FirstOrDefault(c => c.Direction == FlowDirectionType.Out) ?? lista.OrderBy(c => c.Origin.Z).First();
            return (lista.Where(c => !ReferenceEquals(c, saida) && c.Id != saida.Id).ToList(), saida);
        }

        /// <summary>Liga a ponta do tubo ao conector quando coincidem; caso contrário, registra no relatório.</summary>
        private static void LigarPontaAoConector(Pipe tubo, Connector alvo, string contexto)
        {
            Connector? ponta = GetClosestConnector(tubo, alvo.Origin);
            if (ponta == null || ponta.IsConnected) return;
            if (ponta.Origin.DistanceTo(alvo.Origin) > 0.01)
            {
                RelatorioOperacao.RegistrarAviso($"Não foi possível ligar {contexto}: ponta a {ponta.Origin.DistanceTo(alvo.Origin) * 304.8:F0} mm do conector.", tubo.Id);
                return;
            }
            try { ponta.ConnectTo(alvo); }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, $"Ligação {contexto}", tubo.Id); }
        }

        private static int GetFixtureUhc(DetectedRoutingPoint pt)
        {
            // Auditoria C10: Tabela 3 da NBR 8160 (fonte única). Antes, mictório caía no padrão de 2 UHC
            // (a norma dá 6 com válvula) e torneira externa — que não tem ramal de esgoto — contava 2 UHC.
            var ap = BahrHidro.Core.Hydraulic.Sewer.Nbr8160Tabelas.ClassificarAparelho(pt.FixtureCategory);
            if (ap != null) return (int)Math.Ceiling(ap.Uhc);

            string cat = RemoverAcentos(pt.FixtureCategory).ToLowerInvariant();
            if (cat.Contains("maquina") || cat.Contains("lavadora")) return 3; // máquina de lavar roupas
            if (cat.Contains("torneira") || cat.Contains("jardim") || cat.Contains("reservat")) return 0;
            return 2;
        }

        private static bool IsToiletFixture(DetectedRoutingPoint pt)
        {
            string cat = RemoverAcentos(pt.FixtureCategory).ToLowerInvariant();
            return cat.Contains("vaso") || cat.Contains("bacia");
        }

        private static bool IsBathroomGreywaterFixture(DetectedRoutingPoint pt)
        {
            string cat = RemoverAcentos(pt.FixtureCategory).ToLowerInvariant();
            return cat.Contains("chuveiro") || cat.Contains("ducha") ||
                   cat.Contains("lavatorio") || cat.Contains("cuba") ||
                   cat.Contains("bide") || cat.Contains("banheira");
        }

        private static FamilySymbol? FindSiphonedBoxFamilySymbol(Document doc)
        {
            var cats = new[] { BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_PlumbingFixtures };
            var symbols = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(cats))
                .WhereElementIsElementType()
                .OfType<FamilySymbol>()
                .ToList();

            return symbols.FirstOrDefault(s =>
            {
                string n = RemoverAcentos($"{s.FamilyName} {s.Name}").ToLowerInvariant();
                return n.Contains("sifonada") || n.Contains("caixa sif") || n.Contains("ralo sif");
            });
        }

        /// <summary>
        /// Agrupa cotas de piso (m) próximas entre si e retorna uma cota representativa por pavimento.
        /// </summary>
        private static List<double> AgruparCotasDePiso(IEnumerable<double> cotasM, double toleranciaM)
        {
            var grupos = new List<List<double>>();
            foreach (double z in cotasM.OrderBy(v => v))
            {
                if (grupos.Count > 0 && z - grupos[^1][0] <= toleranciaM)
                    grupos[^1].Add(z);
                else
                    grupos.Add(new List<double> { z });
            }
            // A mediana evita que um ponto com cota anômala desloque o piso do grupo
            return grupos.Select(g => g[g.Count / 2]).ToList();
        }

        private static List<List<DetectedRoutingPoint>> ClusterPointsByDistance(List<DetectedRoutingPoint> points, double maxDistMeters)
        {
            var visited = new HashSet<int>();
            var clusters = new List<List<DetectedRoutingPoint>>();

            for (int i = 0; i < points.Count; i++)
            {
                if (visited.Contains(i)) continue;
                var cluster = new List<DetectedRoutingPoint>();
                var queue = new Queue<int>();
                queue.Enqueue(i);
                visited.Add(i);

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    var p1 = points[idx];
                    cluster.Add(p1);

                    for (int j = 0; j < points.Count; j++)
                    {
                        if (visited.Contains(j)) continue;
                        var p2 = points[j];
                        double d = Math.Sqrt(Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2));
                        if (d <= maxDistMeters && Math.Abs(p1.BaseZ - p2.BaseZ) <= 1.5)
                        {
                            visited.Add(j);
                            queue.Enqueue(j);
                        }
                    }
                }
                clusters.Add(cluster);
            }

            return clusters;
        }

        private static void CollectRoofsFromDoc(Document targetDoc, Transform tr, List<WorldBox> output)
        {
            var roofs = new FilteredElementCollector(targetDoc)
                .OfCategory(BuiltInCategory.OST_Roofs)
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (var r in roofs)
            {
                BoundingBoxXYZ? bb = r.get_BoundingBox(null);
                if (bb == null) continue;
                output.Add(TransformBoundingBox(bb, tr));
            }
        }

        private static WorldBox TransformBoundingBox(BoundingBoxXYZ bb, Transform tr)
        {
            XYZ[] corners =
            {
                new(bb.Min.X, bb.Min.Y, bb.Min.Z),
                new(bb.Max.X, bb.Min.Y, bb.Min.Z),
                new(bb.Min.X, bb.Max.Y, bb.Min.Z),
                new(bb.Max.X, bb.Max.Y, bb.Min.Z),
                new(bb.Min.X, bb.Min.Y, bb.Max.Z),
                new(bb.Max.X, bb.Min.Y, bb.Max.Z),
                new(bb.Min.X, bb.Max.Y, bb.Max.Z),
                new(bb.Max.X, bb.Max.Y, bb.Max.Z)
            };

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

            foreach (var c in corners)
            {
                XYZ p = tr.OfPoint(c);
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }

            return new WorldBox(minX, minY, minZ, maxX, maxY, maxZ);
        }

        private static void CollectFromDocumentElements(
            Document targetDoc,
            Transform transform,
            string sourceLabel,
            double fallbackBaseZ,
            bool isHostDocument,
            List<DetectedRoutingPoint> output)
        {
            var categories = new[]
            {
                BuiltInCategory.OST_PlumbingFixtures,
                BuiltInCategory.OST_Furniture,
                BuiltInCategory.OST_SpecialityEquipment,
                BuiltInCategory.OST_GenericModel
            };

            var filter = new ElementMulticategoryFilter(categories);
            var elements = new FilteredElementCollector(targetDoc)
                .WherePasses(filter)
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (Element elem in elements)
            {
                string rawText = BuildElementSearchString(elem);
                var spec = ClassifyFixture(rawText);
                if (spec == null || spec.Value.Category == "Reservatório") continue;

                XYZ? originFeet = null;
                XYZ? pontoLocal = null;          // mesmo ponto, no sistema do documento do elemento (vínculo)
                bool alturaVemDoConector = false;
                XYZ dirXY = XYZ.BasisY;

                if (elem is FamilyInstance fi)
                {
                    Connector? cwConn = isHostDocument ? FindColdWaterConnector(fi) : null;
                    if (cwConn != null)
                    {
                        if (cwConn.IsConnected) continue;
                        pontoLocal = cwConn.Origin;
                        originFeet = transform.OfPoint(cwConn.Origin);
                        // BasisZ do conector aponta para FORA da família (do aparelho para a parede). OutwardDir é o sentido
                        // parede → ambiente (como FacingOrientation e como TrySnap/ProjetorParede esperam): inverte.
                        XYZ d = transform.OfVector(cwConn.CoordinateSystem.BasisZ);
                        dirXY = new XYZ(-d.X, -d.Y, 0);
                        alturaVemDoConector = true;
                    }
                    else if (fi.Location is LocationPoint lp)
                    {
                        pontoLocal = lp.Point;
                        originFeet = transform.OfPoint(lp.Point);
                        XYZ facing = transform.OfVector(fi.FacingOrientation);
                        dirXY = new XYZ(facing.X, facing.Y, 0);
                    }
                }

                if (originFeet == null)
                {
                    BoundingBoxXYZ? bb = elem.get_BoundingBox(null);
                    if (bb == null) continue;
                    XYZ centerBottom = new XYZ((bb.Min.X + bb.Max.X) / 2.0, (bb.Min.Y + bb.Max.Y) / 2.0, bb.Min.Z);
                    pontoLocal = centerBottom;
                    originFeet = transform.OfPoint(centerBottom);
                }

                dirXY = dirXY.GetLength() < 0.05 ? XYZ.BasisY : dirXY.Normalize();

                double xM = Math.Round(UnitUtils.ConvertFromInternalUnits(originFeet.X, UnitTypeId.Meters), 3);
                double yM = Math.Round(UnitUtils.ConvertFromInternalUnits(originFeet.Y, UnitTypeId.Meters), 3);
                double zM = Math.Round(UnitUtils.ConvertFromInternalUnits(originFeet.Z, UnitTypeId.Meters), 3);

                // ---------------------------------------------------------------------------------
                // Auditoria C4: antes, com conector AF, BaseZ recebia a cota do CONECTOR e o traçado
                // somava a altura padrão de novo (zPonto = BaseZ + PointHeightMeters) — chuveiro a 4,20 m,
                // lavatório a 1,20 m. Agora BaseZ é SEMPRE a cota do piso do pavimento do aparelho e
                // PointHeightMeters é a altura real do conector acima desse piso (ou a altura padrão).
                // ---------------------------------------------------------------------------------
                double? pisoPes = RevitLevelResolver.CotaDoPisoNoHospedeiro(elem, transform, pontoLocal);
                double pisoM;
                double alturaPontoM = spec.Value.DefaultHeightM;

                if (pisoPes.HasValue)
                {
                    pisoM = Math.Round(UnitUtils.ConvertFromInternalUnits(pisoPes.Value, UnitTypeId.Meters), 3);
                    if (alturaVemDoConector)
                    {
                        double alturaConector = zM - pisoM;
                        // Faixa plausível para pontos de utilização; fora dela, mantém a altura padrão
                        // (ex.: família com conector modelado no nível errado).
                        if (alturaConector >= 0.0 && alturaConector <= 3.0)
                            alturaPontoM = Math.Round(alturaConector, 3);
                    }
                }
                else
                {
                    // Sem nível identificável: com conector, o piso é inferido pela altura padrão;
                    // sem conector, usa a cota do ponto de inserção / base da caixa envolvente.
                    pisoM = alturaVemDoConector ? Math.Round(zM - spec.Value.DefaultHeightM, 3) : zM;
                }

                output.Add(new DetectedRoutingPoint
                {
                    IsSelected = true,
                    FixtureCategory = spec.Value.Category,
                    SourceType = sourceLabel,
                    X = xM,
                    Y = yM,
                    BaseZ = pisoM,
                    PointHeightMeters = alturaPontoM,
                    OutwardDirX = Math.Round(dirXY.X, 4),
                    OutwardDirY = Math.Round(dirXY.Y, 4),
                    Weight = spec.Value.Weight,
                    HostElementId = isHostDocument ? elem.Id.Value : null
                });
            }
        }

        private static void CollectFromDwgImport(
            Document doc,
            ImportInstance imp,
            double fallbackBaseZ,
            List<DetectedRoutingPoint> output)
        {
            try
            {
                Options opt = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
                GeometryElement? geomElem = imp.get_Geometry(opt);
                if (geomElem == null) return;

                double impBaseZ = fallbackBaseZ;
                BoundingBoxXYZ? impBb = imp.get_BoundingBox(null);
                if (impBb != null)
                    impBaseZ = Math.Round(UnitUtils.ConvertFromInternalUnits(impBb.Min.Z, UnitTypeId.Meters), 3);

                foreach (GeometryObject obj in geomElem)
                {
                    if (obj is GeometryInstance topInst)
                    {
                        GeometryElement subGeom = topInst.GetInstanceGeometry();
                        if (subGeom == null) continue;

                        foreach (GeometryObject subObj in subGeom)
                        {
                            if (subObj is GeometryInstance blockInst)
                            {
                                var sbLayers = new StringBuilder();
                                if (blockInst.GraphicsStyleId != ElementId.InvalidElementId &&
                                    doc.GetElement(blockInst.GraphicsStyleId) is GraphicsStyle gs)
                                {
                                    sbLayers.Append(gs.GraphicsStyleCategory?.Name).Append(' ');
                                }
                                GeometryElement? symGeom = blockInst.GetSymbolGeometry();
                                if (symGeom != null)
                                {
                                    foreach (GeometryObject gObj in symGeom)
                                    {
                                        if (gObj.GraphicsStyleId != ElementId.InvalidElementId &&
                                            doc.GetElement(gObj.GraphicsStyleId) is GraphicsStyle innerGs)
                                        {
                                            sbLayers.Append(innerGs.GraphicsStyleCategory?.Name).Append(' ');
                                        }
                                    }
                                }

                                var spec = ClassifyFixture(sbLayers.ToString());
                                if (spec == null || spec.Value.Category == "Reservatório") continue;

                                Transform tr = blockInst.Transform;
                                XYZ pt = tr.Origin;
                                XYZ dir = tr.BasisY;
                                XYZ dirXY = new XYZ(dir.X, dir.Y, 0);
                                dirXY = dirXY.GetLength() < 0.05 ? XYZ.BasisY : dirXY.Normalize();

                                double xM = Math.Round(UnitUtils.ConvertFromInternalUnits(pt.X, UnitTypeId.Meters), 3);
                                double yM = Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Y, UnitTypeId.Meters), 3);
                                double zM = Math.Round(UnitUtils.ConvertFromInternalUnits(pt.Z, UnitTypeId.Meters), 3);
                                if (Math.Abs(zM) < 0.001) zM = impBaseZ;

                                output.Add(new DetectedRoutingPoint
                                {
                                    IsSelected = true,
                                    FixtureCategory = spec.Value.Category,
                                    SourceType = "DWG",
                                    X = xM,
                                    Y = yM,
                                    BaseZ = zM,
                                    PointHeightMeters = spec.Value.DefaultHeightM,
                                    OutwardDirX = Math.Round(dirXY.X, 4),
                                    OutwardDirY = Math.Round(dirXY.Y, 4),
                                    Weight = spec.Value.Weight,
                                    HostElementId = null
                                });
                            }
                        }
                    }
                }
            }
            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
        }

        private static List<Pipe> ConnectTrunkSegments(
            Document doc,
            ElementId systemTypeId,
            ElementId pipeTypeId,
            ElementId levelId,
            double diameterFeet,
            List<TrunkJunction> trunkJunctions,
            ref int pipesCreated,
            ref int fittingsCreated,
            ref double totalLengthFeet)
        {
            var orderedJunctions = trunkJunctions.OrderBy(j => j.CoordAlongTrunk).ToList();
            var trunkSegments = new List<Pipe>();

            for (int i = 0; i < orderedJunctions.Count - 1; i++)
            {
                XYZ a = orderedJunctions[i].Point;
                XYZ b = orderedJunctions[i + 1].Point;
                if (a.DistanceTo(b) < MinSegmentFeet) continue;

                PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                Pipe trunkPipe = Pipe.Create(doc, systemTypeId, pipeTypeId, levelId, a, b);
                SetPipeDiameter(trunkPipe, diameterFeet);
                SetPipeComment(trunkPipe, FormatBahrHidroComment(trunkPipe));
                trunkSegments.Add(trunkPipe);
                pipesCreated++;
                totalLengthFeet += GetPipeLengthFeet(trunkPipe);
            }
            PipeFittingAutoConnector.ConnectPipesWithElbows(doc, trunkSegments);


            for (int i = 0; i < orderedJunctions.Count; i++)
            {
                var junction = orderedJunctions[i];
                if (junction.BranchConnector == null) continue;

                var touchingTrunkConns = new List<Connector>();
                foreach (var tp in trunkSegments)
                {
                    Connector? c = GetClosestConnector(tp, junction.Point);
                    if (c != null && c.Origin.DistanceTo(junction.Point) <= ConnectorToleranceFeet)
                        touchingTrunkConns.Add(c);
                }

                if (touchingTrunkConns.Count == 1)
                {
                    try
                    {
                        doc.Create.NewElbowFitting(touchingTrunkConns[0], junction.BranchConnector);
                        fittingsCreated++;
                    }
                    catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }
                else if (touchingTrunkConns.Count >= 2)
                {
                    try
                    {
                        doc.Create.NewTeeFitting(touchingTrunkConns[0], touchingTrunkConns[1], junction.BranchConnector);
                        fittingsCreated++;
                    }
                    catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }
            }
            return trunkSegments;
        }

        private static bool IsVerticalPipeCoveringZ(Pipe pipe, double targetZFeet)
        {
            if (pipe.Location is not LocationCurve lc) return false;
            XYZ p0 = lc.Curve.GetEndPoint(0);
            XYZ p1 = lc.Curve.GetEndPoint(1);
            double horiz = Math.Sqrt(Math.Pow(p1.X - p0.X, 2) + Math.Pow(p1.Y - p0.Y, 2));
            if (horiz > 0.05) return false;

            double minZ = Math.Min(p0.Z, p1.Z) + UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);
            double maxZ = Math.Max(p0.Z, p1.Z) - UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);
            return targetZFeet >= minZ && targetZFeet <= maxZ;
        }

        /// <summary>
        /// Insere registro em linha no tubo.
        /// Auditoria E7: antes os dois tubos terminavam no CENTRO da válvula e eram ligados por ConnectTo a
        /// conectores deslocados ±L/2 (tubos sobrepostos ao corpo da válvula, ligação desalinhada), o diâmetro
        /// da válvula não acompanhava o tubo e, sem família de registro, entrava QUALQUER acessório (hidrômetro,
        /// filtro...). Agora: só famílias de registro; diâmetro ajustado; tubos encurtados até os conectores
        /// reais; ligação somente com pontas coincidentes; falhas registradas no relatório.
        /// </summary>
        private static string ResumoPilha(System.Exception ex)
        {
            var linhas = (ex.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("at ")).Take(4)
                .Select(l => { int i = l.IndexOf(" in ", StringComparison.Ordinal); return i > 0 ? l.Substring(3, i - 3) : l.Substring(3); });
            return string.Join(" <- ", linhas);
        }

        private static bool TryInsertValveOnPipe(
            Document doc,
            Pipe pipe,
            XYZ breakPoint,
            Level baseLevel,
            bool preferPressureValve,
            out string valveFamilyName)
        {
            valveFamilyName = "";
            // tudo numa subtransação: se a válvula não encaixar perfeitamente, nada muda e o tubo continua inteiro e ligado
            // (antes uma inserção que dava errado deixava o tubo partido, a ponta solta e o Revit invertia o sentido do tubo)
            var sub = new SubTransaction(doc);
            sub.Start();
            bool ok = false;
            try
            {
                ok = TryInsertValveOnPipeCore(doc, pipe, breakPoint, baseLevel, preferPressureValve, out valveFamilyName);
                if (ok) { doc.Regenerate(); ok = ValvulaBemLigada(doc, valveFamilyName); }
            }
            catch (Exception exSub) { RelatorioOperacao.Registrar(exSub, "Registro não inserido (desfeito)", pipe.Id); ok = false; }
            finally
            {
                if (ok) sub.Commit();
                else if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
            }
            if (!ok) valveFamilyName = "";
            return ok;
        }

        private static ElementId _ultimaValvula = ElementId.InvalidElementId;

        /// <summary>A válvula recém-inserida tem os dois conectores ligados a tubos.</summary>
        private static bool ValvulaBemLigada(Document doc, string nome)
        {
            if (_ultimaValvula == ElementId.InvalidElementId || doc.GetElement(_ultimaValvula) is not FamilyInstance fi) return false;
            int ligados = 0;
            var cs = fi.MEPModel?.ConnectorManager?.Connectors;
            if (cs != null) foreach (Connector c in cs) if (c.Domain == Domain.DomainPiping && c.ConnectorType == ConnectorType.End && c.IsConnected) ligados++;
            if (ligados >= 2) return true;
            RelatorioOperacao.RegistrarAviso($"Registro '{nome}' não ficou ligado nos dois lados: a inserção foi desfeita e o tubo ficou inteiro.", fi.Id);
            return false;
        }

        private static bool TryInsertValveOnPipeCore(
            Document doc,
            Pipe pipe,
            XYZ breakPoint,
            Level baseLevel,
            bool preferPressureValve,
            out string valveFamilyName)
        {
            valveFamilyName = "";
            _ultimaValvula = ElementId.InvalidElementId;
            try
            {
                var symbols = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PipeAccessory)
                    .WhereElementIsElementType()
                    .OfType<FamilySymbol>()
                    .ToList();

                FamilySymbol? chosen = symbols
                    .Select(fs => (Simbolo: fs, Nota: BahrHidro.Core.Routing.ClassificadorRegistro.Pontuacao(fs.FamilyName, fs.Name, preferPressureValve)))
                    .Where(x => x.Nota >= 0)
                    .OrderByDescending(x => x.Nota).ThenBy(x => x.Simbolo.FamilyName).ThenBy(x => x.Simbolo.Name)
                    .Select(x => x.Simbolo).FirstOrDefault();

                if (chosen == null)
                {
                    RelatorioOperacao.RegistrarAviso(preferPressureValve
                        ? "Registro de pressão não inserido: nenhuma família de registro reconhecida no projeto."
                        : "Registro de gaveta não inserido: carregue uma família de registro de GAVETA ou de ESFERA (o nome precisa dizer 'gaveta', 'esfera' ou 'bloqueio'). Famílias só com 'Registro' no nome são a base do registro de chuveiro e não são usadas no barrilete/coluna.", pipe.Id);
                    return false;
                }
                if (!chosen.IsActive) chosen.Activate();

                if (pipe.Location is not LocationCurve lc || lc.Curve is not Line linhaOriginal) return false;
                XYZ pStart = linhaOriginal.GetEndPoint(0);
                XYZ pEnd = linhaOriginal.GetEndPoint(1);
                XYZ pipeDir = (pEnd - pStart).Normalize();
                double diametroTubo = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0.0;

                FamilyInstance valve = doc.Create.NewFamilyInstance(breakPoint, chosen, baseLevel, StructuralType.NonStructural);
                _ultimaValvula = valve.Id;
                AjustarDiametroDaValvula(valve, diametroTubo);
                doc.Regenerate();

                var valveConns = new List<Connector>();
                if (valve.MEPModel?.ConnectorManager?.Connectors != null)
                    foreach (Connector c in valve.MEPModel.ConnectorManager.Connectors)
                        if (c.Domain == Domain.DomainPiping && c.ConnectorType == ConnectorType.End) valveConns.Add(c);

                if (valveConns.Count < 2)
                {
                    doc.Delete(valve.Id);
                    RelatorioOperacao.RegistrarAviso($"Família '{chosen.FamilyName}' sem dois conectores de tubulação: registro não inserido.", pipe.Id);
                    return false;
                }

                // Alinha o eixo da válvula ao tubo e centraliza no ponto de quebra
                XYZ connDir = valveConns[1].Origin - valveConns[0].Origin;
                if (connDir.GetLength() > 1e-5)
                {
                    connDir = connDir.Normalize();
                    XYZ rotAxis = connDir.CrossProduct(pipeDir);
                    double angle = connDir.AngleTo(pipeDir);
                    if (rotAxis.GetLength() > 1e-5 && angle > 1e-4)
                        ElementTransformUtils.RotateElement(doc, valve.Id, Line.CreateBound(breakPoint, breakPoint + rotAxis.Normalize()), angle);
                    else if (rotAxis.GetLength() <= 1e-5 && angle > Math.PI - 1e-4)
                        ElementTransformUtils.RotateElement(doc, valve.Id, Line.CreateBound(breakPoint, breakPoint + XYZ.BasisZ), Math.PI);
                    doc.Regenerate();
                }
                XYZ centro = (valveConns[0].Origin + valveConns[1].Origin) * 0.5;
                if (centro.DistanceTo(breakPoint) > 1e-4)
                {
                    ElementTransformUtils.MoveElement(doc, valve.Id, breakPoint - centro);
                    doc.Regenerate();
                }

                Connector vMontante = valveConns.OrderBy(c => c.Origin.DistanceTo(pStart)).First();
                Connector vJusante = valveConns.First(c => !ReferenceEquals(c, vMontante) && c.Id != vMontante.Id);

                double comprimentoValvula = vMontante.Origin.DistanceTo(vJusante.Origin);
                if (pStart.DistanceTo(breakPoint) <= comprimentoValvula * 0.5 + 0.05 || pEnd.DistanceTo(breakPoint) <= comprimentoValvula * 0.5 + 0.05)
                {
                    doc.Delete(valve.Id);
                    RelatorioOperacao.RegistrarAviso("Tubo curto demais para inserir o registro com segurança.", pipe.Id);
                    return false;
                }

                // Quebra o tubo e encurta cada parte até o conector correspondente da válvula
                ElementId secondId = PlumbingUtils.BreakCurve(doc, pipe.Id, breakPoint);
                if (doc.GetElement(secondId) is not Pipe secondPipe)
                {
                    doc.Delete(valve.Id);
                    return false;
                }

                Pipe parteMontante = ContemPonto(pipe, pStart) ? pipe : secondPipe;
                Pipe parteJusante = ReferenceEquals(parteMontante, pipe) ? secondPipe : pipe;
                MoverPontaLivre(parteMontante, breakPoint, vMontante.Origin);
                MoverPontaLivre(parteJusante, breakPoint, vJusante.Origin);
                doc.Regenerate();

                LigarPontaAoConector(parteMontante, vMontante, "tubo → registro (montante)");
                LigarPontaAoConector(parteJusante, vJusante, "registro → tubo (jusante)");

                valveFamilyName = $"{chosen.FamilyName} ({chosen.Name})";
                return true;
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "Inserção de registro", pipe.Id);
                return false;
            }
        }

        private static void AjustarDiametroDaValvula(FamilyInstance valvula, double diametroPes)
        {
            if (diametroPes <= 0) return;
            foreach (Parameter p in valvula.Parameters)
            {
                if (p.IsReadOnly || p.StorageType != StorageType.Double || p.Definition == null) continue;
                string nome = RemoverAcentos(p.Definition.Name).ToLowerInvariant();
                if (nome.Contains("diametro nominal") || nome == "diametro" || nome.Contains("nominal diameter") || nome == "dn")
                {
                    try { p.Set(diametroPes); return; }
                    catch (Exception ex) { RelatorioOperacao.Registrar(ex, "Diâmetro da válvula", valvula.Id); }
                }
            }
        }

        private static bool ContemPonto(Pipe tubo, XYZ ponto)
        {
            if (tubo.Location is not LocationCurve lc) return false;
            return lc.Curve.GetEndPoint(0).DistanceTo(ponto) < 1e-3 || lc.Curve.GetEndPoint(1).DistanceTo(ponto) < 1e-3;
        }

        private static void MoverPontaLivre(Pipe tubo, XYZ pontaAtual, XYZ novoPonto)
        {
            var lc = (LocationCurve)tubo.Location;
            XYZ a = lc.Curve.GetEndPoint(0), b = lc.Curve.GetEndPoint(1);
            XYZ fixo = a.DistanceTo(pontaAtual) < b.DistanceTo(pontaAtual) ? b : a;
            lc.Curve = Line.CreateBound(fixo, novoPonto);
        }

        private static (string Category, double DefaultHeightM, double Weight)? ClassifyFixture(string rawName)
        {
            // Auditoria E4: fonte única no Core (pesos NBR 5626, alturas, classificação por palavras inteiras).
            var ap = BahrHidro.Core.Hydraulic.Network.CatalogoAparelhosAguaFria.Classificar(rawName);
            return ap == null ? null : (ap.Categoria, ap.AlturaPontoM, ap.PesoRelativo);
        }

        private static string BuildElementSearchString(Element elem)
        {
            var sb = new StringBuilder();
            sb.Append(elem.Name).Append(' ');
            if (elem is FamilyInstance fi)
            {
                sb.Append(fi.Symbol?.FamilyName).Append(' ');
                sb.Append(fi.Symbol?.Name).Append(' ');
            }

            foreach (Parameter p in elem.Parameters)
            {
                string pName = p.Definition?.Name ?? "";
                if (pName.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase) && p.StorageType == StorageType.String)
                {
                    sb.Append(p.AsString()).Append(' ');
                }
            }
            return sb.ToString();
        }

        private static List<Pipe> CreatePipeChain(
            Document doc,
            ElementId systemTypeId,
            ElementId pipeTypeId,
            ElementId levelId,
            double diameterFeet,
            List<XYZ> points,
            ref int fittingsCreated)
        {
            var createdPipes = new List<Pipe>();
            for (int i = 0; i < points.Count - 1; i++)
            {
                if (points[i].DistanceTo(points[i + 1]) < MinSegmentFeet) continue;

                PipeFittingAutoConnector.EnsureElbowRoutingPreference(doc, pipeTypeId);
                Pipe pipe = Pipe.Create(doc, systemTypeId, pipeTypeId, levelId, points[i], points[i + 1]);
                SetPipeDiameter(pipe, diameterFeet);
                SetPipeComment(pipe, FormatBahrHidroComment(pipe));

                if (createdPipes.Count > 0)
                {
                    Pipe prevPipe = createdPipes[^1];
                    Connector? cPrev = GetClosestConnector(prevPipe, points[i]);
                    Connector? cCurr = GetClosestConnector(pipe, points[i]);
                    if (cPrev != null && cCurr != null)
                    {
                        try
                        {
                            doc.Create.NewElbowFitting(cPrev, cCurr);
                            fittingsCreated++;
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }
                }

                createdPipes.Add(pipe);
            }
            PipeFittingAutoConnector.ConnectPipesWithElbows(doc, createdPipes);

            return createdPipes;
        }

        private static List<XYZ> BuildCleanPolyline(IEnumerable<XYZ> rawPoints)
        {
            var clean = new List<XYZ>();
            foreach (var pt in rawPoints)
            {
                if (clean.Count == 0 || clean[^1].DistanceTo(pt) >= MinSegmentFeet)
                    clean.Add(pt);
            }

            // Pontos colineares viram um único tubo. Antes cada um gerava um tubo e um "joelho" de 180° que o
            // Revit não consegue criar (conexão perdida, tubos soltos).
            var semColineares = BahrHidro.Core.Routing.GeometriaPolilinha.RemoverColineares(
                clean.Select(p => new BahrHidro.Core.Detailing.Vetor3(p.X, p.Y, p.Z)).ToList(),
                removerRetornos: true);
            return semColineares.Select(v => new XYZ(v.X, v.Y, v.Z)).ToList();
        }

        private static double EnsureUniqueTrunkCoord(double desiredCoord, List<double> existingCoords)
        {
            double step = UnitUtils.ConvertToInternalUnits(0.10, UnitTypeId.Meters);
            double candidate = desiredCoord;
            int guard = 0;
            while (existingCoords.Any(c => Math.Abs(c - candidate) < step * 0.8) && guard < 50)
            {
                candidate += step;
                guard++;
            }
            return candidate;
        }

        private static Connector? FindColdWaterConnector(FamilyInstance fi)
        {
            ConnectorSet? conns = fi.MEPModel?.ConnectorManager?.Connectors;
            if (conns == null || conns.IsEmpty) return null;

            Connector? fallbackPiping = null;
            foreach (Connector c in conns)
            {
                if (c.Domain != Domain.DomainPiping) continue;
                if (c.PipeSystemType == PipeSystemType.DomesticColdWater)
                    return c;
                if (fallbackPiping == null && c.PipeSystemType != PipeSystemType.Sanitary && c.PipeSystemType != PipeSystemType.Vent && c.PipeSystemType != PipeSystemType.DomesticHotWater)
                    fallbackPiping = c;
            }
            return fallbackPiping;
        }

        private static (string Name, Connector Connector, XYZ Origin, XYZ OutwardDirXY)? FindSupplyConnector(Document doc, bool aguaQuente = false)
        {
            var equipment = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_MechanicalEquipment)
                .WhereElementIsNotElementType()
                .OfType<FamilyInstance>()
                .ToList();

            var fixtures = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                .WhereElementIsNotElementType()
                .OfType<FamilyInstance>()
                .ToList();

            foreach (var fi in equipment.Concat(fixtures))
            {
                string fullName = RemoverAcentos($"{fi.Symbol?.FamilyName} {fi.Name}").ToLowerInvariant();
                // Água quente parte de aquecedor/boiler; água fria, de reservatório/hidrômetro. Antes as duas usavam o
                // mesmo conector de água fria, e as redes nasciam sobrepostas.
                bool ehAquecedor = fullName.Contains("aquecedor") || fullName.Contains("boiler") || fullName.Contains("caldeira") ||
                                   fullName.Contains("acumulador") || fullName.Contains("heater") || fullName.Contains("termico");
                // Caixa sifonada, de gordura e de inspeção são esgoto: antes qualquer nome com "caixa" podia virar a ORIGEM de água
                if (fullName.Contains("sifon") || fullName.Contains("gordura") || fullName.Contains("inspec") ||
                    fullName.Contains("passagem") || fullName.Contains("esgoto") || fullName.Contains("sanit") || fullName.Contains("ralo"))
                    continue;
                bool ehOrigemFria = fullName.Contains("reservat") || fullName.Contains("tank") || fullName.Contains("cisterna") ||
                                    fullName.Contains("hidrometro") || fullName.Contains("cavalete") || fullName.Contains("meter") ||
                                    (fullName.Contains("caixa") && (fullName.Contains("agua") || fullName.Contains("dagua")));
                if (aguaQuente ? !ehAquecedor : (!ehOrigemFria || ehAquecedor))
                    continue;

                ConnectorSet? conns = fi.MEPModel?.ConnectorManager?.Connectors;
                if (conns == null) continue;

                foreach (Connector c in conns)
                {
                    if (c.Domain == Domain.DomainPiping && !c.IsConnected && (aguaQuente ? ConectorEhAguaQuente(c) : ConectorServeAguaFria(c)))
                    {
                        XYZ dir = c.CoordinateSystem.BasisZ;
                        XYZ dirXY = new XYZ(dir.X, dir.Y, 0);
                        dirXY = dirXY.GetLength() < 0.05 ? XYZ.BasisX : dirXY.Normalize();
                        return ($"{fi.Symbol?.FamilyName} ({fi.Name})", c, c.Origin, dirXY);
                    }
                }
            }
            return null;
        }

        // Origem de água fria: conector de água fria (ou de tipo indefinido, comum em famílias genéricas de reservatório).
        // Conectores de esgoto, ventilação ou água quente nunca servem.
        private static bool ConectorServeAguaFria(Connector c)
        {
            try
            {
                var tipo = c.PipeSystemType;
                return tipo == PipeSystemType.DomesticColdWater || tipo == PipeSystemType.UndefinedSystemType || tipo == PipeSystemType.Global;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return true; }
        }

        private static bool ConectorEhAguaQuente(Connector c)
        {
            try { return c.PipeSystemType == PipeSystemType.DomesticHotWater; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        }

        private static Connector? GetClosestConnector(Pipe pipe, XYZ targetPoint)
        {
            if (pipe == null || !pipe.IsValidObject) return null;
            ConnectorSet? conns = pipe.ConnectorManager?.Connectors;
            if (conns == null) return null;

            Connector? best = null;
            double bestDist = double.MaxValue;
            foreach (Connector c in conns)
            {
                double d = c.Origin.DistanceTo(targetPoint);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = c;
                }
            }
            return best;
        }

        private static void SetPipeDiameter(Pipe pipe, double diameterFeet)
        {
            Parameter? p = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
            if (p != null && !p.IsReadOnly && diameterFeet > 0)
                p.Set(diameterFeet);
        }

        private static void SetPipeComment(Pipe pipe, string comment)
            => SmartHidroStorage.GravarIdentidade(pipe, comment); // Auditoria C9: identidade em Extensible Storage

        private static double GetPipeLengthFeet(Pipe pipe)
        {
            Parameter? p = pipe.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
            return p != null && p.HasValue ? p.AsDouble() : 0;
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

        private sealed record TrunkJunction(double CoordAlongTrunk, XYZ Point, Connector? BranchConnector, bool IsSupply);
        internal sealed record WorldBox(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);
        internal sealed record WallAxisSegment(double X1, double Y1, double X2, double Y2, double MinZ, double MaxZ, double Width);
        internal sealed record RoutingSpatialContext(List<WorldBox> SteelObstacles, List<WorldBox> OpeningObstacles, List<WallAxisSegment> Walls);
    
        private static string GetSystemTagFromPipe(Pipe pipe)
        {
            string sys = RemoverAcentos(pipe.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString() ?? "").ToLowerInvariant();
            if (sys.Contains("quente") || sys.Contains("hot")) return "HotWater";
            if (sys.Contains("vent")) return "Ventilation";
            if (sys.Contains("pluv") || sys.Contains("storm")) return "StormDrainage";
            if (sys.Contains("esgoto") || sys.Contains("sanit")) return "SanitarySewer";
            return "ColdWater";
        }


        private static string FormatBahrHidroComment(Pipe pipe)
        {
            string sys = RemoverAcentos(pipe.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString() ?? "").ToLowerInvariant();
            if (sys.Contains("quente") || sys.Contains("hot")) return "BahrHidro | AQ | Disc=HotWater";
            if (sys.Contains("vent")) return "BahrHidro | VENT | Disc=Ventilation";
            if (sys.Contains("pluv") || sys.Contains("storm")) return "BahrHidro | AP | Disc=StormDrainage";
            if (sys.Contains("esgoto") || sys.Contains("sanit")) return "BahrHidro | ESG | Disc=SanitarySewer";
            return "BahrHidro | AF | Disc=ColdWater";
        }
}
}
