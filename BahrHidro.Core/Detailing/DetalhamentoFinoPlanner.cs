using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Detailing
{
    public sealed class DetalhamentoFinoOpcoes
    {
        public bool ReorganizarTagsSemSobreposicao { get; set; } = true;
        public bool AplicarPadraoGraficoABNT { get; set; } = true;
        public bool GerarElevacoesParedes120 { get; set; } = true;
        public bool InserirNotasTecnicasEBOM { get; set; } = true;
    }

    public sealed class TagBox2D
    {
        public long ElementIdValue { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }

        public double Width => Math.Max(0.15, MaxX - MinX);
        public double Height => Math.Max(0.08, MaxY - MinY);

        /// <summary>O retângulo (já deslocado) toca o segmento 2D? Liang–Barsky, com folga em volta do retângulo.</summary>
        public bool IntersectsSegmento(Segmento2D seg, double margin = 0.02)
        {
            double x0 = MinX + OffsetX - margin, x1 = MaxX + OffsetX + margin, y0 = MinY + OffsetY - margin, y1 = MaxY + OffsetY + margin;
            double dx = seg.X2 - seg.X1, dy = seg.Y2 - seg.Y1, t0 = 0, t1 = 1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { seg.X1 - x0, x1 - seg.X1, seg.Y1 - y0, y1 - seg.Y1 };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12) { if (q[i] < 0) return false; continue; }
                double t = q[i] / p[i];
                if (p[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
                else { if (t < t0) return false; if (t < t1) t1 = t; }
            }
            return true;
        }

        public bool Intersects(TagBox2D other, double margin = 0.04)
        {
            return !(MaxX + OffsetX + margin < other.MinX + other.OffsetX ||
                     MinX + OffsetX - margin > other.MaxX + other.OffsetX ||
                     MaxY + OffsetY + margin < other.MinY + other.OffsetY ||
                     MinY + OffsetY - margin > other.MaxY + other.OffsetY);
        }
    }

    /// <summary>Segmento de tubo projetado na vista (mesma unidade das caixas de etiqueta): obstáculo para as etiquetas.</summary>
    public readonly record struct Segmento2D(double X1, double Y1, double X2, double Y2);

    public readonly struct SistemaCorABNT
    {
        public string Sigla { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public int LineWeight { get; }

        public SistemaCorABNT(string sigla, byte r, byte g, byte b, int lineWeight)
        {
            Sigla = sigla;
            R = r;
            G = g;
            B = b;
            LineWeight = lineWeight;
        }
    }

    public static class DetalhamentoFinoPlanner
    {
        // Callback registrado pelo BahrHidro.Revit para executar na API do Revit 2026
        public static Func<DetalhamentoFinoOpcoes, string>? ExecutarDetalhamentoFinoCallback { get; set; }

        public static SistemaCorABNT ObterCorSistemaABNT(string? nomeSistemaOuClassificacao)
        {
            // Classificação por palavras inteiras (antes: Contains("es") transformava
            // "Domestic Cold Water" e "Água Fria Residencial" em esgoto).
            if (EhDescargaExclusiva(nomeSistemaOuClassificacao)) return CorDescargaExclusiva;
            return ObterCorSistemaABNT(SistemaHidraulicoClassifier.ClassificarPorNome(nomeSistemaOuClassificacao));
        }

        /// <summary>Cor normativa da coluna exclusiva da válvula de descarga (NBR 5626): azul-marinho, distinta da água fria.</summary>
        public static readonly SistemaCorABNT CorDescargaExclusiva = new("DE", 0, 51, 153, 6);

        public static bool EhDescargaExclusiva(string? nome) =>
            !string.IsNullOrWhiteSpace(nome) &&
            (nome.Contains("descarga", StringComparison.OrdinalIgnoreCase) || nome.Contains("flush", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Sobrecarga preferencial: a camada Revit resolve a disciplina pela
        /// MEPSystemClassification e só usa o nome como fallback.
        /// Disciplina indefinida recebe a cor de Água Fria (comportamento anterior).
        /// </summary>
        public static SistemaCorABNT ObterCorSistemaABNT(DisciplinaHidraulica disciplina) => disciplina switch
        {
            DisciplinaHidraulica.AguaQuente => new SistemaCorABNT("AQ", 220, 20, 20, 5),   // vermelho (antes 217/56/30, laranja-avermelhado)
            DisciplinaHidraulica.Ventilacao => new SistemaCorABNT("VE", 0, 153, 102, 4),
            DisciplinaHidraulica.Esgoto => new SistemaCorABNT("ES", 139, 90, 43, 6),
            DisciplinaHidraulica.Pluvial => new SistemaCorABNT("AP", 0, 153, 204, 5),
            _ => new SistemaCorABNT("AF", 0, 112, 192, 5)
        };

        /// <summary>
        /// Resolve colisões 2D entre etiquetas testando deslocamentos em espiral/quadrantes (em pés do Revit).
        /// </summary>
        public static int ResolverColisoes(IList<TagBox2D> caixas) => ResolverColisoes(caixas, Array.Empty<Segmento2D>());

        /// <summary>
        /// Igual à anterior, mas a etiqueta também sai de cima dos tubos: cada deslocamento candidato é recusado se o retângulo
        /// tocar outra etiqueta já colocada ou qualquer segmento de tubo da vista.
        /// </summary>
        public static int ResolverColisoes(IList<TagBox2D> caixas, IReadOnlyList<Segmento2D> tubos)
        {
            tubos ??= Array.Empty<Segmento2D>();
            int movidas = 0;
            var colocadas = new List<TagBox2D>();

            // Ordena da esquerda para direita, de cima para baixo para estabilizar o layout
            var ordenadas = caixas
                .OrderByDescending(c => c.MaxY)
                .ThenBy(c => c.MinX)
                .ToList();

            (double dx, double dy)[] direcoes =
            {
                ( 1.0,  1.0),
                ( 1.0, -1.0),
                (-1.0,  1.0),
                (-1.0, -1.0),
                ( 0.0,  1.2),
                ( 0.0, -1.2),
                ( 1.4,  0.0),
                (-1.4,  0.0)
            };

            foreach (var atual in ordenadas)
            {
                bool colideInicial = colocadas.Any(c => atual.Intersects(c)) || tubos.Any(t => atual.IntersectsSegmento(t));
                if (!colideInicial)
                {
                    colocadas.Add(atual);
                    continue;
                }

                bool encontrou = false;
                double stepX = Math.Max(0.45, atual.Width * 0.85);
                double stepY = Math.Max(0.30, atual.Height * 1.15);

                for (int anel = 1; anel <= 8 && !encontrou; anel++)
                {
                    foreach (var (dx, dy) in direcoes)
                    {
                        atual.OffsetX = dx * stepX * anel;
                        atual.OffsetY = dy * stepY * anel;

                        if (!colocadas.Any(c => atual.Intersects(c)) && !tubos.Any(t => atual.IntersectsSegmento(t)))
                        {
                            encontrou = true;
                            movidas++;
                            break;
                        }
                    }
                }

                if (!encontrou)
                {
                    atual.OffsetY = stepY * (colocadas.Count % 6 + 1);
                    movidas++;
                }

                colocadas.Add(atual);
            }

            return movidas;
        }

        public static string GerarTextoNotasExecutivasABNT(
            IDictionary<string, double> metragemPorBitola,
            IDictionary<string, int> contagemConexoes)
        {
            var sb = new StringBuilder();
            sb.AppendLine("NOTAS TÉCNICAS EXECUTIVAS — INSTALAÇÕES HIDROSSANITÁRIAS (SMART HIDRO BIM)");
            sb.AppendLine("1. Normas aplicáveis: ABNT NBR 5626 (Água Fria/Quente), NBR 8160 (Esgoto) e NBR 10844 (Pluvial).");
            sb.AppendLine("2. Declividades mínimas de esgoto: DN <= 75 mm usar i = 2,0%; DN >= 100 mm usar i = 1,0%.");
            sb.AppendLine("3. Pontos hidráulicos padrão (eixo acabado): Lavatório H=0,60m | Bacia c/ caixa H=0,20m | Chuveiro H=2,10m | Reg. Gaveta H=1,80m.");
            sb.AppendLine("4. Realizar ensaio de estanqueidade antes do fechamento das paredes/shafts (mín. 1,5x pressão de serviço).");
            sb.AppendLine();
            sb.AppendLine("RESUMO QUANTITATIVO DO MODELO 3D:");

            if (metragemPorBitola.Count > 0)
            {
                var tubosTxt = metragemPorBitola
                    .OrderBy(k => k.Key)
                    .Select(k => $"{k.Key}: {k.Value:0.0} m");
                sb.AppendLine("• Tubulações: " + string.Join(" | ", tubosTxt));
            }
            else
            {
                sb.AppendLine("• Tubulações: Nenhuma tubulação modelada na vista.");
            }

            if (contagemConexoes.Count > 0)
            {
                var conTxt = contagemConexoes
                    .OrderByDescending(k => k.Value)
                    .Take(8)
                    .Select(k => $"{k.Key}: {k.Value} un");
                sb.AppendLine("• Conexões: " + string.Join(" | ", conTxt));
            }

            return sb.ToString();
        }
    }
}
