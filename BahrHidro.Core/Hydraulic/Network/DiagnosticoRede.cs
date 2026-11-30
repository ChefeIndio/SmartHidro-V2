using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Network
{
    public enum SeveridadeDiagnostico { Critico = 0, Atencao = 1, Info = 2 }

    /// <summary>Uma não conformidade (ou folga apertada) com o alvo (trecho/ponto), o que está errado e o que fazer.</summary>
    public sealed record OcorrenciaDiagnostico(
        SeveridadeDiagnostico Severidade, string Codigo, string TipoAlvo, Guid? IdAlvo, string NomeAlvo, string Mensagem, string Sugestao);

    /// <summary>
    /// Diagnóstico normativo da rede dimensionada (estilo "ponto crítico"): velocidade, pressão dinâmica e estática, com sugestão.
    /// Ordenado do mais grave ao menos grave. A UI usa <see cref="OcorrenciaDiagnostico.NomeAlvo"/> ("Tubo NN") para localizar no Revit.
    /// </summary>
    public static class DiagnosticoRede
    {
        private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

        public static IReadOnlyList<OcorrenciaDiagnostico> Gerar(
            ProjetoRedeResultado projeto, CriteriosRedeAgua? criterios = null, double velocidadeConfortoMs = 2.0, double folgaPressaoMca = 0.5)
        {
            ArgumentNullException.ThrowIfNull(projeto);
            criterios ??= new CriteriosRedeAgua();
            var lista = new List<OcorrenciaDiagnostico>();

            foreach (var s in projeto.Calculo.Segments.Where(s => s.FlowLitersPerSecond > 0))
            {
                if (s.VelocityMetersPerSecond > criterios.VelocidadeMaximaMs + 1e-6)
                {
                    double dNec = Math.Sqrt(4.0 * (s.FlowLitersPerSecond / 1000.0) / (Math.PI * criterios.VelocidadeMaximaMs)) * 1000.0;
                    lista.Add(new(SeveridadeDiagnostico.Critico, "VEL-MAX", "Trecho", s.SegmentId, s.SegmentName,
                        $"Velocidade {s.VelocityMetersPerSecond.ToString("F2", Pt)} m/s acima de {criterios.VelocidadeMaximaMs.ToString("F1", Pt)} m/s (NBR 5626).",
                        $"Usar diâmetro interno ≥ {dNec.ToString("F1", Pt)} mm (próxima bitola comercial acima)."));
                }
                else if (s.VelocityMetersPerSecond > velocidadeConfortoMs + 1e-6)
                {
                    lista.Add(new(SeveridadeDiagnostico.Atencao, "VEL-RUIDO", "Trecho", s.SegmentId, s.SegmentName,
                        $"Velocidade {s.VelocityMetersPerSecond.ToString("F2", Pt)} m/s acima de {velocidadeConfortoMs.ToString("F1", Pt)} m/s (conforto acústico).",
                        "Avaliar uma bitola acima se o trecho passa por ambiente sensível a ruído."));
                }
            }

            foreach (var v in projeto.Verificacoes)
            {
                if (!v.AtendeDinamica)
                {
                    double falta = v.PressaoMinimaExigidaMca - v.PressaoDinamicaMca;
                    lista.Add(new(SeveridadeDiagnostico.Critico, "PRES-MIN", "Ponto", v.NodeId, v.NodeName,
                        $"Pressão dinâmica {v.PressaoDinamicaMca.ToString("F2", Pt)} m.c.a. abaixo do mínimo de {v.PressaoMinimaExigidaMca.ToString("F2", Pt)} m.c.a. (faltam {falta.ToString("F2", Pt)}).",
                        "Aumentar a bitola dos trechos de maior perda no caminho até o reservatório, elevar o reservatório ou prever pressurização."));
                }
                else if (v.PressaoDinamicaMca - v.PressaoMinimaExigidaMca < folgaPressaoMca)
                {
                    lista.Add(new(SeveridadeDiagnostico.Atencao, "PRES-FOLGA", "Ponto", v.NodeId, v.NodeName,
                        $"Pressão dinâmica {v.PressaoDinamicaMca.ToString("F2", Pt)} m.c.a. com folga menor que {folgaPressaoMca.ToString("F1", Pt)} m.c.a. sobre o mínimo ({v.PressaoMinimaExigidaMca.ToString("F2", Pt)}).",
                        "Ponto crítico da rede: qualquer ampliação ou perda extra o reprova."));
                }
                if (!v.AtendeEstatica)
                    lista.Add(new(SeveridadeDiagnostico.Critico, "PRES-EST", "Ponto", v.NodeId, v.NodeName,
                        $"Pressão estática {v.PressaoEstaticaMca.ToString("F1", Pt)} m.c.a. acima de {criterios.PressaoEstaticaMaximaMca.ToString("F0", Pt)} m.c.a. (NBR 5626).",
                        "Prever válvula redutora de pressão (VRP) ou dividir a rede em zonas de pressão."));
            }

            foreach (var a in projeto.AumentosPorPressao)
                lista.Add(new(SeveridadeDiagnostico.Info, "BITOLA-AUMENTADA", "Trecho", a.SegmentId, a.SegmentName,
                    $"Bitola aumentada de {a.DiametroAnteriorMm.ToString("F1", Pt)} para {a.DiametroNovoMm.ToString("F1", Pt)} mm: {a.Motivo}.", "Nenhuma ação; o ajuste já está no dimensionamento."));

            return lista.OrderBy(o => o.Severidade).ThenBy(o => o.Codigo, StringComparer.Ordinal).ThenBy(o => o.NomeAlvo, StringComparer.Ordinal).ToList();
        }

        public static string Formatar(OcorrenciaDiagnostico o)
            => $"[{(o.Severidade == SeveridadeDiagnostico.Critico ? "CRÍTICO" : o.Severidade == SeveridadeDiagnostico.Atencao ? "ATENÇÃO" : "INFO")}] {o.NomeAlvo}: {o.Mensagem} → {o.Sugestao}";
    }
}
