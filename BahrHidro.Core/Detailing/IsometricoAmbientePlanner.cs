using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Detailing
{
    /// <summary>Trecho de tubo para o isométrico (metros). A normal da parede hospedeira aponta da parede PARA o lado do tubo.</summary>
    public sealed record TrechoIso(long Id, Vetor3 A, Vetor3 B, string Sistema, double DiametroMm, double? ParedeNormalX = null, double? ParedeNormalY = null)
    {
        public double Comprimento => Math.Sqrt(Math.Pow(B.X - A.X, 2) + Math.Pow(B.Y - A.Y, 2) + Math.Pow(B.Z - A.Z, 2));
        public Vetor3 Centro => new((A.X + B.X) / 2, (A.Y + B.Y) / 2, (A.Z + B.Z) / 2);
    }

    /// <summary>Ambiente hidráulico (ex.: ambiente do Revit): caixa em planta e faixa de cotas, em metros.</summary>
    public sealed record AmbienteIso(string Nome, double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ);

    /// <summary>Grupo de trechos de um ambiente, com a caixa exata (já com a folga) para a SectionBox da vista 3D.</summary>
    public sealed record GrupoIso(string Nome, IReadOnlyList<TrechoIso> Trechos, Vetor3 Min, Vetor3 Max);

    public static class IsometricoAmbientePlanner
    {
        public const string NomeBarrilete = "Barrilete e Prumadas";

        /// <summary>Compatibilidade: callback registrado pelo BahrHidro.Revit para disparar a geração na API do Revit.</summary>
        public static Func<string>? GerarIsometricosPorAmbienteCallback { get; set; }

        /// <summary>
        /// Agrupa os trechos por ambiente (o menor ambiente que contém o centro do trecho). O que fica fora de qualquer ambiente
        /// (barrilete, prumadas, forro) forma o grupo "Barrilete e Prumadas". Cada grupo traz a caixa dos seus trechos com folga.
        /// </summary>
        public static IReadOnlyList<GrupoIso> Agrupar(IReadOnlyList<TrechoIso> trechos, IReadOnlyList<AmbienteIso> ambientes, double folgaM = 0.40)
        {
            ArgumentNullException.ThrowIfNull(trechos);
            ArgumentNullException.ThrowIfNull(ambientes);
            var porAmbiente = ambientes.ToDictionary(a => a, _ => new List<TrechoIso>());
            var barrilete = new List<TrechoIso>();

            foreach (var t in trechos)
            {
                var c = t.Centro;
                var dono = ambientes
                    .Where(a => c.X >= a.MinX && c.X <= a.MaxX && c.Y >= a.MinY && c.Y <= a.MaxY && c.Z >= a.MinZ && c.Z <= a.MaxZ)
                    .OrderBy(a => (a.MaxX - a.MinX) * (a.MaxY - a.MinY))
                    .FirstOrDefault();
                if (dono == null) barrilete.Add(t); else porAmbiente[dono].Add(t);
            }

            var grupos = new List<GrupoIso>();
            foreach (var a in ambientes)
                if (porAmbiente[a].Count > 0) grupos.Add(Montar(NomeUnico(grupos, a.Nome), porAmbiente[a], folgaM));
            if (barrilete.Count > 0) grupos.Add(Montar(NomeBarrilete, barrilete, folgaM));
            return grupos;
        }

        /// <summary>Caixa dos trechos acrescida da folga em todas as direções.</summary>
        public static GrupoIso Montar(string nome, IReadOnlyList<TrechoIso> trechos, double folgaM)
        {
            double minX = trechos.Min(t => Math.Min(t.A.X, t.B.X)), maxX = trechos.Max(t => Math.Max(t.A.X, t.B.X));
            double minY = trechos.Min(t => Math.Min(t.A.Y, t.B.Y)), maxY = trechos.Max(t => Math.Max(t.A.Y, t.B.Y));
            double minZ = trechos.Min(t => Math.Min(t.A.Z, t.B.Z)), maxZ = trechos.Max(t => Math.Max(t.A.Z, t.B.Z));
            return new GrupoIso(nome, trechos, new Vetor3(minX - folgaM, minY - folgaM, minZ - folgaM), new Vetor3(maxX + folgaM, maxY + folgaM, maxZ + folgaM));
        }

        /// <summary>Nome do ambiente do Revit para o nome da vista ("BANHEIRO SOCIAL 2" → "Banheiro Social").</summary>
        public static string NomeCanonico(string? nomeAmbiente)
        {
            string n = Normalizar(nomeAmbiente);
            if (n.Length == 0) return "Ambiente";
            if (n.Contains("suite")) return "Suíte";
            if (n.Contains("lavabo")) return "Lavabo";
            if (n.Contains("banheiro") || n.Contains("bwc") || n.Contains("wc") || n.Contains("sanitario")) return "Banheiro Social";
            if (n.Contains("cozinha") || n.Contains("copa") || n.Contains("gourmet")) return "Cozinha";
            if (n.Contains("servico") || n.Contains("lavanderia") || n.Contains("tanque")) return "Área de Serviço";
            if (n.Contains("barrilete") || n.Contains("reservat") || n.Contains("shaft")) return NomeBarrilete;
            return string.Join(' ', (nomeAmbiente ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
        }

        private static string NomeUnico(List<GrupoIso> existentes, string nome)
        {
            if (!existentes.Any(g => g.Nome == nome)) return nome;
            int i = 2;
            while (existentes.Any(g => g.Nome == $"{nome} {i}")) i++;
            return $"{nome} {i}";
        }

        private static string Normalizar(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            return new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        }
    }
}
