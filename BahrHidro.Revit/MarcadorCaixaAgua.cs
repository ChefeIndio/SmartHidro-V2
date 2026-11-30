using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Marcador visível (cruz em linhas de modelo, aparece em planta e em 3D) no ponto da caixa d'água definido pelo usuário.
    /// É provisório: removido a cada nova definição e ao gerar o traçado.
    /// </summary>
    internal static class MarcadorCaixaAgua
    {
        private const string Marca = "SmartHidro|MarcadorCaixa";

        public static int Remover(Document doc)
        {
            var ids = new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).WhereElementIsNotElementType()
                .Where(e => string.Equals(e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(), Marca, StringComparison.Ordinal))
                .Select(e => e.Id).ToList();
            if (ids.Count == 0) return 0;
            doc.Delete(ids);
            return ids.Count;
        }

        /// <summary>Cria a cruz (1,0 m por eixo) dentro de uma transação própria. Falha aqui nunca impede a definição do ponto.</summary>
        public static bool Criar(Document doc, XYZ centro)
        {
            try
            {
                using var tx = new Transaction(doc, "Smart Hidro - Marcador da caixa d'água");
                tx.Start();
                Remover(doc);
                double m = 0.5 / 0.3048; // meia haste: 0,5 m
                var horizontal = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, centro));
                var vertical = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisY, centro));
                var linhas = new List<ModelCurve>
                {
                    doc.Create.NewModelCurve(Line.CreateBound(centro - XYZ.BasisX * m, centro + XYZ.BasisX * m), horizontal),
                    doc.Create.NewModelCurve(Line.CreateBound(centro - XYZ.BasisY * m, centro + XYZ.BasisY * m), horizontal),
                    doc.Create.NewModelCurve(Line.CreateBound(centro - XYZ.BasisZ * m, centro + XYZ.BasisZ * m), vertical),
                };
                foreach (var l in linhas) l.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Marca);
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "Marcador da caixa d'água não criado");
                return false;
            }
        }
    }
}
