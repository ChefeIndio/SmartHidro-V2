using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace BahrHidro.Core.Routing
{
    public sealed record GrupoAparelhos(string Nome, IReadOnlyList<string> AparelhoIds);

    /// <summary>O que a IA pode decidir: nunca coordenadas, só ids de aparelho/parede e observações.</summary>
    public sealed record DecisoesAltoNivel(
        IReadOnlyList<GrupoAparelhos> Grupos,
        IReadOnlyDictionary<string, string> ParedePorAparelho,
        IReadOnlyList<string> Avisos)
    {
        public static DecisoesAltoNivel Vazia { get; } = new(Array.Empty<GrupoAparelhos>(), new Dictionary<string, string>(), Array.Empty<string>());
    }

    public static class InterpretadorDecisoes
    {
        public const string PromptDeSistema = """
Você é um projetista hidrossanitário sênior (ABNT NBR 5626 e NBR 8160). Você NÃO calcula geometria: o software traça tubos, cotas e conexões.
Sua única tarefa é decidir, a partir do resumo recebido, (1) qual parede hidráulica cada aparelho deve usar e (2) como agrupar aparelhos que dividem um ramal.
Responda EXCLUSIVAMENTE com um objeto JSON, sem texto e sem markdown, neste esquema:
{
  "grupos": [ { "nome": "Banheiro social", "aparelhoIds": ["1","2"] } ],
  "parede": { "1": "W3", "2": "W3" },
  "avisos": [ "observação curta para o projetista" ]
}
Regras: use SOMENTE ids de aparelho e de parede presentes no resumo; escolha, para cada aparelho, uma das paredes candidatas listadas; prefira a parede hidráulica comum do ambiente (a mesma para aparelhos vizinhos); NUNCA inclua coordenadas, cotas, diâmetros ou listas de pontos.
""";

        /// <summary>Resumo textual sem coordenadas: aparelhos com paredes candidatas (id, distância).</summary>
        public static string ResumoParaIa(CenaHidraulica cena)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("Aparelhos (id | nome | categoria | paredes candidatas id:distância em m):");
            foreach (var a in cena.Aparelhos)
            {
                var cand = cena.Paredes
                    .Select(w => (w.Id, D: DistanciaAoSegmento(a.X, a.Y, w)))
                    .Where(x => x.D <= 1.5).OrderBy(x => x.D).Take(4)
                    .Select(x => x.Id + ":" + x.D.ToString("F2", c));
                sb.AppendLine($"{a.Id} | {a.Nome} | {a.Categoria} | {string.Join(", ", cand)}");
            }
            sb.AppendLine("Paredes (id | comprimento em m):");
            foreach (var w in cena.Paredes)
                sb.AppendLine($"{w.Id} | {Math.Sqrt(Math.Pow(w.X2 - w.X1, 2) + Math.Pow(w.Y2 - w.Y1, 2)).ToString("F2", c)}");
            return sb.ToString();
        }

        /// <summary>Valida o JSON da IA: rejeita qualquer coordenada e descarta ids desconhecidos (com aviso).</summary>
        public static DecisoesAltoNivel Interpretar(string json, CenaHidraulica cena)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (JsonException ex) { throw new InvalidOperationException("Resposta da IA não é um JSON válido: " + ex.Message); }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Resposta da IA deve ser um objeto JSON.");
                string? proibida = ProcurarCampoGeometrico(doc.RootElement);
                if (proibida != null)
                    throw new InvalidOperationException($"A resposta da IA contém geometria ('{proibida}'). A IA só pode decidir ids de aparelho/parede; a geometria é calculada pelo Smart Hidro.");

                var aparelhos = cena.Aparelhos.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
                var paredes = cena.Paredes.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
                var avisos = new List<string>();
                var grupos = new List<GrupoAparelhos>();
                var mapa = new Dictionary<string, string>(StringComparer.Ordinal);
                var r = doc.RootElement;

                if (r.TryGetProperty("grupos", out var g) && g.ValueKind == JsonValueKind.Array)
                    foreach (var item in g.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        string nome = item.TryGetProperty("nome", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        var ids = new List<string>();
                        if (item.TryGetProperty("aparelhoIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                            foreach (var e in arr.EnumerateArray())
                            {
                                string id = e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString();
                                if (aparelhos.Contains(id)) ids.Add(id); else avisos.Add($"IA citou aparelho inexistente '{id}' (ignorado).");
                            }
                        if (ids.Count > 0) grupos.Add(new GrupoAparelhos(nome, ids));
                    }

                if (r.TryGetProperty("parede", out var pw) && pw.ValueKind == JsonValueKind.Object)
                    foreach (var kv in pw.EnumerateObject())
                    {
                        string w = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() ?? "" : "";
                        if (!aparelhos.Contains(kv.Name)) { avisos.Add($"IA citou aparelho inexistente '{kv.Name}' (ignorado)."); continue; }
                        if (!paredes.Contains(w)) { avisos.Add($"IA escolheu parede inexistente '{w}' para o aparelho '{kv.Name}' (ignorado)."); continue; }
                        mapa[kv.Name] = w;
                    }

                if (r.TryGetProperty("avisos", out var av) && av.ValueKind == JsonValueKind.Array)
                    foreach (var e in av.EnumerateArray()) if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())) avisos.Add("IA: " + e.GetString());

                return new DecisoesAltoNivel(grupos, mapa, avisos);
            }
        }

        private static readonly string[] CamposGeometricos =
            { "x", "y", "z", "xmeters", "ymeters", "zmeters", "waypoints", "waypointsmeters", "coordinates", "coordenadas", "points", "pontos", "segments", "diametermm", "slopepercent" };

        private static string? ProcurarCampoGeometrico(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject())
                {
                    if (CamposGeometricos.Contains(p.Name.ToLowerInvariant())) return p.Name;
                    var r = ProcurarCampoGeometrico(p.Value); if (r != null) return r;
                }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var i in e.EnumerateArray()) { var r = ProcurarCampoGeometrico(i); if (r != null) return r; }
            return null;
        }

        private static double DistanciaAoSegmento(double x, double y, ParedeCena w)
        {
            double dx = w.X2 - w.X1, dy = w.Y2 - w.Y1, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((x - w.X1) * dx + (y - w.Y1) * dy) / l2, 0, 1);
            return Math.Sqrt(Math.Pow(x - (w.X1 + t * dx), 2) + Math.Pow(y - (w.Y1 + t * dy), 2));
        }
    }
}
