using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Confere o plano de traçado devolvido pela IA ANTES de qualquer tubo ser criado no Revit.
    /// A resposta da IA é texto livre: sem esta checagem, trechos tortos, curtos demais, com diâmetro inventado ou de esgoto
    /// (o caimento não é aplicado por esta rotina) iriam direto para o modelo.
    /// </summary>
    public static class ValidadorPlanoIa
    {
        public const double DiametroMinimoMm = 15.0;
        public const double DiametroMaximoMm = 200.0;
        /// <summary>Limite de sanidade para uma coordenada, em metros (evita metros × milímetros trocados).</summary>
        public const double CoordenadaMaximaM = 2000.0;
        /// <summary>Tolerância para considerar que um trecho segue um único eixo.</summary>
        public const double ToleranciaEixoM = 0.005;

        /// <summary>Lista de erros. Vazia = o plano pode ser executado.</summary>
        public static IReadOnlyList<string> Validar(AutoRoutingPlanJson? plano)
        {
            var erros = new List<string>();
            if (plano?.Segments == null || plano.Segments.Count == 0)
            {
                erros.Add("O plano não tem nenhum trecho.");
                return erros;
            }

            for (int s = 0; s < plano.Segments.Count; s++)
            {
                var seg = plano.Segments[s];
                string nome = $"Trecho {s + 1}";
                if (seg == null) { erros.Add($"{nome}: vazio."); continue; }

                string sistema = Normalizar(seg.SystemClassification);
                if (sistema.Contains("esgoto") || sistema.Contains("sanit"))
                    erros.Add($"{nome}: esgoto não é criado por esta rotina (o caimento não é aplicado). Use o traçado de esgoto NBR 8160.");
                else if (seg.SlopePercent > 0)
                    erros.Add($"{nome}: caimento de {seg.SlopePercent.ToString("0.##", CultureInfo.InvariantCulture)}% não é aplicado por esta rotina.");

                if (!double.IsFinite(seg.DiameterMm) || seg.DiameterMm < DiametroMinimoMm || seg.DiameterMm > DiametroMaximoMm)
                    erros.Add($"{nome}: diâmetro {seg.DiameterMm.ToString("0.##", CultureInfo.InvariantCulture)} mm fora da faixa {DiametroMinimoMm:0}–{DiametroMaximoMm:0} mm.");

                var pts = seg.WaypointsMeters;
                if (pts == null || pts.Count < 2) { erros.Add($"{nome}: precisa de ao menos 2 pontos."); continue; }

                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    if (p == null || !double.IsFinite(p.XMeters) || !double.IsFinite(p.YMeters) || !double.IsFinite(p.ZMeters)
                        || Math.Abs(p.XMeters) > CoordenadaMaximaM || Math.Abs(p.YMeters) > CoordenadaMaximaM || Math.Abs(p.ZMeters) > CoordenadaMaximaM)
                    {
                        erros.Add($"{nome}, ponto {i + 1}: coordenada inválida ou absurda.");
                        goto proximo;
                    }
                }

                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    double dx = Math.Abs(pts[i + 1].XMeters - pts[i].XMeters);
                    double dy = Math.Abs(pts[i + 1].YMeters - pts[i].YMeters);
                    double dz = Math.Abs(pts[i + 1].ZMeters - pts[i].ZMeters);
                    double comp = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    int eixos = (dx > ToleranciaEixoM ? 1 : 0) + (dy > ToleranciaEixoM ? 1 : 0) + (dz > ToleranciaEixoM ? 1 : 0);

                    if (comp < ComprimentoMinimoTrecho.MinimoM - 1e-9)
                        erros.Add($"{nome}, perna {i + 1}: {comp.ToString("0.000", CultureInfo.InvariantCulture)} m é menor que o mínimo de {ComprimentoMinimoTrecho.MinimoM.ToString("0.00", CultureInfo.InvariantCulture)} m (o Revit recusa).");
                    else if (eixos > 1)
                        erros.Add($"{nome}, perna {i + 1}: não é ortogonal (muda em mais de um eixo).");
                }
                proximo:;
            }
            return erros;
        }

        /// <summary>Perfil de roteamento (PipeRoutingProfileService) correspondente ao sistema do trecho.</summary>
        public static string PerfilDeTubo(string? classificacao)
        {
            string n = Normalizar(classificacao);
            if (n.Contains("quente") || n.Contains("hot")) return "AguaQuente";
            if (n.Contains("esgoto") || n.Contains("sanit") || n.Contains("ventil")) return "Esgoto";
            return "AguaFria";
        }

        private static string Normalizar(string? texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return "";
            var sb = new StringBuilder();
            foreach (char c in texto.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().ToLowerInvariant();
        }
    }
}
