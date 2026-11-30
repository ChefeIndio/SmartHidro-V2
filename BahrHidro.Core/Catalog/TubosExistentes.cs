using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Catalog
{
    /// <summary>Tipo de tubo (PipeType) lido do projeto aberto, sem tipos do Revit.</summary>
    public sealed record PipeTypeExistenteDto(long Id, string Nome, string Familia, string Descricao, bool Pronto);

    /// <summary>Linha para a interface: fabricante/material/sistema inferidos do nome e a situação de joelho/tê.</summary>
    public sealed record TuboExistenteUi(long Id, string Nome, string Fabricante, string Material, string Sistema, bool Pronto)
    {
        public string Situacao => Pronto ? "Pronto (joelho e tê)" : "Falta joelho/tê nas Preferências de Roteamento";
        public string Exibicao => $"{Nome}  —  {(Fabricante.Length > 0 ? Fabricante + " • " : "")}{(Pronto ? "pronto" : "incompleto")}";
    }

    /// <summary>
    /// Mapeia os PipeType já carregados no projeto para a interface. Lista TODOS os tipos válidos (Amanco, Tigre, nomes customizados),
    /// só omitindo o tipo "Default" quando existe outro; os prontos vêm primeiro e os de fabricante conhecido logo depois.
    /// </summary>
    public static class TubosExistentesMapper
    {
        private static readonly string[] Fabricantes = { "Amanco", "Tigre", "Krona", "Fortlev", "Astra", "Akros", "Wavin", "Aquatherm", "Tubos e Conexões" };

        public static IReadOnlyList<TuboExistenteUi> Mapear(IEnumerable<PipeTypeExistenteDto> origem)
        {
            ArgumentNullException.ThrowIfNull(origem);
            var validos = origem
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Nome))
                .GroupBy(p => p.Id).Select(g => g.First())
                .ToList();

            bool temOutroAlemDoDefault = validos.Any(p => !EhDefault(p.Nome));
            if (temOutroAlemDoDefault) validos = validos.Where(p => !EhDefault(p.Nome)).ToList();

            return validos
                .Select(p => new TuboExistenteUi(p.Id, p.Nome.Trim(), Fabricante(p), Material(p), Sistema(p), p.Pronto))
                .OrderByDescending(t => t.Pronto)
                .ThenByDescending(t => t.Fabricante.Length > 0)
                .ThenBy(t => t.Nome, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static bool EhDefault(string nome) => Normalizar(nome).Trim() == "default";

        private static string Texto(PipeTypeExistenteDto p) => Normalizar($"{p.Nome} {p.Familia} {p.Descricao}");

        public static string Fabricante(PipeTypeExistenteDto p)
        {
            string t = Texto(p);
            return Fabricantes.FirstOrDefault(f => t.Contains(Normalizar(f))) ?? "";
        }

        public static string Material(PipeTypeExistenteDto p)
        {
            string t = Texto(p);
            if (t.Contains("cpvc")) return "CPVC";
            if (t.Contains("ppr")) return "PPR";
            if (t.Contains("pex")) return "PEX";
            if (t.Contains("pvc")) return "PVC";
            if (t.Contains("cobre") || t.Contains("copper")) return "Cobre";
            if (t.Contains("galv") || t.Contains("aco") || t.Contains("steel")) return "Aço galvanizado";
            if (t.Contains("pead") || t.Contains("hdpe")) return "PEAD";
            return "";
        }

        public static string Sistema(PipeTypeExistenteDto p)
        {
            string t = Texto(p);
            if (t.Contains("esgoto") || t.Contains("sanit") || t.Contains("serie normal") || t.Contains("serie reforcada") || t.Contains("dwv")) return "Esgoto";
            if (t.Contains("pluvial") || t.Contains("storm")) return "Pluvial";
            if (t.Contains("quente") || t.Contains("cpvc") || t.Contains("ppr") || t.Contains("aquatherm") || t.Contains("hot")) return "Água Quente";
            if (t.Contains("fria") || t.Contains("sold") || t.Contains("pvc") || t.Contains("cold") || t.Contains("agua")) return "Água Fria";
            return "Indefinido";
        }

        private static string Normalizar(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString();
        }
    }
}
