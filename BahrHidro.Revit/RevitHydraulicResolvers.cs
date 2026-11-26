using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Classification;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Resolve o pavimento (Level) ao qual um elemento pertence.
    ///
    /// Auditoria C4/C5: o código anterior usava doc.ActiveView.GenLevel — que é NULL em vistas 3D,
    /// cortes e elevações — e caía no nível mais baixo do projeto. Em edifícios de vários pavimentos,
    /// aparelhos do 3º andar recebiam tubos no térreo. Aqui o nível vem SEMPRE do próprio elemento.
    /// </summary>
    public static class RevitLevelResolver
    {
        private static readonly BuiltInParameter[] ParametrosDeNivel =
        {
            BuiltInParameter.FAMILY_LEVEL_PARAM,
            BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
            BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM,
            BuiltInParameter.SCHEDULE_LEVEL_PARAM,
            BuiltInParameter.RBS_START_LEVEL_PARAM
        };

        /// <summary>
        /// Nível do elemento no documento ao qual ele pertence (hospedeiro ou vínculo).
        /// Ordem: LevelId → parâmetros de nível → hospedeiro Level → nível imediatamente abaixo do ponto.
        /// </summary>
        public static Level? ResolverNivel(Element element, XYZ? pontoNoDocumentoDoElemento = null)
        {
            if (element == null) return null;
            Document doc = element.Document;

            if (element.LevelId != ElementId.InvalidElementId && doc.GetElement(element.LevelId) is Level lvlDireto)
                return lvlDireto;

            foreach (var bip in ParametrosDeNivel)
            {
                Parameter? p = element.get_Parameter(bip);
                if (p != null && p.StorageType == StorageType.ElementId &&
                    doc.GetElement(p.AsElementId()) is Level lvlParam)
                    return lvlParam;
            }

            if (element is FamilyInstance fi && fi.Host is Level lvlHost)
                return lvlHost;

            if (element is MEPCurve curve && curve.ReferenceLevel is Level lvlCurva)
                return lvlCurva;

            XYZ? ponto = pontoNoDocumentoDoElemento ?? ObterPontoReferencia(element);
            return ponto == null ? null : NivelImediatamenteAbaixo(doc, ponto.Z);
        }

        /// <summary>
        /// Maior nível cuja cota é menor ou igual a Z (+ tolerância de 0,30 m para pisos elevados);
        /// se Z estiver abaixo de todos, retorna o nível mais baixo.
        /// </summary>
        public static Level? NivelImediatamenteAbaixo(Document doc, double zPes)
        {
            const double toleranciaPes = 0.30 / 0.3048;
            var niveis = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();
            if (niveis.Count == 0) return null;

            return niveis.LastOrDefault(l => l.Elevation <= zPes + toleranciaPes) ?? niveis[0];
        }

        /// <summary>
        /// Cota do piso do elemento já no sistema de coordenadas do HOSPEDEIRO (pés).
        /// Para elementos de vínculo, aplica a transformação do vínculo ao ponto (X, Y, cota do nível).
        /// </summary>
        public static double? CotaDoPisoNoHospedeiro(Element element, Transform transformParaHospedeiro, XYZ? pontoLocal = null)
        {
            XYZ? referencia = pontoLocal ?? ObterPontoReferencia(element);
            Level? nivel = ResolverNivel(element, referencia);
            if (nivel == null) return null;

            XYZ basePiso = new XYZ(referencia?.X ?? 0.0, referencia?.Y ?? 0.0, nivel.Elevation);
            return transformParaHospedeiro.OfPoint(basePiso).Z;
        }

        /// <summary>
        /// Nível do HOSPEDEIRO correspondente a uma cota global (para criar tubos no documento ativo).
        /// </summary>
        public static Level? NivelDoHospedeiroParaCota(Document hostDoc, double zGlobalPes)
            => NivelImediatamenteAbaixo(hostDoc, zGlobalPes);

        public static XYZ? ObterPontoReferencia(Element element)
        {
            switch (element.Location)
            {
                case LocationPoint lp:
                    return lp.Point;
                case LocationCurve lc:
                    return lc.Curve.Evaluate(0.5, true);
            }

            BoundingBoxXYZ? bb = element.get_BoundingBox(null);
            return bb == null ? null : new XYZ((bb.Min.X + bb.Max.X) * 0.5, (bb.Min.Y + bb.Max.Y) * 0.5, bb.Min.Z);
        }
    }

    /// <summary>
    /// Resolve a disciplina hidrossanitária de um elemento priorizando a classificação MEP
    /// do Revit (inequívoca). O nome do sistema só é usado como fallback, e mesmo assim
    /// por palavras inteiras (ver SistemaHidraulicoClassifier) — auditoria C8.
    /// </summary>
    public static class RevitSystemResolver
    {
        public static DisciplinaHidraulica DeClassificacao(MEPSystemClassification c) => c switch
        {
            MEPSystemClassification.DomesticColdWater => DisciplinaHidraulica.AguaFria,
            MEPSystemClassification.DomesticHotWater => DisciplinaHidraulica.AguaQuente,
            MEPSystemClassification.Recirculation => DisciplinaHidraulica.AguaQuente,
            MEPSystemClassification.Sanitary => DisciplinaHidraulica.Esgoto,
            MEPSystemClassification.Vent => DisciplinaHidraulica.Ventilacao,
            MEPSystemClassification.Storm => DisciplinaHidraulica.Pluvial,
            _ => DisciplinaHidraulica.Indefinida
        };

        public static DisciplinaHidraulica DePipeSystemType(PipeSystemType t) => t switch
        {
            PipeSystemType.DomesticColdWater => DisciplinaHidraulica.AguaFria,
            PipeSystemType.DomesticHotWater => DisciplinaHidraulica.AguaQuente,
            PipeSystemType.Sanitary => DisciplinaHidraulica.Esgoto,
            PipeSystemType.Vent => DisciplinaHidraulica.Ventilacao,
            _ => DisciplinaHidraulica.Indefinida
        };

        /// <summary>
        /// Disciplina do elemento. Retorna Indefinida quando nem a classificação MEP nem o nome
        /// permitem decidir — o chamador escolhe o tratamento (antes, tudo virava Água Fria).
        /// </summary>
        public static DisciplinaHidraulica Resolver(Element element)
        {
            if (element == null) return DisciplinaHidraulica.Indefinida;
            Document doc = element.Document;
            var nomes = new List<string?>();

            // 1. Tipo de sistema de tubulação (tubos e, em muitos casos, conexões)
            Parameter? pSys = element.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
            if (pSys != null && pSys.StorageType == StorageType.ElementId &&
                doc.GetElement(pSys.AsElementId()) is PipingSystemType pst)
            {
                var d = DeClassificacao(pst.SystemClassification);
                if (d != DisciplinaHidraulica.Indefinida) return d;
                nomes.Add(pst.Name);
            }

            // 2. Conectores (conexões, acessórios e aparelhos)
            ConnectorSet? conectores = element switch
            {
                MEPCurve mc => mc.ConnectorManager?.Connectors,
                FamilyInstance fi => fi.MEPModel?.ConnectorManager?.Connectors,
                _ => null
            };
            if (conectores != null)
            {
                foreach (Connector c in conectores)
                {
                    if (c.Domain != Domain.DomainPiping) continue;
                    try
                    {
                        if (c.MEPSystem != null && doc.GetElement(c.MEPSystem.GetTypeId()) is PipingSystemType tipoSistema)
                        {
                            var d = DeClassificacao(tipoSistema.SystemClassification);
                            if (d != DisciplinaHidraulica.Indefinida) return d;
                            nomes.Add(tipoSistema.Name);
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { /* conector sem sistema */ }

                    try
                    {
                        var dc = DePipeSystemType(c.PipeSystemType);
                        if (dc != DisciplinaHidraulica.Indefinida) return dc;
                    }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { /* conector sem tipo de sistema */ }
                }
            }

            // 3. Fallback por nome (palavras inteiras)
            nomes.Add(pSys?.AsValueString());
            nomes.Add(element.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString());
            nomes.Add(element.get_Parameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString());
            return SistemaHidraulicoClassifier.ClassificarPorNome(nomes.ToArray());
        }
    }
}
