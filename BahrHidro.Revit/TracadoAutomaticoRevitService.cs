using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BahrHidro.Core.Routing;
using BahrHidro.Revit.Services;

namespace BahrHidro.Revit
{
    public sealed class Tracado3DExternalEventHandler : IExternalEventHandler
    {
        public IList<PontoTracadoItem> Pontos { get; set; } = new List<PontoTracadoItem>();
        public bool ModoDetectarAguaFria { get; set; } = false;

        public void Execute(UIApplication uiApp)
        {
            // Auditoria C13: escopo de relatório — falhas registradas aparecem na mensagem final.
            using var relatorioOperacao = RelatorioOperacao.Iniciar(GetName());
            try
            {
                if (ModoDetectarAguaFria)
                {
                    string resDet = TracadoAutomaticoRevitService.ExecutarDeteccaoAguaFria(uiApp);
                    RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Detecção de Rede Água Fria", resDet);
                }
                else
                {
                    string resTrac = TracadoAutomaticoRevitService.ExecutarGeracaoTracado3D(uiApp, Pontos);
                    RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Traçado Automático 3D", resTrac);
                }
            }
            catch (Exception ex)
            {
                RelatorioOperacao.MostrarResultado(uiApp, "Smart Hidro — Aviso", $"Falha na operação:\n{ex.Message}");
            }
        }

        public string GetName() => "SmartHidro.Tracado3DeDeteccaoAF";
    }

    /// <remarks>Fachada LEGADA do traçado automático (ExternalEvent próprio). Preferir RevitAutoRouter + motor Core. Candidata à remoção após validação no Revit.</remarks>
    public static class TracadoAutomaticoRevitService
    {
        private static Tracado3DExternalEventHandler? _handler;
        private static ExternalEvent? _externalEvent;

        private sealed class PontoAlinhadoParede
        {
            public XYZ PontoParedeXY { get; set; } = XYZ.Zero;
            public double ZConsumo { get; set; }
            public string ParedeIdChave { get; set; } = "LIVRE";
            public XYZ DirecaoParede { get; set; } = XYZ.BasisX;
            public string Rotulo { get; set; } = string.Empty;
        }

        public static void Inicializar(UIControlledApplication application)
        {
            _handler = new Tracado3DExternalEventHandler();
            _externalEvent = ExternalEvent.Create(_handler);
            TracadoAutomaticoPlanner.GerarTracado3DCallback = SolicitarTracado3D;
            TracadoAutomaticoPlanner.DetectarAguaFriaCallback = SolicitarDeteccaoAguaFria;
        }

        public static string SolicitarTracado3D(IList<PontoTracadoItem> pontos)
        {
            if (_handler == null || _externalEvent == null)
            {
                _handler = new Tracado3DExternalEventHandler();
                _externalEvent = ExternalEvent.Create(_handler);
            }
            _handler.ModoDetectarAguaFria = false;
            _handler.Pontos = pontos ?? new List<PontoTracadoItem>();
            var req = _externalEvent.Raise();
            return req == ExternalEventRequest.Accepted
                ? "Comando de Traçado 3D enviado ao Revit 2026! Sem aparelhos informados/selecionados, o traçado usa direto os pontos de Joelho LR confirmados no reconhecimento; só se não houver nenhum, peça a seleção dos aparelhos na tela do Revit."
                : $"Solicitação enviada ao Revit (Status: {req}).";
        }

        public static string SolicitarDeteccaoAguaFria()
        {
            if (_handler == null || _externalEvent == null)
            {
                _handler = new Tracado3DExternalEventHandler();
                _externalEvent = ExternalEvent.Create(_handler);
            }
            _handler.ModoDetectarAguaFria = true;
            var req = _externalEvent.Raise();
            return req == ExternalEventRequest.Accepted
                ? "Varrendo tubulações de Água Fria no modelo Revit 2026..."
                : $"Solicitação enviada ao Revit (Status: {req}).";
        }

        public static string ExecutarGeracaoTracado3D(UIApplication uiApp, IList<PontoTracadoItem> pontosInformados)
        {
            UIDocument? uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null)
                return "Nenhum documento aberto no Revit.";

            Document doc = uidoc.Document;

            // 1. Coletar aparelhos selecionados ou informados
            var elementosAlvo = new List<(Element Elem, double AlturaM, string Rotulo)>();

            if (pontosInformados != null && pontosInformados.Count > 0)
            {
                foreach (var p in pontosInformados)
                {
                    if (p.ElementIdValue <= 0) continue;
                    var el = doc.GetElement(new ElementId(p.ElementIdValue));
                    if (el != null)
                    {
                        double alt = p.AlturaPontoMetros > 0
                            ? p.AlturaPontoMetros
                            : TracadoAutomaticoPlanner.ObterAlturaNormativaMetros(p.TipoAparelho);
                        elementosAlvo.Add((el, alt, p.TipoAparelho));
                    }
                }
            }

            if (elementosAlvo.Count == 0)
            {
                foreach (var id in uidoc.Selection.GetElementIds())
                {
                    var el = doc.GetElement(id);
                    if (el == null) continue;
                    string nome = ((el as FamilyInstance)?.Symbol?.FamilyName ?? "") + " " + (el.Name ?? "");
                    double alt = TracadoAutomaticoPlanner.ObterAlturaNormativaMetros(nome);
                    elementosAlvo.Add((el, alt, nome.Trim()));
                }
            }

            // Ponte com o reconhecimento: pontos de bocal (Joelho LR) confirmados/inseridos, marcados no modelo.
            var pontosConfirmados = ReconhecedorGeometriaHidraulicaService.ColetarPontosBocalConfirmados(doc);
            int pontosConfirmadosUsados = 0;
            if (elementosAlvo.Count == 0 && pontosConfirmados.Count > 0)
            {
                foreach (var pc in pontosConfirmados)
                    elementosAlvo.Add((pc.Elemento, pc.AlturaM, pc.Rotulo));
                pontosConfirmadosUsados = pontosConfirmados.Count;
            }

            if (elementosAlvo.Count == 0)
            {
                try
                {
                    var refs = uidoc.Selection.PickObjects(
                        ObjectType.Element,
                        "Selecione os aparelhos hidráulicos (Vaso, Chuveiro, Pia/Lavatório) e clique em Concluir.");

                    foreach (var r in refs)
                    {
                        var el = doc.GetElement(r.ElementId);
                        if (el == null) continue;
                        string nome = ((el as FamilyInstance)?.Symbol?.FamilyName ?? "") + " " + (el.Name ?? "");
                        double alt = TracadoAutomaticoPlanner.ObterAlturaNormativaMetros(nome);
                        elementosAlvo.Add((el, alt, nome.Trim()));
                    }
                }
                catch
                {
                    return "Nenhum ponto de bocal (Joelho LR) confirmado foi encontrado no modelo e a seleção de aparelhos foi cancelada.\n" +
                           "Use \"Detectar/Inserir bocais\" (ou a janela de revisão) antes do traçado, ou selecione os aparelhos no Revit e clique em Gerar Traçado.";
                }
            }

            if (elementosAlvo.Count == 0)
                return "Nenhum aparelho válido encontrado para gerar o traçado 3D.";

            // 2. MODO EXCLUSIVO: exige o PipeType oficial (Soldável) da biblioteca carregada. Sem fallback para Default/Standard/genéricos.
            var pipeType = ResolucaoTemplateRevit.ObterPipeTypeAguaFriaExclusivo(doc, out string? erroPipeType);
            if (pipeType == null)
                return erroPipeType ?? CarregadorBibliotecaFabricante.MensagemCarregarBiblioteca;

            var coldSys = new FilteredElementCollector(doc)
                .OfClass(typeof(PipingSystemType))
                .Cast<PipingSystemType>()
                .FirstOrDefault(st =>
                    st.SystemClassification == MEPSystemClassification.DomesticColdWater ||
                    st.Name.Contains("Fria", StringComparison.OrdinalIgnoreCase) ||
                    st.Name.Contains("Cold", StringComparison.OrdinalIgnoreCase))
                ?? new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().FirstOrDefault();

            if (coldSys == null)
                return "Nenhum Sistema de Tubulação (PipingSystemType) encontrado no template.";

            // Auditoria C5: o nível vinha de doc.ActiveView.GenLevel — NULL em vistas 3D e cortes —
            // e caía no nível mais baixo do projeto. Agora cada aparelho é traçado no SEU pavimento.
            var gruposPorNivel = elementosAlvo
                .Select(e => (Item: e, Nivel: RevitLevelResolver.ResolverNivel(e.Elem)))
                .Where(x => x.Nivel != null)
                .GroupBy(x => x.Nivel!.Id.Value)
                .Select(g => (Nivel: g.First().Nivel!, Itens: g.Select(x => x.Item).ToList()))
                .OrderBy(g => g.Nivel.Elevation)
                .ToList();

            int semNivel = elementosAlvo.Count - gruposPorNivel.Sum(g => g.Itens.Count);
            if (gruposPorNivel.Count == 0)
                return "Não foi possível identificar o pavimento (Level) dos aparelhos selecionados.";

            // 3. Coletar todas as paredes (do modelo atual e de vínculos RVT) para alinhar os tubos no eixo da parede
            var paredesDisponiveis = ColetarCurvasParedes(doc);

            int tubosCriados = 0;
            int conexoesCriadas = 0;
            int paredesAtendidas = 0;
            int aparelhosAtendidos = 0;

            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Gerar Traçado 3D Alinhado à Parede");
            tx.Start();

            foreach (var (level, elementosDoNivel) in gruposPorNivel)
            {
                var pontosAlinhados = new List<PontoAlinhadoParede>();
                foreach (var (el, altM, rotulo) in elementosDoNivel)
                {
                    var pAlinhado = ProjetarNoEixoDaParede(el, paredesDisponiveis, level.Elevation, altM, rotulo);
                    if (pAlinhado != null)
                        pontosAlinhados.Add(pAlinhado);
                }

                if (pontosAlinhados.Count == 0)
                    continue;

                // 4. Agrupar por parede para evitar zigue-zague entre paredes diferentes
                var gruposPorParede = pontosAlinhados
                    .GroupBy(p => p.ParedeIdChave)
                    .ToList();
                paredesAtendidas += gruposPorParede.Count;
                aparelhosAtendidos += pontosAlinhados.Count;

                double zBarrilete = Math.Max(
                    level.Elevation + (2.35 / 0.3048),
                    pontosAlinhados.Max(p => p.ZConsumo) + (0.25 / 0.3048));

                double diamBarriletePes = 32.0 / 304.8; // DN 32 mm
                double diamSubRamalPes = 25.0 / 304.8; // DN 25 mm
                // Auditoria E6: 7,6 cm era menor que duas conexões DN 25; 15 cm garante espaço para os encaixes.
                double distMinimaTrecho = 0.15 / 0.3048;

                var pontasPorGrupo = new List<(XYZ Inicio, XYZ Fim, Pipe TuboInicio, Pipe TuboFim, XYZ Direcao)>();


                foreach (var grupo in gruposPorParede)
                {
                    var itensGrupo = grupo.ToList();
                    XYZ dir = itensGrupo[0].DirecaoParede;

                    // Ordena os aparelhos sequencialmente ao longo da parede (sem ir e voltar)
                    var ordenadosNaParede = itensGrupo
                        .OrderBy(p => p.PontoParedeXY.X * dir.X + p.PontoParedeXY.Y * dir.Y)
                        .ToList();

                    // Remove duplicatas muito próximas (< 12 cm) no mesmo eixo
                    var filtrados = new List<PontoAlinhadoParede>();
                    foreach (var item in ordenadosNaParede)
                    {
                        if (filtrados.Count == 0 ||
                            filtrados.Last().PontoParedeXY.DistanceTo(item.PontoParedeXY) >= 0.40)
                        {
                            filtrados.Add(item);
                        }
                    }

                    var descidas = new List<(XYZ Topo, Pipe SubRamal)>();
                    foreach (var pt in filtrados)
                    {
                        XYZ pBase = new XYZ(pt.PontoParedeXY.X, pt.PontoParedeXY.Y, pt.ZConsumo);
                        XYZ pTopo = new XYZ(pt.PontoParedeXY.X, pt.PontoParedeXY.Y, zBarrilete);
                        if (pBase.DistanceTo(pTopo) < distMinimaTrecho) continue;

                        try
                        {
                            Pipe sub = Pipe.Create(doc, coldSys.Id, pipeType.Id, level.Id, pTopo, pBase);
                            sub.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(diamSubRamalPes);
                            tubosCriados++;
                            descidas.Add((pTopo, sub));
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }

                    // Cria o trecho horizontal reto dentro da mesma parede ligando as descidas
                    var horizontaisParede = new List<Pipe>();
                    for (int i = 0; i < descidas.Count - 1; i++)
                    {
                        XYZ a = descidas[i].Topo;
                        XYZ b = descidas[i + 1].Topo;
                        if (a.DistanceTo(b) < distMinimaTrecho) continue;

                        try
                        {
                            Pipe pHoriz = Pipe.Create(doc, coldSys.Id, pipeType.Id, level.Id, a, b);
                            pHoriz.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(diamBarriletePes);
                            tubosCriados++;
                            horizontaisParede.Add(pHoriz);
                        }
                        catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                    }

                    // Insere joelhos nas pontas e tês nos pontos intermediários dentro da parede
                    for (int i = 0; i < descidas.Count; i++)
                    {
                        XYZ no = descidas[i].Topo;
                        var cVert = ObterConectorProximo(descidas[i].SubRamal, no);
                        if (cVert == null || cVert.IsConnected) continue;

                        var hConectados = horizontaisParede
                            .Where(h => h.Location is LocationCurve lc &&
                                        (lc.Curve.GetEndPoint(0).DistanceTo(no) < 0.03 ||
                                         lc.Curve.GetEndPoint(1).DistanceTo(no) < 0.03))
                            .ToList();

                        if (hConectados.Count == 1)
                        {
                            var cH = ObterConectorProximo(hConectados[0], no);
                            if (cH != null && !cH.IsConnected)
                            {
                                try { doc.Create.NewElbowFitting(cVert, cH); conexoesCriadas++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                            }
                        }
                        else if (hConectados.Count == 2)
                        {
                            var cH1 = ObterConectorProximo(hConectados[0], no);
                            var cH2 = ObterConectorProximo(hConectados[1], no);
                            if (cH1 != null && cH2 != null && !cH1.IsConnected && !cH2.IsConnected)
                            {
                                try { doc.Create.NewTeeFitting(cH1, cH2, cVert); conexoesCriadas++; } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                            }
                        }
                    }

                    if (horizontaisParede.Count > 0)
                    {
                        var hIni = horizontaisParede.First();
                        var hFim = horizontaisParede.Last();
                        XYZ pIni = (hIni.Location as LocationCurve)!.Curve.GetEndPoint(0);
                        XYZ pFim = (hFim.Location as LocationCurve)!.Curve.GetEndPoint(1);
                        pontasPorGrupo.Add((pIni, pFim, hIni, hFim, dir));
                    }
                    else if (descidas.Count == 1)
                    {
                        pontasPorGrupo.Add((descidas[0].Topo, descidas[0].Topo, descidas[0].SubRamal, descidas[0].SubRamal, dir));
                    }
                }

                // 5. Se houver 2 paredes distintas (ex.: banheiro em L), interliga as pontas mais próximas com no máximo 1 canto de 90°
                if (pontasPorGrupo.Count >= 2)
                {
                    for (int g = 0; g < pontasPorGrupo.Count - 1; g++)
                    {
                        var gA = pontasPorGrupo[g];
                        var gB = pontasPorGrupo[g + 1];

                        // Escolhe o par de extremidades mais próximo entre as duas paredes
                        var pares = new[]
                        {
                            (PtA: gA.Inicio, TuboA: gA.TuboInicio, PtB: gB.Inicio, TuboB: gB.TuboInicio),
                            (PtA: gA.Inicio, TuboA: gA.TuboInicio, PtB: gB.Fim,    TuboB: gB.TuboFim),
                            (PtA: gA.Fim,    TuboA: gA.TuboFim,    PtB: gB.Inicio, TuboB: gB.TuboInicio),
                            (PtA: gA.Fim,    TuboA: gA.TuboFim,    PtB: gB.Fim,    TuboB: gB.TuboFim)
                        };

                        var melhor = pares.OrderBy(x => x.PtA.DistanceTo(x.PtB)).First();
                        if (melhor.PtA.DistanceTo(melhor.PtB) < distMinimaTrecho || melhor.PtA.DistanceTo(melhor.PtB) > 15.0)
                            continue;

                        // Auditoria E6: o canto era (PtB.X, PtA.Y) — só correto para paredes alinhadas aos eixos globais.
                        // Agora é a interseção das direções reais das duas paredes no plano.
                        XYZ? canto = IntersecaoNoPlano(melhor.PtA, gA.Direcao, melhor.PtB, gB.Direcao, zBarrilete);
                        if (canto != null && melhor.PtA.DistanceTo(canto) > distMinimaTrecho && canto.DistanceTo(melhor.PtB) > distMinimaTrecho &&
                            melhor.PtA.DistanceTo(canto) < 15.0 && canto.DistanceTo(melhor.PtB) < 15.0)
                        {
                            RelatorioOperacao.RegistrarAviso("Interligação entre paredes criada: verifique no encontro com o barrilete de cada parede a substituição do joelho por tê.", melhor.TuboA.Id);
                            try
                            {
                                Pipe pL1 = Pipe.Create(doc, coldSys.Id, pipeType.Id, level.Id, melhor.PtA, canto);
                                Pipe pL2 = Pipe.Create(doc, coldSys.Id, pipeType.Id, level.Id, canto, melhor.PtB);
                                pL1.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(diamBarriletePes);
                                pL2.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(diamBarriletePes);
                                tubosCriados += 2;

                                var c1 = ObterConectorProximo(pL1, canto);
                                var c2 = ObterConectorProximo(pL2, canto);
                                if (c1 != null && c2 != null)
                                {
                                    doc.Create.NewElbowFitting(c1, c2);
                                    conexoesCriadas++;
                                }
                            }
                            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                        else
                        {
                            try
                            {
                                Pipe pDir = Pipe.Create(doc, coldSys.Id, pipeType.Id, level.Id, melhor.PtA, melhor.PtB);
                                pDir.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(diamBarriletePes);
                                tubosCriados++;
                            }
                            catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }
                        }
                    }
                }
            }

            GarantirDetalheFinoVistas3D(doc);
            tx.ConfirmarOuFalhar();

            return
                $"Traçado 3D alinhado às paredes concluído!\n\n" +
                $"• Pavimentos atendidos: {gruposPorNivel.Count} ({string.Join(", ", gruposPorNivel.Select(g => g.Nivel.Name))})\n" +
                $"• Paredes atendidas: {paredesAtendidas}\n" +
                $"• Aparelhos atendidos: {aparelhosAtendidos}\n" +
                (pontosConfirmadosUsados > 0
                    ? $"• Pontos de bocal (Joelho LR) confirmados: {pontosConfirmadosUsados} encontrado(s) no modelo, {aparelhosAtendidos} conectado(s) ao traçado\n"
                    : pontosConfirmados.Count > 0
                        ? $"• Pontos de bocal confirmados no modelo: {pontosConfirmados.Count} (não usados: há aparelhos informados/selecionados; limpe a seleção para usá-los)\n"
                        : "") +
                $"• Trechos de tubo criados no eixo da parede: {tubosCriados}\n" +
                $"• Conexões (Joelhos/Tês) aplicadas: {conexoesCriadas}" +
                (semNivel > 0 ? $"\n\n⚠ {semNivel} elemento(s) sem pavimento identificável foram ignorados." : "");
        }

        /// <summary>Vistas 3D do SmartHidro (e a vista 3D ativa) em ViewDetailLevel.Fine, evitando tubos deformados/linhas. Dentro da transação.</summary>
        private static void GarantirDetalheFinoVistas3D(Document doc)
        {
            try
            {
                var vistas = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                    .Where(v => !v.IsTemplate && v.Name.StartsWith("Smart Hidro", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (doc.ActiveView is View3D ativa && !ativa.IsTemplate && !vistas.Any(v => v.Id == ativa.Id)) vistas.Add(ativa);
                foreach (var v in vistas)
                {
                    try { if (v.DetailLevel != ViewDetailLevel.Fine) v.DetailLevel = ViewDetailLevel.Fine; }
                    catch (System.Exception exV) { RelatorioOperacao.Registrar(exV); }
                }
            }
            catch (System.Exception ex) { RelatorioOperacao.Registrar(ex); }
        }

        private static List<(string Chave, Line LinhaXY)> ColetarCurvasParedes(Document doc)
        {
            var resultado = new List<(string Chave, Line LinhaXY)>();

            // Paredes do modelo hospedeiro
            var walls = new FilteredElementCollector(doc)
                .OfClass(typeof(Wall))
                .Cast<Wall>()
                .ToList();

            foreach (var w in walls)
            {
                if (w.Location is LocationCurve lc && lc.Curve is Line line)
                {
                    XYZ desloc = DeslocamentoAteEixoCentral(w, null);
                    XYZ p0 = new XYZ(line.GetEndPoint(0).X + desloc.X, line.GetEndPoint(0).Y + desloc.Y, 0);
                    XYZ p1 = new XYZ(line.GetEndPoint(1).X + desloc.X, line.GetEndPoint(1).Y + desloc.Y, 0);
                    if (p0.DistanceTo(p1) > 0.1)
                        resultado.Add(($"HOST_{w.Id.Value}", Line.CreateBound(p0, p1)));
                }
            }

            // Paredes de vínculos arquitetônicos (RevitLinkInstance)
            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document? linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;
                Transform tf = link.GetTotalTransform();

                var linkWalls = new FilteredElementCollector(linkDoc)
                    .OfClass(typeof(Wall))
                    .Cast<Wall>()
                    .ToList();

                foreach (var lw in linkWalls)
                {
                    if (lw.Location is LocationCurve lc && lc.Curve is Line line)
                    {
                        XYZ desloc = DeslocamentoAteEixoCentral(lw, tf);
                        XYZ g0 = tf.OfPoint(line.GetEndPoint(0));
                        XYZ g1 = tf.OfPoint(line.GetEndPoint(1));
                        XYZ p0 = new XYZ(g0.X + desloc.X, g0.Y + desloc.Y, 0);
                        XYZ p1 = new XYZ(g1.X + desloc.X, g1.Y + desloc.Y, 0);
                        if (p0.DistanceTo(p1) > 0.1)
                            resultado.Add(($"LINK_{link.Id.Value}_{lw.Id.Value}", Line.CreateBound(p0, p1)));
                    }
                }
            }

            return resultado;
        }

        private static PontoAlinhadoParede? ProjetarNoEixoDaParede(
            Element el,
            List<(string Chave, Line LinhaXY)> paredes,
            double levelElevationPes,
            double alturaNormativaM,
            string rotulo)
        {
            double zAlvo = levelElevationPes + (alturaNormativaM / 0.3048);
            XYZ? ptOrigem = null;

            if (el.Location is LocationPoint lp)
                ptOrigem = lp.Point;
            else if (el.get_BoundingBox(null) is BoundingBoxXYZ bb)
                ptOrigem = (bb.Min + bb.Max) * 0.5;

            if (ptOrigem == null) return null;

            XYZ ptXY = new XYZ(ptOrigem.X, ptOrigem.Y, 0);

            // 1. Se a família estiver hospedada diretamente em uma Wall, projeta no eixo dela
            if (el is FamilyInstance fi && fi.Host is Wall hostWall &&
                hostWall.Location is LocationCurve hostLc && hostLc.Curve is Line hostLine)
            {
                XYZ h0 = new XYZ(hostLine.GetEndPoint(0).X, hostLine.GetEndPoint(0).Y, 0);
                XYZ h1 = new XYZ(hostLine.GetEndPoint(1).X, hostLine.GetEndPoint(1).Y, 0);
                var boundHost = Line.CreateBound(h0, h1);
                var proj = boundHost.Project(ptXY);
                if (proj != null)
                {
                    return new PontoAlinhadoParede
                    {
                        PontoParedeXY = proj.XYZPoint,
                        ZConsumo = zAlvo,
                        ParedeIdChave = $"HOST_{hostWall.Id.Value}",
                        DirecaoParede = boundHost.Direction,
                        Rotulo = rotulo
                    };
                }
            }

            // 2. Caso contrário (ou se a parede estiver em um vínculo RVT), busca a parede mais próxima até 1,20 m (4 pés)
            string melhorChave = "LIVRE";
            XYZ melhorPonto = ptXY;
            XYZ melhorDir = XYZ.BasisX;
            double menorDist = 4.0; // 1,22 metros

            foreach (var (chave, linha) in paredes)
            {
                var proj = linha.Project(ptXY);
                if (proj != null && proj.Distance < menorDist)
                {
                    menorDist = proj.Distance;
                    melhorPonto = proj.XYZPoint;
                    melhorChave = chave;
                    melhorDir = linha.Direction;
                }
            }

            return new PontoAlinhadoParede
            {
                PontoParedeXY = melhorPonto,
                ZConsumo = zAlvo,
                ParedeIdChave = melhorChave,
                DirecaoParede = melhorDir,
                Rotulo = rotulo
            };
        }

        public static string ExecutarDeteccaoAguaFria(UIApplication uiApp)
        {
            UIDocument? uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null)
                return "Nenhum documento aberto no Revit.";

            Document doc = uidoc.Document;

            var todosTubos = new FilteredElementCollector(doc)
                .OfClass(typeof(Pipe))
                .Cast<Pipe>()
                .ToList();

            // Auditoria C8/E11: antes, qualquer tubo não reconhecido (gás, incêndio, "Other") era
            // somado à água fria. Agora só entra o que for classificado como AF; os indefinidos são informados.
            var tubosAF = new List<Pipe>();
            int tubosIndefinidos = 0;
            foreach (var p in todosTubos)
            {
                var disciplina = RevitSystemResolver.Resolver(p);
                if (disciplina == BahrHidro.Core.Classification.DisciplinaHidraulica.AguaFria)
                    tubosAF.Add(p);
                else if (disciplina == BahrHidro.Core.Classification.DisciplinaHidraulica.Indefinida)
                    tubosIndefinidos++;
            }

            if (tubosAF.Count == 0)
            {
                return
                    $"Foram encontrados {todosTubos.Count} tubo(s) no arquivo, mas nenhum está no sistema de Água Fria.\n\n" +
                    "Verifique se os tubos não estão dentro de um vínculo RVT (Link) ou se o 'System Type' está definido como Água Fria / Domestic Cold Water.";
            }

            double metragemTotal = tubosAF.Sum(p => (p.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH)?.AsDouble() ?? 0.0) * 0.3048);

            try { uidoc.Selection.SetElementIds(tubosAF.Select(p => p.Id).ToList()); } catch (System.Exception exSh) { RelatorioOperacao.Registrar(exSh); }

            return
                $"Rede de Água Fria detectada e selecionada no modelo!\n\n" +
                $"• Trechos encontrados: {tubosAF.Count}\n" +
                $"• Comprimento total de tubulação: {metragemTotal:0.00} m" +
                (tubosIndefinidos > 0
                    ? $"\n\n⚠ {tubosIndefinidos} tubo(s) com sistema não classificado (ex.: 'Other') NÃO foram incluídos. " +
                      "Atribua um Tipo de Sistema de Água Fria a eles para considerá-los."
                    : "");
        }

        /// <summary>
        /// Auditoria E6: a linha de localização da parede só coincide com o eixo quando "Linha de localização"
        /// é "Eixo da parede"; nas demais opções (face de acabamento, núcleo) o tubo caía na face. Retorna o
        /// deslocamento horizontal (coordenadas do hospedeiro) da linha de localização até o eixo central.
        /// O sinal de GetOffsetForLocationLine é calibrado pela face externa, que deve ficar do lado de Orientation.
        /// </summary>
        private static XYZ DeslocamentoAteEixoCentral(Wall w, Transform? tf)
        {
            try
            {
                int ll = w.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.AsInteger() ?? (int)WallLocationLine.WallCenterline;
                if (ll == (int)WallLocationLine.WallCenterline) return XYZ.Zero;

                double offset;
                var cs = w.WallType?.GetCompoundStructure();
                if (cs != null)
                {
                    offset = cs.GetOffsetForLocationLine((WallLocationLine)ll);
                    if (cs.GetOffsetForLocationLine(WallLocationLine.FinishFaceExterior) < 0) offset = -offset; // calibra o sinal
                }
                else
                {
                    offset = ll == (int)WallLocationLine.FinishFaceExterior ? w.Width / 2.0
                           : ll == (int)WallLocationLine.FinishFaceInterior ? -w.Width / 2.0 : 0.0;
                }

                XYZ n = tf != null ? tf.OfVector(w.Orientation) : w.Orientation;
                n = new XYZ(n.X, n.Y, 0);
                if (n.GetLength() < 1e-6) return XYZ.Zero;
                return n.Normalize().Multiply(-offset);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return XYZ.Zero; // estrutura não homogênea verticalmente (ex.: parede empilhada): mantém a linha
            }
        }

        /// <summary>Interseção de duas retas no plano XY (cota z dada); null se forem paralelas.</summary>
        private static XYZ? IntersecaoNoPlano(XYZ pA, XYZ dA, XYZ pB, XYZ dB, double z)
        {
            double cruz = dA.X * dB.Y - dA.Y * dB.X;
            if (Math.Abs(cruz) < 1e-6) return null;
            double t = ((pB.X - pA.X) * dB.Y - (pB.Y - pA.Y) * dB.X) / cruz;
            return new XYZ(pA.X + dA.X * t, pA.Y + dA.Y * t, z);
        }

        private static Connector? ObterConectorProximo(Pipe pipe, XYZ alvo)
        {
            return pipe.ConnectorManager?.Connectors
                .Cast<Connector>()
                .OrderBy(c => c.Origin.DistanceTo(alvo))
                .FirstOrDefault();
        }
    }
}
