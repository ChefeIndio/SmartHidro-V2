using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Classification;
using BahrHidro.Core.Routing;
using BahrHidro.Revit.Services;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Liga o ResolvedorTemplate (Core, testado) ao documento: lê PipeTypes/PipingSystemTypes, decide, cria o sistema se faltar e
    /// prepara as Preferências de Roteamento do tipo escolhido. Deve rodar com o documento modificável (dentro da transação do traçado).
    /// </summary>
    internal static class ResolucaoTemplateRevit
    {
        public static DisciplinaHidraulica Disciplina(string? disciplineMode) => disciplineMode switch
        {
            "HotWater" => DisciplinaHidraulica.AguaQuente,
            "SanitarySewer" => DisciplinaHidraulica.Esgoto,
            "Ventilation" => DisciplinaHidraulica.Ventilacao,
            "StormDrainage" => DisciplinaHidraulica.Pluvial,
            _ => DisciplinaHidraulica.AguaFria
        };

        private static DisciplinaHidraulica Classe(MEPSystemClassification c) => c switch
        {
            MEPSystemClassification.DomesticColdWater => DisciplinaHidraulica.AguaFria,
            MEPSystemClassification.DomesticHotWater => DisciplinaHidraulica.AguaQuente,
            MEPSystemClassification.Sanitary => DisciplinaHidraulica.Esgoto,
            MEPSystemClassification.Vent => DisciplinaHidraulica.Ventilacao,
            MEPSystemClassification.Storm => DisciplinaHidraulica.Pluvial,
            _ => DisciplinaHidraulica.Indefinida
        };

        private static (MEPSystemClassification, string) ParaCriar(DisciplinaHidraulica d) => d switch
        {
            DisciplinaHidraulica.AguaQuente => (MEPSystemClassification.DomesticHotWater, "Água Quente - Smart Hidro"),
            DisciplinaHidraulica.Esgoto => (MEPSystemClassification.Sanitary, "Esgoto Sanitário - Smart Hidro"),
            DisciplinaHidraulica.Pluvial => (MEPSystemClassification.Storm, "Águas Pluviais - Smart Hidro"),
            DisciplinaHidraulica.Ventilacao => (MEPSystemClassification.Vent, "Ventilação Sanitária - Smart Hidro"),
            _ => (MEPSystemClassification.DomesticColdWater, "Água Fria - Smart Hidro")
        };

        public static (ElementId PipeTypeId, ElementId SystemTypeId) Resolver(Document doc, long pipeTypeId, long systemTypeId, DisciplinaHidraulica disciplina, List<string> logs, double diametroMm = 0)
        {
            bool aguaFria = disciplina == DisciplinaHidraulica.AguaFria;
            IEnumerable<PipeType> tiposTubo = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>();
            if (aguaFria)
            {
                // MODO EXCLUSIVO: Água Fria só aceita o PipeType oficial (Soldável) da biblioteca carregada.
                // Sem fallback para tubos genéricos (Default/Standard/Roscável): se não estiver no projeto, orienta carregar a biblioteca.
                var oficial = CarregadorBibliotecaFabricante.LocalizarPipeTypeOficial(doc, null);
                if (oficial == null) throw new InvalidOperationException(CarregadorBibliotecaFabricante.MensagemCarregarBiblioteca);
                tiposTubo = new[] { oficial };
                if (pipeTypeId != oficial.Id.Value) pipeTypeId = 0;
            }
            var tubos = tiposTubo.Select(t => new TipoTuboTemplate(t.Id.Value, t.Name, SeguroPronto(t))).ToList();
            var sistemas = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                .Select(s => new TipoSistemaTemplate(s.Id.Value, s.Name, Classe(s.SystemClassification))).ToList();

            var r = ResolvedorTemplate.Resolver(disciplina,
                pipeTypeId > 0 ? pipeTypeId : null, systemTypeId > 0 ? systemTypeId : null, tubos, sistemas);
            if (!r.Ok) throw new InvalidOperationException(r.Erro ?? "Template sem tipo de tubo.");

            foreach (var a in r.Avisos) { logs.Add("[Template] " + a); RelatorioOperacao.RegistrarAviso(a); }

            ElementId sistemaId;
            if (r.SistemaId != null) sistemaId = new ElementId(r.SistemaId.Value);
            else
            {
                var (cls, nome) = ParaCriar(disciplina);
                sistemaId = PipeNetworkHelper.GetOrCreateSystemTypeId(doc, cls, nome);
                if (sistemaId == ElementId.InvalidElementId)
                    throw new InvalidOperationException($"Não foi possível obter nem criar o sistema '{nome}' no template. Crie um Tipo de Sistema de Tubulação dessa classificação e tente de novo.");
            }

            var tuboId = new ElementId(r.TipoTuboId!.Value);
            // Valida (com a sonda do Revit) que joelho e tê entram neste diâmetro; duplica o Default e vincula peças quando preciso.
            if (diametroMm > 0 && doc.GetElement(tuboId) is PipeType pt)
            {
                var prep = PipeRoutingProfileService.GarantirConexoes(doc, pt, r.DuplicarBase && !aguaFria, sistemaId, diametroMm, logs);
                if (!prep.Ok) throw new InvalidOperationException(prep.Mensagem);
                if (!aguaFria && prep.Tipo != null && prep.Tipo.Id != tuboId)   // Água Fria: nunca troca o tipo oficial por um criado
                {
                    tuboId = prep.Tipo.Id;
                    RelatorioOperacao.RegistrarAviso($"Foi criado e usado o tipo de tubo '{prep.Tipo.Name}' (joelho e tê validados em Ø {diametroMm:F0} mm).");
                }
            }
            else if (r.PrepararTipoTubo && doc.GetElement(tuboId) is PipeType pt2)
                PipeRoutingProfileService.ConfigurarPreferenciasComSeguranca(doc, pt2);
            return (tuboId, sistemaId);
        }

        /// <summary>
        /// Modo exclusivo da Água Fria: devolve o PipeType oficial (pronto para rotear) da biblioteca carregada, ou null com a
        /// mensagem orientando clicar em "Carregar Biblioteca". Não aceita Default/Standard/Roscável.
        /// </summary>
        public static PipeType? ObterPipeTypeAguaFriaExclusivo(Document doc, out string? erro) =>
            CarregadorBibliotecaFabricante.ObterPipeTypeOficialPronto(doc, out erro);

        private static bool SeguroPronto(PipeType t)
        {
            try { return PipeRoutingProfileService.PipeTypeEstaPronto(t); } catch { return false; }
        }
    }
}
