using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.Core.Hydraulic.Network;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Identificador "Tubo NN" gravado na Marca (ALL_MODEL_MARK) do tubo. Sempre chamado dentro de uma transação aberta pelo chamador.
    /// </summary>
    internal static class NomeacaoTubosRevit
    {
        public static string? LerMarca(Element tubo) => tubo.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();

        public static bool GravarMarca(Element tubo, string nome)
        {
            var p = tubo.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
            if (p == null || p.IsReadOnly) return false;
            if (string.Equals(p.AsString(), nome, StringComparison.Ordinal)) return false;
            return p.Set(nome);
        }

        /// <summary>
        /// Tubos recém-criados pelo construtor: continuam a sequência do projeto (maior "Tubo NN" já existente + 1), na ordem de criação.
        /// Quem já tem marca no padrão é preservado. A leitura da rede (extrator) renormaliza a largura e a ordem topológica.
        /// </summary>
        public static int AtribuirSequencialAosNovos(Document doc, IEnumerable<Pipe> novos)
        {
            var lista = novos.Where(p => p != null && p.IsValidObject).ToList();
            if (lista.Count == 0) return 0;

            int maior = 0, existentes = 0;
            foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(Pipe)).WhereElementIsNotElementType())
            {
                existentes++;
                if (NomesTubo.EhPadrao(LerMarca(t), out int n) && n > maior) maior = n;
            }

            int total = Math.Max(existentes, maior + lista.Count);
            int proximo = maior + 1, gravados = 0;
            foreach (var p in lista)
            {
                if (NomesTubo.EhPadrao(LerMarca(p), out _)) continue;
                if (GravarMarca(p, NomesTubo.Formatar(proximo++, total))) gravados++;
            }
            return gravados;
        }

        public static int GravarNomes(Document doc, IReadOnlyDictionary<long, string> nomesPorTubo)
        {
            int n = 0;
            foreach (var (id, nome) in nomesPorTubo)
                if (doc.GetElement(new ElementId(id)) is Pipe tubo && GravarMarca(tubo, nome)) n++;
            return n;
        }
    }
}
