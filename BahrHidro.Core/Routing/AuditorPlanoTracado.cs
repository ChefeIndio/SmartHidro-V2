using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    public enum TipoFalhaPlano { PontaSolta, ExcessoDePontas, TeSemCorrida, TeNaoPrevisto, TeSemTresPontas, Sobreposicao, Cruzamento, TrechoCurto, ForaDoAmbiente, AreaNaoHidraulica }

    /// <summary>Defeito topológico do plano, com o ponto e os trechos envolvidos.</summary>
    public sealed record FalhaPlano(TipoFalhaPlano Tipo, Ponto3 Ponto, string Mensagem);

    /// <summary>
    /// Auditoria TOPOLÓGICA do plano antes de ir para o Revit (o que o modelo 3D vai precisar montar):
    ///  • nenhuma ponta de tubo solta, exceto conector de aparelho, saída da caixa d'água e suspiro;
    ///  • em cada ponto se encontram no máximo 3 pontas; 3 pontas = tê previsto, com duas delas alinhadas (corrida reta);
    ///  • nenhum tubo volta sobre outro (sobreposição colinear);
    ///  • nenhum pedaço entre duas conexões menor que o mínimo montável.
    /// Usado nos testes como oráculo e no Revit para avisar antes de criar os tubos.
    /// </summary>
    public static class AuditorPlanoTracado
    {
        private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
        private const double Tol = 1e-4;

        private sealed record Ponta(SegmentoTracado S, int Indice, Ponto3 P, double Dx, double Dy, double Dz);

        /// <param name="ambientes">Rooms da cena (opcional). Com eles, trecho que passa por área externa ou fora de todo ambiente interno vira <see cref="TipoFalhaPlano.ForaDoAmbiente"/>.</param>
        /// <param name="toleranciaAmbienteM">Folga da borda do ambiente: tubo embutido corre no eixo da parede, a meia espessura da face.</param>
        public static IReadOnlyList<FalhaPlano> Auditar(PlanoDeTracado plano, double trechoMinimoM = ComprimentoMinimoTrecho.MinimoM,
            IReadOnlyList<AmbienteCena>? ambientes = null, double toleranciaAmbienteM = 0.25)
        {
            ArgumentNullException.ThrowIfNull(plano);
            var falhas = new List<FalhaPlano>();
            var segs = plano.Segmentos.Where(s => s.Pontos.Count >= 2 && !EhVentilacao(s)).ToList();

            // pontas de cada trecho (com o sentido do tubo saindo do ponto)
            var pontas = new List<Ponta>();
            foreach (var s in segs)
            {
                pontas.Add(NovaPonta(s, 0, s.Pontos[0], s.Pontos[1]));
                pontas.Add(NovaPonta(s, s.Pontos.Count - 1, s.Pontos[^1], s.Pontos[^2]));
            }

            // agrupa as pontas por posição
            var grupos = new List<List<Ponta>>();
            foreach (var p in pontas)
            {
                var g = grupos.FirstOrDefault(x => Dist(x[0].P, p.P) < Tol);
                if (g != null) g.Add(p); else grupos.Add(new List<Ponta> { p });
            }

            var tes = plano.PontosDeTe.ToList();
            foreach (var g in grupos)
            {
                var pt = g[0].P;
                // ponta que encosta no MEIO de outro trecho (sem ser vértice dele) conta como uma ligação em tê
                var meios = segs.Where(s => g.All(x => !ReferenceEquals(x.S, s)) && TocaInterior(s, pt)).ToList();
                int n = g.Count + meios.Count * 2;

                if (n == 1)
                {
                    var unica = g[0];
                    if (PontaLivreAceita(unica)) continue;
                    falhas.Add(new(TipoFalhaPlano.PontaSolta, pt, $"'{unica.S.Rotulo}' termina em {Fmt(pt)} sem ligar em nada."));
                    continue;
                }
                if (n > 3)
                {
                    falhas.Add(new(TipoFalhaPlano.ExcessoDePontas, pt,
                        $"{n} pontas de tubo no mesmo ponto {Fmt(pt)} ({string.Join(", ", g.Select(x => x.S.Rotulo).Concat(meios.Select(m => m.Rotulo)).Distinct())}): só cabe tê (3)."));
                    continue;
                }
                if (n == 3)
                {
                    bool previsto = tes.Any(t => Dist(t, pt) < 1e-3);
                    if (!previsto && meios.Count == 0)
                        falhas.Add(new(TipoFalhaPlano.TeNaoPrevisto, pt, $"3 tubos se encontram em {Fmt(pt)} mas não há tê previsto ({string.Join(", ", g.Select(x => x.S.Rotulo))})."));
                    var dirs = g.Select(x => (x.Dx, x.Dy, x.Dz)).ToList();
                    foreach (var m in meios) { var (a, b) = DirecoesInterior(m, pt); dirs.Add(a); dirs.Add(b); }
                    bool corrida = false;
                    for (int i = 0; i < dirs.Count && !corrida; i++)
                        for (int j = i + 1; j < dirs.Count && !corrida; j++)
                            corrida = dirs[i].Item1 * dirs[j].Item1 + dirs[i].Item2 * dirs[j].Item2 + dirs[i].Item3 * dirs[j].Item3 < -0.999;
                    if (!corrida)
                        falhas.Add(new(TipoFalhaPlano.TeSemCorrida, pt, $"Tê em {Fmt(pt)} sem duas pontas alinhadas: o Revit não monta."));
                }
            }

            foreach (var t in tes)
            {
                int n = pontas.Count(p => Dist(p.P, t) < 1e-3) + segs.Count(s => TocaInterior(s, t)) * 2;
                if (n != 3) falhas.Add(new(TipoFalhaPlano.TeSemTresPontas, t, $"Tê previsto em {Fmt(t)} com {n} ponta(s) de tubo em vez de 3."));
            }

            foreach (var c in VerificadorColisoes.Verificar(segs).Where(c => c.Tipo == TipoConflito.Sobreposicao))
                falhas.Add(new(TipoFalhaPlano.Sobreposicao, c.Ponto, $"'{c.RotuloA}' e '{c.RotuloB}' sobrepostos."));

            // tubos que se cruzam ou se tocam fora de uma conexão (pontas de trecho): interpenetração física
            var pecas = new List<(SegmentoTracado S, int I, Ponto3 A, Ponto3 B, double R)>();
            foreach (var s in segs)
                for (int i = 1; i < s.Pontos.Count; i++) pecas.Add((s, i, s.Pontos[i - 1], s.Pontos[i], s.DiametroMm / 2000.0));
            var extremos = segs.SelectMany(s => new[] { s.Pontos[0], s.Pontos[^1] }).ToList();
            var cruzados = new HashSet<(string, string)>();
            for (int i = 0; i < pecas.Count; i++)
                for (int j = i + 1; j < pecas.Count; j++)
                {
                    var a = pecas[i]; var b = pecas[j];
                    if (ReferenceEquals(a.S, b.S) && Math.Abs(a.I - b.I) <= 1) continue;
                    double d = VerificadorColisoes.DistanciaSegmentos(a.A, a.B, b.A, b.B, out var pc);
                    if (d - a.R - b.R >= 0.0) continue;
                    // encosto legítimo: as peças se tocam numa conexão (ponta de algum trecho ou vértice compartilhado das duas)
                    bool conexao = extremos.Any(e => Dist(e, pc) < 0.03 + a.R + b.R && (Encosta(a.A, a.B, e) && Encosta(b.A, b.B, e)));
                    if (conexao) continue;
                    var chave = string.CompareOrdinal(a.S.Rotulo, b.S.Rotulo) < 0 ? (a.S.Rotulo, b.S.Rotulo) : (b.S.Rotulo, a.S.Rotulo);
                    if (cruzados.Add(chave))
                        falhas.Add(new(TipoFalhaPlano.Cruzamento, pc, $"'{a.S.Rotulo}' e '{b.S.Rotulo}' se cruzam/encostam fora de conexão em {Fmt(pc)}."));
                }

            // pedaços entre conexões (vértices internos e pontas ligadas) curtos demais
            foreach (var s in segs)
                for (int i = 1; i < s.Pontos.Count; i++)
                {
                    double l = Dist(s.Pontos[i - 1], s.Pontos[i]);
                    bool pontaAparelho = s.AparelhoId != null && i == 1;
                    if (l < (pontaAparelho ? ComprimentoMinimoTrecho.MinimoPontaAparelhoM : trechoMinimoM) - 1e-6)
                        falhas.Add(new(TipoFalhaPlano.TrechoCurto, s.Pontos[i], $"'{s.Rotulo}': pedaço de {(l * 100).ToString("F1", Pt)} cm entre conexões."));
                }

            if (ambientes is { Count: > 0 }) AuditarAmbientes(segs, ambientes, toleranciaAmbienteM, falhas);
            return falhas;
        }

        /// <summary>Pontos de tê previstos que de fato têm 3 pontas de tubo. O Construtor só cria tê aqui: tê com 2 ou 4 pontas não tem derivação útil.</summary>
        public static IReadOnlyList<Ponto3> TesComTresPontas(PlanoDeTracado plano)
        {
            ArgumentNullException.ThrowIfNull(plano);
            var segs = plano.Segmentos.Where(s => s.Pontos.Count >= 2).ToList();
            var ext = segs.SelectMany(s => new[] { s.Pontos[0], s.Pontos[^1] }).ToList();
            return plano.PontosDeTe.Where(t => ext.Count(p => Dist(p, t) < 1e-3) + segs.Count(s => TocaInterior(s, t)) * 2 == 3).ToList();
        }

        private static void AuditarAmbientes(List<SegmentoTracado> segs, IReadOnlyList<AmbienteCena> ambientes, double tolM, List<FalhaPlano> falhas)
        {
            foreach (var s in segs)
            {
                // alimentação (sai do reservatório/hidrômetro, que pode ficar fora do ambiente) não é julgada
                if (s.Rotulo.EndsWith("alimentação", StringComparison.Ordinal) || s.Rotulo.Contains("saída da caixa", StringComparison.OrdinalIgnoreCase)) continue;
                bool falhou = false;
                for (int i = 1; i < s.Pontos.Count && !falhou; i++)
                {
                    var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                    double l = Dist(a, b);
                    int n = Math.Max(1, (int)Math.Ceiling(l / 0.25));
                    for (int k = 0; k <= n && !falhou; k++)
                    {
                        double f = (double)k / n;
                        double x = a.X + (b.X - a.X) * f, y = a.Y + (b.Y - a.Y) * f, z = a.Z + (b.Z - a.Z) * f;
                        var sit = GeometriaAmbiente.Classificar(ambientes, x, y, z, tolM);
                        if (sit == GeometriaAmbiente.Situacao.Valido && EmAmbienteNaoHidraulico(ambientes, s.Rotulo, x, y, z, tolM))
                        {
                            falhas.Add(new(TipoFalhaPlano.AreaNaoHidraulica, new Ponto3(x, y, z), $"'{s.Rotulo}' passa por ambiente sem aparelho em {Fmt(new Ponto3(x, y, z))}."));
                            falhou = true;
                            continue;
                        }
                        if (sit is GeometriaAmbiente.Situacao.Externo or GeometriaAmbiente.Situacao.ForaDeTodos)
                        {
                            string onde = sit == GeometriaAmbiente.Situacao.Externo ? "dentro de área externa" : "fora de qualquer ambiente interno";
                            falhas.Add(new(TipoFalhaPlano.ForaDoAmbiente, new Ponto3(x, y, z), $"'{s.Rotulo}' passa {onde} em {Fmt(new Ponto3(x, y, z))}."));
                            falhou = true;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Ponto em ambiente interno que existe mas não é hidráulico (sem aparelho no pavimento). Só coluna/prumada/descida é julgada; barrilete e
        /// distribuição no forro (a menos de 0,30 m do topo do ambiente) passam. Ambiente com <c>Hidraulico = true</c> (padrão) nunca falha.
        /// </summary>
        private static bool EmAmbienteNaoHidraulico(IReadOnlyList<AmbienteCena> ambientes, string rotulo, double x, double y, double z, double tolM)
        {
            var dentro = GeometriaAmbiente.NaCota(ambientes, z)
                .Where(a => !a.Externo && (GeometriaAmbiente.Contem(a.Contorno, x, y) || GeometriaAmbiente.DistanciaAoContorno(a.Contorno, x, y) <= tolM)).ToList();
            if (dentro.Count == 0 || dentro.Any(a => a.Hidraulico)) return false;
            bool coluna = rotulo.StartsWith("Coluna", StringComparison.Ordinal) || rotulo.Contains("prumada", StringComparison.OrdinalIgnoreCase)
                          || rotulo.Contains("descida", StringComparison.OrdinalIgnoreCase);
            if (coluna) return true;
            return dentro.All(a => z < a.ZMaxM - 0.30 - 1e-6);   // distribuição no forro não é julgada; no meio do cômodo, sim
        }

        public static string Resumo(IReadOnlyList<FalhaPlano> falhas)
            => falhas.Count == 0 ? "Plano íntegro: todas as pontas ligadas, tês com corrida reta, sem sobreposição."
               : string.Join(Environment.NewLine, falhas.GroupBy(f => f.Tipo).Select(g => $"{g.Key}: {g.Count()}"));

        private static bool EhVentilacao(SegmentoTracado s) => s.Sistema.Contains("Ventila", StringComparison.OrdinalIgnoreCase) || s.Rotulo.StartsWith("Suspiro", StringComparison.Ordinal);

        /// <summary>Pontas que podem ficar livres: conector do aparelho e saída da caixa d'água (ligada à família da caixa).</summary>
        private static bool PontaLivreAceita(Ponta p)
        {
            if (p.Indice == 0 && p.S.AparelhoId != null) return true;
            if (p.Indice == 0 && p.S.Rotulo.Contains("saída da caixa", StringComparison.OrdinalIgnoreCase)) return true;
            // coluna exclusiva de válvula de descarga que desce direto até o ponto do vaso: a ponta de baixo é o conector
            if (p.Indice == p.S.Pontos.Count - 1 && p.S.AparelhoId != null && p.S.Rotulo.Contains("Descarga exclusiva - coluna", StringComparison.Ordinal)) return true;
            // alimentação: a 1ª ponta é o conector da origem (reservatório/hidrômetro/aquecedor), ligado pelo construtor
            if (p.Indice == 0 && p.S.Rotulo.EndsWith("alimentação", StringComparison.Ordinal)) return true;
            return false;
        }

        private static Ponta NovaPonta(SegmentoTracado s, int idx, Ponto3 p, Ponto3 viz)
        {
            double dx = viz.X - p.X, dy = viz.Y - p.Y, dz = viz.Z - p.Z, l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            return l < 1e-12 ? new Ponta(s, idx, p, 0, 0, 0) : new Ponta(s, idx, p, dx / l, dy / l, dz / l);
        }

        private static bool TocaInterior(SegmentoTracado s, Ponto3 p)
        {
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                if (Dist(a, p) < Tol || Dist(b, p) < Tol)
                {
                    // vértice interno do trecho (curva): também é ligação no meio
                    bool interno = (Dist(a, p) < Tol && i - 1 > 0) || (Dist(b, p) < Tol && i < s.Pontos.Count - 1);
                    if (interno) return true;
                    continue;
                }
                if (DistPontoSegmento(p, a, b) < Tol) return true;
            }
            return false;
        }

        private static ((double, double, double), (double, double, double)) DirecoesInterior(SegmentoTracado s, Ponto3 p)
        {
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                if (Dist(b, p) < Tol && i < s.Pontos.Count - 1) return (Unit(p, a), Unit(p, s.Pontos[i + 1]));
                if (Dist(a, p) >= Tol && Dist(b, p) >= Tol && DistPontoSegmento(p, a, b) < Tol) return (Unit(p, a), Unit(p, b));
            }
            return ((0, 0, 0), (0, 0, 0));
        }

        private static (double, double, double) Unit(Ponto3 de, Ponto3 para)
        {
            double dx = para.X - de.X, dy = para.Y - de.Y, dz = para.Z - de.Z, l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            return l < 1e-12 ? (0, 0, 0) : (dx / l, dy / l, dz / l);
        }

        private static double Dist(Ponto3 a, Ponto3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

        private static double DistPontoSegmento(Ponto3 p, Ponto3 a, Ponto3 b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z, l2 = dx * dx + dy * dy + dz * dz;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2, 0, 1);
            double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y, ez = a.Z + t * dz - p.Z;
            return Math.Sqrt(ex * ex + ey * ey + ez * ez);
        }

        private static bool Encosta(Ponto3 a, Ponto3 b, Ponto3 e) => DistPontoSegmento(e, a, b) < 0.03;

        private static string Fmt(Ponto3 p) => $"({p.X.ToString("F2", Pt)}; {p.Y.ToString("F2", Pt)}; {p.Z.ToString("F2", Pt)})";
    }
}
