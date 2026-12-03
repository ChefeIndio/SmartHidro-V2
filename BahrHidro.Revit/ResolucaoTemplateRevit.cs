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
            MEPSystemClassification.StormDrainage => DisciplinaHidraulica.Pluvial,
            _ => DisciplinaHidraulica.Indefinida
        };

        private static (MEPSystemClassification, string) ParaCriar(DisciplinaHidraulica d) => d switch
        {
            DisciplinaHidraulica.AguaQuente => (MEPSystemClassification.DomesticHotWater, "Água Quente - Smart Hidro"),
            DisciplinaHidraulica.Esgoto => (MEPSystemClassification.Sanitary, "Esgoto Sanitário - Smart Hidro"),
            DisciplinaHidraulica.Pluvial => (MEPSystemClassification.StormDrainage, "Águas Pluviais - Smart Hidro"),
            DisciplinaHidraulica.Ventilacao => (MEPSystemClassification.Vent, "Ventilação Sanitária - Smart Hidro"),
            _ => (MEPSystemClassification.DomesticColdWater, "Água Fria - Smart Hidro")
        };

        public static (ElementId PipeTypeId, ElementId SystemTypeId) Resolver(Document doc, long pipeTypeId, long systemTypeId, DisciplinaHidraulica disciplina, List<string> logs)
        {
            var tubos = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .Select(t => new TipoTuboTemplate(t.Id.Value, t.Name, SeguroPronto(t))).ToList();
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
            if (r.PrepararTipoTubo && doc.GetElement(tuboId) is PipeType pt)
            {
                PipeRoutingProfileService.ConfigurarPreferenciasComSeguranca(doc, pt);
                if (!SeguroPronto(pt))
                    RelatorioOperacao.RegistrarAviso($"O tipo de tubo '{pt.Name}' continua sem joelho/tê nas Preferências de Roteamento; as conexões podem sair sem peças.");
            }
            return (tuboId, sistemaId);
        }

        private static bool SeguroPronto(PipeType t)
        {
            try { return PipeRoutingProfileService.PipeTypeEstaPronto(t); } catch { return false; }
        }
    }
}
