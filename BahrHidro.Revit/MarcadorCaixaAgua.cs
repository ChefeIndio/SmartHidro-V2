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

        private const string MarcaCaixa = "SmartHidro|CaixaAgua";

        /// <summary>Remove a caixa d'água 3D (DirectShape) criada antes por este plugin.</summary>
        public static int RemoverCaixa(Document doc)
        {
            var ids = new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).WhereElementIsNotElementType()
                .Where(e => string.Equals(e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(), MarcaCaixa, StringComparison.Ordinal))
                .Select(e => e.Id).ToList();
            if (ids.Count == 0) return 0;
            doc.Delete(ids);
            return ids.Count;
        }

        /// <summary>
        /// Cria a caixa d'água como bloco 3D permanente (DirectShape em Modelos Genéricos, 0,80 x 0,80 m), com a saída no ponto escolhido:
        /// a base fica 0,15 m abaixo da saída e o topo 0,85 m acima, de modo que o barrilete e o suspiro nascem dentro dela.
        /// Deve ser chamada DENTRO de uma transação aberta. Substitui a caixa anterior. Devolve o elemento ou null (falha não impede o traçado).
        /// </summary>
        public static Element? CriarCaixaNaTransacao(Document doc, XYZ saida)
        {
            try
            {
                RemoverCaixa(doc);
                double m = 0.3048, meia = 0.40 / m, baixo = 0.15 / m, alto = 0.85 / m;
                var z0 = saida.Z - baixo;
                var perfil = new CurveLoop();
                var a = new XYZ(saida.X - meia, saida.Y - meia, z0); var b = new XYZ(saida.X + meia, saida.Y - meia, z0);
                var c = new XYZ(saida.X + meia, saida.Y + meia, z0); var d = new XYZ(saida.X - meia, saida.Y + meia, z0);
                perfil.Append(Line.CreateBound(a, b)); perfil.Append(Line.CreateBound(b, c)); perfil.Append(Line.CreateBound(c, d)); perfil.Append(Line.CreateBound(d, a));
                var solido = GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { perfil }, XYZ.BasisZ, baixo + alto);
                var ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
                ds.SetShape(new List<GeometryObject> { solido });
                ds.Name = "Caixa d'água (Smart Hidro)";
                ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(MarcaCaixa);
                return ds;
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "Caixa d'água 3D não criada");
                return null;
            }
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
                tx.ConfirmarOuFalhar();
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
