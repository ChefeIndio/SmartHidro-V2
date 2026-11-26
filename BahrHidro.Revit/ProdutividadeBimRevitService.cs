using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using BahrHidro.Core.Productivity;

namespace BahrHidro.Revit
{
    public sealed class ProdutividadeBimExternalEventHandler : IExternalEventHandler
    {
        public ProdutividadeBimOpcoes OpcoesPendentes { get; set; } = new();

        public void Execute(UIApplication uiApp)
        {
            // Auditoria C13: escopo de relatório — falhas registradas aparecem na mensagem final.
            using var relatorioOperacao = RelatorioOperacao.Iniciar(GetName());
            try
            {
                string resumo = ProdutividadeBimRevitService.ExecutarNoDocumento(uiApp, OpcoesPendentes);
                RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Produtividade Executiva BIM", resumo);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Aviso", $"Não foi possível concluir a operação:\n{ex.Message}");
            }
        }

        public string GetName() => "SmartHidro.ProdutividadeExecutivaBIM";
    }

    public static class ProdutividadeBimRevitService
    {
        private static ProdutividadeBimExternalEventHandler? _handler;
        private static ExternalEvent? _externalEvent;

        public static void Inicializar(UIControlledApplication application)
        {
            _handler = new ProdutividadeBimExternalEventHandler();
            _externalEvent = ExternalEvent.Create(_handler);
            ProdutividadeBimPlanner.ExecutarProdutividadeCallback = SolicitarExecucao;
        }

        public static string SolicitarExecucao(ProdutividadeBimOpcoes opcoes)
        {
            if (_handler == null || _externalEvent == null)
            {
                _handler = new ProdutividadeBimExternalEventHandler();
                _externalEvent = ExternalEvent.Create(_handler);
            }

            _handler.OpcoesPendentes = opcoes;
            var req = _externalEvent.Raise();
            return req == ExternalEventRequest.Accepted
                ? "Comandos de Produtividade BIM enviados ao Revit 2026! Aguarde o resumo na janela do Revit."
                : $"Solicitação enviada ao Revit (Status: {req}). Clique na janela do Revit para processar.";
        }

        public static string ExecutarNoDocumento(UIApplication uiApp, ProdutividadeBimOpcoes opcoes)
        {
            UIDocument? uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null)
                return "Nenhum projeto aberto no Revit.";

            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            int tubosCortados = 0;
            int luvasInseridas = 0;
            int buchasLataoAplicadas = 0;
            int pecasNumeradas = 0;
            int colunasNumeradas = 0;
            int caixasNumeradas = 0;
            int tubosTracejados = 0;
            int paramsUnificados = 0;
            int ramaisGerados = 0;
            int buchasSemTipo = 0;
            string escopoCorte = "";

            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Produtividade Executiva BIM");
            tx.Start();

            // ------------------------------------------------------------------
            // 1. CORTAR TUBOS PARA TAMANHO COMERCIAL + ADIÇÃO DE LUVAS
            //    (PVC 6m, Cobre 5m, CPVC/PPR 3m)
            // ------------------------------------------------------------------
            if (opcoes.CortarTubosComerciais)
            {
                // Auditoria E10: (1) só a seleção, quando houver; (2) comprimento útil = barra − bolsa;
                // (3) o trecho seguinte é identificado pela geometria (BreakCurve não garante qual parte recebe o
                // novo Id); (4) sem regra de união no tipo de tubo, as partes são religadas diretamente.
                var selecionados = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).OfType<Pipe>().ToList();
                var pipes = opcoes.CortarSomenteSelecao && selecionados.Count > 0
                    ? selecionados
                    : new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>().ToList();
                escopoCorte = selecionados.Count > 0 && opcoes.CortarSomenteSelecao ? $"{pipes.Count} tubo(s) selecionado(s)" : "modelo inteiro";

                foreach (var pipe in pipes)
                {
                    if (pipe.Location is not LocationCurve lc || lc.Curve is not Line) continue;
                    Curve curve = lc.Curve;
                    double lenFeet = curve.Length;
                    double lenMeters = lenFeet * 0.3048;

                    string typeName = doc.GetElement(pipe.GetTypeId())?.Name ?? pipe.Name ?? "";
                    var (barraM, _) = ProdutividadeBimPlanner.ObterBarraComercialMetros(typeName);
                    double utilM = Math.Max(0.5, barraM - Math.Max(0.0, opcoes.DescontoBolsaMetros));

                    if (lenMeters <= utilM + 0.05) continue;

                    double utilFeet = utilM / 0.3048;
                    int numCortes = (int)Math.Floor((lenFeet - 0.05) / utilFeet);
                    if (numCortes <= 0) continue;

                    ElementId currentPipeId = pipe.Id;
                    XYZ pStart = curve.GetEndPoint(0);
                    XYZ pFim = curve.GetEndPoint(1);
                    XYZ dir = (pFim - pStart).Normalize();

                    for (int c = 1; c <= numCortes; c++)
                    {
                        XYZ ptBreak = pStart + dir.Multiply(utilFeet * c);
                        try
                        {
                            ElementId newPipeId = PlumbingUtils.BreakCurve(doc, currentPipeId, ptBreak);
                            if (newPipeId == ElementId.InvalidElementId) break;
                            tubosCortados++;
                            var p1 = doc.GetElement(currentPipeId) as Pipe;
                            var p2 = doc.GetElement(newPipeId) as Pipe;
                            if (p1 == null || p2 == null) break;

                            var c1 = ObterConectorMaisProximo(p1.ConnectorManager, ptBreak);
                            var c2 = ObterConectorMaisProximo(p2.ConnectorManager, ptBreak);
                            if (c1 != null && c2 != null && !c1.IsConnected && !c2.IsConnected)
                            {
                                try
                                {
                                    doc.Create.NewUnionFitting(c1, c2);
                                    luvasInseridas++;
                                }
                                catch (System.Exception exSh)
                                {
                                    RelatorioOperacao.Registrar(exSh, "Luva não inserida (tipo de tubo sem regra de união) — partes religadas diretamente", p1.Id);
                                    try { c1.ConnectTo(c2); } catch (System.Exception ex2) { RelatorioOperacao.Registrar(ex2, "Religação após corte", p1.Id); }
                                }
                            }

                            // O trecho que ainda contém a extremidade final continua sendo cortado
                            currentPipeId = ContemExtremidade(p2, pFim) ? p2.Id : p1.Id;
                        }
                        catch (System.Exception ex)
                        {
                            RelatorioOperacao.Registrar(ex, "Corte de tubo", currentPipeId);
                            break;
                        }
                    }
                }
                doc.Regenerate();
            }

            // ------------------------------------------------------------------
            // 2. INVERTER LUVAS DE ACORDO COM O SENTIDO DE FLUXO
            // ------------------------------------------------------------------
            if (opcoes.InverterLuvasFluxo)
            {
                // Auditoria E10: a rotina antiga girava 180° luvas JÁ LIGADAS, o que desfaz ligações, e luva é peça
                // simétrica. Apenas reduções têm sentido; elas são orientadas pelo traçado ao serem criadas.
                RelatorioOperacao.RegistrarAviso("Inversão de luvas desativada: luvas são simétricas e girar conexões ligadas desfaz o traçado. Reduções são orientadas na criação do traçado.");
            }

            // ------------------------------------------------------------------
            // 3. ADIÇÃO / ESPECIFICAÇÃO DE BUCHA DE LATÃO NOS PONTOS DE UTILIZAÇÃO
            // ------------------------------------------------------------------
            if (opcoes.AdicionarBuchaLatao)
            {
                // Auditoria E10: antes a rotina só trocava o tipo se a conexão JÁ fosse da família da bucha e, nos demais
                // casos, apenas escrevia um comentário — o resumo contava "buchas aplicadas" sem nada ter mudado.
                // Agora: troca para um TIPO da mesma família que indique bucha de latão/LR (ChangeTypeId), mantendo
                // a geometria compatível; quando a família não tem esse tipo, o ponto é listado no relatório.
                int semTipoLr = 0;
                var fixtures = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                    .WhereElementIsNotElementType()
                    .OfClass(typeof(FamilyInstance))
                    .Cast<FamilyInstance>()
                    .ToList();

                foreach (var fix in fixtures)
                {
                    var cm = fix.MEPModel?.ConnectorManager;
                    if (cm == null) continue;

                    foreach (Connector cFix in cm.Connectors)
                    {
                        if (cFix.Domain != Domain.DomainPiping || !cFix.IsConnected) continue;
                        PipeSystemType tipoSistema;
                        try { tipoSistema = cFix.PipeSystemType; } catch (Autodesk.Revit.Exceptions.InvalidOperationException) { continue; }
                        if (tipoSistema != PipeSystemType.DomesticColdWater && tipoSistema != PipeSystemType.DomesticHotWater) continue;

                        foreach (Connector refConn in cFix.AllRefs)
                        {
                            if (refConn.Owner is not FamilyInstance fiConn || fiConn.Id == fix.Id) continue;
                            if (fiConn.Category?.Id.Value != (long)BuiltInCategory.OST_PipeFitting) continue;
                            if (EhTipoComBuchaLatao(fiConn.Symbol)) continue; // já especificado

                            var tipoLr = fiConn.Symbol?.Family?.GetFamilySymbolIds()
                                .Select(id => doc.GetElement(id) as FamilySymbol)
                                .FirstOrDefault(fs => fs != null && EhTipoComBuchaLatao(fs));

                            if (tipoLr == null)
                            {
                                semTipoLr++;
                                RelatorioOperacao.RegistrarAviso($"Ponto de {fix.Symbol?.FamilyName}: a família '{fiConn.Symbol?.FamilyName}' não tem tipo com bucha de latão (LR) — especificar manualmente.", fiConn.Id);
                                continue;
                            }
                            try
                            {
                                if (!tipoLr.IsActive) tipoLr.Activate();
                                fiConn.ChangeTypeId(tipoLr.Id);
                                buchasLataoAplicadas++;
                            }
                            catch (System.Exception ex) { RelatorioOperacao.Registrar(ex, "Troca para tipo com bucha de latão", fiConn.Id); }
                        }
                    }
                }
                buchasSemTipo = semTipoLr;
            }

            // ------------------------------------------------------------------
            // 4. NUMERAR PEÇAS, COLUNAS E CAIXAS/POÇOS ('CX_')
            // ------------------------------------------------------------------
            if (opcoes.NumerarPecasEConexoes)
            {
                // Auditoria E10: numeração estável e por sistema. Antes: todas as peças do modelo renumeradas por
                // Z/X a cada execução (as tabelas mudavam) e Marcas digitadas pelo usuário eram sobrescritas.
                // Agora: prefixo por disciplina (AF-P-001, ES-P-001...), ordem por sistema → nível → posição,
                // peças com Marca do usuário preservadas e numeração existente do plugin mantida.
                var pecas = new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType()
                    .Where(e =>
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeFitting ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeAccessory)
                    .Where(e => !(((e as FamilyInstance)?.Symbol?.FamilyName ?? "").StartsWith("cx_", StringComparison.OrdinalIgnoreCase)))
                    .Select(e => (Elemento: e, Codigo: BahrHidro.Core.Classification.SistemaHidraulicoClassifier.CodigoDisciplina(RevitSystemResolver.Resolver(e)),
                                  Ponto: (e.Location as LocationPoint)?.Point ?? XYZ.Zero))
                    .OrderBy(x => x.Codigo)
                    .ThenBy(x => Math.Round(x.Ponto.Z, 1))
                    .ThenBy(x => Math.Round(x.Ponto.X, 1))
                    .ThenBy(x => Math.Round(x.Ponto.Y, 1))
                    .ToList();

                var regexPlugin = new System.Text.RegularExpressions.Regex(@"^(AF|AQ|ES|VE|AP)-P-(\d{3,})$");
                var proximo = new Dictionary<string, int>();
                foreach (var x in pecas)
                {
                    string marca = x.Elemento.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
                    var m = regexPlugin.Match(marca);
                    if (m.Success)
                        proximo[m.Groups[1].Value] = Math.Max(proximo.TryGetValue(m.Groups[1].Value, out int n) ? n : 1, int.Parse(m.Groups[2].Value) + 1);
                }
                int preservadas = 0;
                foreach (var x in pecas)
                {
                    string marca = x.Elemento.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
                    if (regexPlugin.IsMatch(marca)) continue;                        // já numerada pelo plugin: estável
                    if (!string.IsNullOrWhiteSpace(marca)) { preservadas++; continue; } // Marca do usuário
                    int seq = proximo.TryGetValue(x.Codigo, out int s0) ? s0 : 1;
                    GravarComentarioOuMarca(x.Elemento, $"{x.Codigo}-P-{seq:000}", null);
                    proximo[x.Codigo] = seq + 1;
                    pecasNumeradas++;
                }
                if (preservadas > 0)
                    RelatorioOperacao.RegistrarAviso($"Numeração: {preservadas} peça(s) com Marca definida pelo usuário foram preservadas.");
            }

            if (opcoes.NumerarColunasVerticais)
            {
                var pipesVerticais = new FilteredElementCollector(doc)
                    .OfClass(typeof(Pipe))
                    .Cast<Pipe>()
                    .Where(p =>
                    {
                        if (p.Location is not LocationCurve lc) return false;
                        XYZ p0 = lc.Curve.GetEndPoint(0);
                        XYZ p1 = lc.Curve.GetEndPoint(1);
                        double dz = Math.Abs(p1.Z - p0.Z);
                        double dxy = Math.Sqrt(Math.Pow(p1.X - p0.X, 2) + Math.Pow(p1.Y - p0.Y, 2));
                        return dz > 2.0 && dxy < 0.15; // trecho vertical > ~0,60 m
                    })
                    .ToList();

                // Agrupa trechos verticais alinhados no mesmo eixo (X, Y) como uma mesma coluna
                var eixosColunas = new List<(double X, double Y, string Codigo)>();
                var contadoresPorPrefixo = new Dictionary<string, int>();

                foreach (var pv in pipesVerticais)
                {
                    var lc = (LocationCurve)pv.Location;
                    XYZ mid = lc.Curve.Evaluate(0.5, true);
                    // Auditoria C8: disciplina pela classificação MEP do Revit (antes: substring "es"
                    // numerava colunas de "Domestic Cold Water" como TQ).
                    string prefixo = ProdutividadeBimPlanner.ObterPrefixoColuna(RevitSystemResolver.Resolver(pv));

                    string? codigoExistente = null;
                    foreach (var eixo in eixosColunas)
                    {
                        if (Math.Sqrt(Math.Pow(mid.X - eixo.X, 2) + Math.Pow(mid.Y - eixo.Y, 2)) < 0.35 &&
                            eixo.Codigo.StartsWith(prefixo + "-"))
                        {
                            codigoExistente = eixo.Codigo;
                            break;
                        }
                    }

                    if (codigoExistente == null)
                    {
                        int prox = contadoresPorPrefixo.GetValueOrDefault(prefixo) + 1;
                        contadoresPorPrefixo[prefixo] = prox;
                        codigoExistente = $"{prefixo}-{prox:00}";
                        eixosColunas.Add((mid.X, mid.Y, codigoExistente));
                        colunasNumeradas++;
                    }

                    GravarComentarioOuMarca(pv, codigoExistente, $"Coluna Vertical {codigoExistente}");
                }
            }

            if (opcoes.NumerarCaixasEPocosCX)
            {
                var caixas = new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType()
                    .OfClass(typeof(FamilyInstance))
                    .Cast<FamilyInstance>()
                    .Where(fi =>
                        (fi.Symbol?.FamilyName ?? "").StartsWith("CX_", StringComparison.OrdinalIgnoreCase) ||
                        (fi.Name ?? "").StartsWith("CX_", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(fi => (fi.Location as LocationPoint)?.Point.X ?? 0)
                    .ToList();

                int seqCx = 1;
                foreach (var cx in caixas)
                {
                    BoundingBoxXYZ? bb = cx.get_BoundingBox(null);
                    double cotaTampaM = bb != null ? bb.Max.Z * 0.3048 : 0.0;
                    double cotaFundoM = bb != null ? bb.Min.Z * 0.3048 : 0.0;
                    double profM = Math.Max(0.0, cotaTampaM - cotaFundoM);

                    string tagCx = $"CX-{seqCx:00}";
                    string infoCotas = $"{tagCx} | CT={cotaTampaM:0.00}m | CF={cotaFundoM:0.00}m | H={profM:0.00}m";
                    GravarComentarioOuMarca(cx, tagCx, infoCotas);
                    caixasNumeradas++;
                    seqCx++;
                }
            }

            // ------------------------------------------------------------------
            // 5. TRACEJAR TUBOS NA VISTA ATUAL
            // ------------------------------------------------------------------
            if (opcoes.TracejarTubosVistaAtual)
            {
                var dashedPattern = new FilteredElementCollector(doc)
                    .OfClass(typeof(LinePatternElement))
                    .Cast<LinePatternElement>()
                    .FirstOrDefault(lp =>
                        lp.Name.Contains("Tracej", StringComparison.OrdinalIgnoreCase) ||
                        lp.Name.Contains("Dash", StringComparison.OrdinalIgnoreCase) ||
                        lp.Name.Contains("Hidden", StringComparison.OrdinalIgnoreCase));

                if (dashedPattern != null)
                {
                    var viewPipes = new FilteredElementCollector(doc, activeView.Id)
                        .OfClass(typeof(Pipe))
                        .ToElements();

                    foreach (var vp in viewPipes)
                    {
                        var ogs = activeView.GetElementOverrides(vp.Id);
                        ogs.SetProjectionLinePatternId(dashedPattern.Id);
                        try
                        {
                            activeView.SetElementOverrides(vp.Id, ogs);
                            tubosTracejados++;
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }
                }
            }

            // ------------------------------------------------------------------
            // 6. UNIFICAR PARÂMETROS PARA TABELAS & QUANTITATIVOS
            // ------------------------------------------------------------------
            if (opcoes.UnificarParametrosETabelas)
            {
                var mepElems = new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType()
                    .Where(e =>
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeCurves ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeFitting ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PipeAccessory ||
                        e.Category?.Id.Value == (long)BuiltInCategory.OST_PlumbingFixtures)
                    .ToList();

                foreach (var el in mepElems)
                {
                    string sys = el.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString() ?? "HID";
                    string size = el.get_Parameter(BuiltInParameter.RBS_CALCULATED_SIZE)?.AsString()
                                  ?? el.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsValueString()
                                  ?? "";
                    string fam = (el as FamilyInstance)?.Symbol?.FamilyName ?? el.Name ?? "Elemento";
                    string resumoUnificado = $"{sys} | {fam} {size}".Trim();

                    Parameter? pDesc = el.LookupParameter("SH_Descricao_Unificada")
                                       ?? el.LookupParameter("Descrição Unificada")
                                       ?? el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);

                    if (pDesc != null && !pDesc.IsReadOnly && string.IsNullOrWhiteSpace(pDesc.AsString()))
                    {
                        try
                        {
                            pDesc.Set(resumoUnificado);
                            paramsUnificados++;
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }
                }
            }

            // ------------------------------------------------------------------
            // 7. GERAR RAMAIS POR AMBIENTE (TRAÇADO AUTOMÁTICO BÁSICO)
            // ------------------------------------------------------------------
            if (opcoes.GerarRamaisPorAmbiente)
            {
                var pipeType = new FilteredElementCollector(doc)
                    .OfClass(typeof(PipeType))
                    .Cast<PipeType>()
                    .FirstOrDefault();

                var coldSysType = new FilteredElementCollector(doc)
                    .OfClass(typeof(PipingSystemType))
                    .Cast<PipingSystemType>()
                    .FirstOrDefault(st => st.SystemClassification == MEPSystemClassification.DomesticColdWater);

                var level = activeView.GenLevel ?? new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => l.Elevation)
                    .FirstOrDefault();

                if (pipeType != null && coldSysType != null && level != null)
                {
                    var rooms = new FilteredElementCollector(doc, activeView.Id)
                        .OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType()
                        .Cast<Room>()
                        .Where(r => r.Area > 0)
                        .ToList();

                    var fixtures = new FilteredElementCollector(doc, activeView.Id)
                        .OfCategory(BuiltInCategory.OST_PlumbingFixtures)
                        .WhereElementIsNotElementType()
                        .OfClass(typeof(FamilyInstance))
                        .Cast<FamilyInstance>()
                        .ToList();

                    foreach (var room in rooms.Take(3))
                    {
                        var pontosAmbiente = new List<XYZ>();
                        Level? nivelAmbiente = null; // Auditoria C5: nível do aparelho, não da vista ativa
                        foreach (var fix in fixtures)
                        {
                            if (fix.Location is not LocationPoint lp) continue;
                            if (!room.IsPointInRoom(lp.Point)) continue;
                            nivelAmbiente ??= RevitLevelResolver.ResolverNivel(fix);

                            var cm = fix.MEPModel?.ConnectorManager;
                            if (cm == null) continue;
                            foreach (Connector c in cm.Connectors)
                            {
                                if (c.Domain == Domain.DomainPiping &&
                                    c.PipeSystemType == PipeSystemType.DomesticColdWater &&
                                    !c.IsConnected)
                                {
                                    pontosAmbiente.Add(c.Origin);
                                }
                            }
                        }

                        if (pontosAmbiente.Count >= 2)
                        {
                            // Cria barrilete/ramal distribuidor horizontal ligando os pontos do ambiente
                            Level nivelTubos = nivelAmbiente ?? level;
                            double zBarrilete = nivelTubos.Elevation + (2.40 / 0.3048); // H = 2,40 m
                            var ordenados = pontosAmbiente.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();

                            for (int idx = 0; idx < ordenados.Count; idx++)
                            {
                                XYZ ptPonto = ordenados[idx];
                                XYZ ptTopo = new XYZ(ptPonto.X, ptPonto.Y, zBarrilete);
                                try
                                {
                                    Pipe.Create(doc, coldSysType.Id, pipeType.Id, nivelTubos.Id, ptTopo, ptPonto);
                                    ramaisGerados++;
                                }
                                catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

                                if (idx > 0)
                                {
                                    XYZ ptAntTopo = new XYZ(ordenados[idx - 1].X, ordenados[idx - 1].Y, zBarrilete);
                                    if (ptAntTopo.DistanceTo(ptTopo) > 0.15)
                                    {
                                        try
                                        {
                                            Pipe.Create(doc, coldSysType.Id, pipeType.Id, nivelTubos.Id, ptAntTopo, ptTopo);
                                            ramaisGerados++;
                                        }
                                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            tx.Commit();

            return
                $"Execução concluída no modelo Revit 2026:\n" +
                $"• Tubos cortados em barras comerciais ({(string.IsNullOrEmpty(escopoCorte) ? "—" : escopoCorte)}; comprimento útil = barra − {opcoes.DescontoBolsaMetros:F2} m de bolsa): {tubosCortados} cortes ({luvasInseridas} luvas inseridas)\n" +
                $"• Conexões trocadas para tipo com bucha de latão (LR): {buchasLataoAplicadas}{(buchasSemTipo > 0 ? $" — {buchasSemTipo} ponto(s) sem tipo LR na família (ver relatório)" : "")}\n" +
                $"• Numeração automática: {pecasNumeradas} peças | {colunasNumeradas} colunas | {caixasNumeradas} caixas (CX_)\n" +
                $"• Tubos tracejados na vista: {tubosTracejados} | Parâmetros unificados: {paramsUnificados}\n" +
                $"• Trechos de ramais gerados por ambiente: {ramaisGerados}";
        }

        private static Connector? ObterConectorMaisProximo(ConnectorManager? cm, XYZ alvo)
        {
            if (cm == null) return null;
            return cm.Connectors
                .Cast<Connector>()
                .OrderBy(c => c.Origin.DistanceTo(alvo))
                .FirstOrDefault();
        }

        private static bool ContemExtremidade(Pipe tubo, XYZ ponto)
        {
            if (tubo.Location is not LocationCurve lc) return false;
            return lc.Curve.GetEndPoint(0).DistanceTo(ponto) < 1e-3 || lc.Curve.GetEndPoint(1).DistanceTo(ponto) < 1e-3;
        }

        private static bool EhTipoComBuchaLatao(FamilySymbol? fs)
        {
            if (fs == null) return false;
            var p = BahrHidro.Core.Classification.SistemaHidraulicoClassifier.Tokenizar($"{fs.FamilyName} {fs.Name}");
            return p.Contains("lr") || (p.Any(w => w.StartsWith("bucha")) && p.Any(w => w.StartsWith("lat"))) || p.Any(w => w.StartsWith("azul"));
        }

        private static void GravarComentarioOuMarca(Element el, string? marca, string? comentario)
        {
            if (!string.IsNullOrWhiteSpace(marca))
            {
                Parameter? pMark = el.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (pMark != null && !pMark.IsReadOnly)
                {
                    try { pMark.Set(marca); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                }
            }

            // Auditoria C9: antes este método sobrescrevia o comentário de qualquer elemento — inclusive a
            // identidade dos tubos do plugin e textos do usuário. Agora a identidade fica no storage e
            // comentários escritos pelo usuário em elementos próprios dele são preservados.
            if (!string.IsNullOrWhiteSpace(comentario) && SmartHidroStorage.PodeSobrescreverComentario(el))
            {
                try { SmartHidroStorage.GravarAnotacao(el, comentario); }
                catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh, "Comentário não gravado", el.Id); }
            }
        }
    }
}
