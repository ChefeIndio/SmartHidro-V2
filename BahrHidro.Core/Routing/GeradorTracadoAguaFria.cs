using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Core.Routing
{
    public sealed class OpcoesTracadoAF
    {
        /// <summary>Light Steel Framing: distribuição horizontal no entreforro e descidas verticais retas dentro da parede. false = alvenaria (comportamento anterior).</summary>
        public bool ModoLsf { get; init; }
        public OpcoesCotas Cotas { get; init; } = new();
        /// <summary>Custo do roteador. Na rede embutida o trecho aéreo (fora da alvenaria) custa 11× o trecho na parede (γ = 10).</summary>
        public OpcoesRoteamento Roteamento { get; init; } = new() { PenalidadeForaParede = PenalidadeForaParedePadrao };
        public const double PenalidadeForaParedePadrao = 10.0;
        /// <summary>Folga vertical entre o vão (verga/peitoril) e o eixo do tubo que o transpõe (m).</summary>
        public double FolgaVergaM { get; init; } = 0.10;
        public string Sistema { get; init; } = "Água Fria";
        /// <summary>Lado preferido do plano deste sistema em relação ao plano-base (+1 acima, −1 abaixo, 0 = indiferente). A AQ usa +1 (ou −1 se vem por cima).</summary>
        public int LadoCotaPreferido { get; init; } = 0;
        /// <summary>Folga livre mínima entre as superfícies de tubos de sistemas diferentes (m).</summary>
        public double FolgaEntreSistemasM { get; init; } = 0.02;
        /// <summary>Pontos (X,Y do projeto, m) já ocupados por outras colunas/redes no plano do ramal: nenhum trecho passa raspando neles (a árvore só os evita; não os toca).</summary>
        public IReadOnlyList<(double X, double Y)>? PontosReservados { get; init; }
        public double DiametroMm { get; init; } = 25.0;
        /// <summary>Afastamento da prumada em relação à parede, para o lado do ambiente (água quente: 0,15 m).</summary>
        public double OffsetLateralM { get; init; } = 0.0;
        /// <summary>Deslocamento do plano do ramal (água quente: ±0,15 m, para as redes não se cruzarem).</summary>
        public double OffsetCotaM { get; init; } = 0.0;
        public double DistanciaSaidaOrigemM { get; init; } = 0.20;
        public double EspacamentoMinimoPrumadasM { get; init; } = 0.12;
        public double ToleranciaMesmaParedeM { get; init; } = 0.12;
        public double AlinhamentoM { get; init; } = 0.02;
        public double LarguraMaximaUM { get; init; } = 0.35;
        /// <summary>Folga lateral entre o tubo e obstáculos além do raio do tubo (m).</summary>
        public double FolgaObstaculoM { get; init; } = 0.035;
        public double AlcanceParedeM { get; init; } = 0.85;
        /// <summary>Decisão de alto nível (id do aparelho → id da parede). Se a parede não alcança o aparelho, vale a mais próxima.</summary>
        public IReadOnlyDictionary<string, string>? ParedePorAparelho { get; init; }
        /// <summary>DN da coluna exclusiva de válvula de descarga (NBR 5626).</summary>
        public double DiametroValvulaDescargaMm { get; init; } = RegraDescarga.DnMinimoValvulaMm;
        /// <summary>Afastamento lateral, na saída da origem, entre colunas exclusivas (m).</summary>
        public double AfastamentoColunasM { get; init; } = 0.12;
        /// <summary>Degrau de cota entre o plano do tronco e o de cada coluna exclusiva (m), para não cruzar no mesmo nível.</summary>
        public double DegrauCotaColunaM { get; init; } = 0.12;
        /// <summary>Cota fixa do plano do ramal (m). Usada pelo traçado multi-pavimento, que já decidiu o plano junto com a coluna.</summary>
        public double? CotaPlanoFixaM { get; init; }
        /// <summary>Menor perna (m) entre o conector do aparelho e a primeira conexão: um tubo mais curto não comporta joelho.</summary>
        public double PernaMinimaPontaM { get; init; } = ComprimentoMinimoTrecho.MinimoM;
        /// <summary>Menor perna (m) entre duas conexões.</summary>
        public double PernaMinimaInternaM { get; init; } = ComprimentoMinimoTrecho.MinimoM;
    }

    /// <summary>
    /// Cérebro do traçado de água fria/quente. Recebe a cena (DTOs) e devolve o plano 3D:
    /// snapping perpendicular na parede → plano de cota fixo (só prumadas verticais retas) → árvore de Steiner sobre grade de
    /// Hanan com custo de curva/parede → pós-processamento (alinha quase-colineares, remove "U") → segmentos e tês.
    /// Sem nenhum tipo do Revit: 100% testável.
    /// </summary>
    public static class GeradorTracadoAguaFria
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
        /// <summary>Folga entre o tubo e a face oposta da parede (m).</summary>
        private const double CobrimentoNaParedeM = 0.01;
        /// <summary>Limite do pé da prumada em relação ao EIXO da parede, no lado clicado (m): 0 = o pé nunca cruza o eixo para o lado oposto ao clique.</summary>
        private const double MargemEixoM = 0.0;

        private sealed class Term
        {
            public AparelhoCena A = null!;
            public Ponto2 Proj;          // projeção exata na parede (local)
            public Ponto2 Base;          // pé da prumada (local), alinhado à linha da parede e espaçado
            public double NU, NV;        // normal local
            public bool AlongU;
            public int Sinal;
            public bool SemParede;
            /// <summary>Aparelho do outro lado da parede, na mesma posição: os dois dividem a prumada (tê passante).</summary>
            public Term? Par;
            /// <summary>Só o líder do par entra na árvore (os dois têm o mesmo pé).</summary>
            public bool Lider = true;
            public double EspessuraM = 0.12;
        }

        /// <summary>
        /// Entrada pública. Aparelhos com VÁLVULA DE DESCARGA (NBR 5626) ficam FORA da árvore compartilhada: cada um recebe uma coluna
        /// exclusiva (DN mínimo 40 mm) a partir da origem/barrilete, com registro de gaveta próprio. Bacia com caixa acoplada e demais
        /// aparelhos seguem na árvore de Steiner e podem dividir ramais.
        /// </summary>
        public static PlanoDeTracado Gerar(CenaHidraulica cena, OpcoesTracadoAF? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) throw new ArgumentException("Nenhum aparelho na cena.", nameof(cena));
            op ??= new OpcoesTracadoAF();
            if (op.ModoLsf) return GeradorTracadoLsf.Gerar(cena, op);

            var vds = cena.Aparelhos.Where(a => RegraDescarga.Classificar(a) == TipoDescarga.ValvulaDescarga).ToList();
            if (vds.Count == 0) return GerarArvore(cena, op);

            var segmentos = new List<SegmentoTracado>();
            var alertas = new List<string>();
            var tes = new List<Ponto3>();
            var registros = new List<RegistroPlano>();

            var outros = cena.Aparelhos.Where(a => RegraDescarga.Classificar(a) != TipoDescarga.ValvulaDescarga).ToList();
            // planos de cota distintos: o do tronco (ajustado às descidas) e um por coluna exclusiva, com degrau entre eles
            double zTronco = op.CotaPlanoFixaM ?? PlanoCotas.CotaRamal(cena.CotaPisoM, cena.CotaForroM, op.Cotas, out _) + op.OffsetCotaM;
            if (op.CotaPlanoFixaM == null && outros.Count > 0)
                zTronco = PlanoCotas.AjustarParaPrumadas(zTronco, outros.Select(a => a.CotaPontoM).Concat(cena.Origem is OrigemCena oz ? new[] { oz.Z } : Array.Empty<double>()),
                    cena.CotaPisoM, cena.CotaForroM, out _, op.PernaMinimaInternaM);
            var planosUsados = outros.Count > 0 ? new List<double> { zTronco } : new List<double>();

            // ponto de partida de cada coluna exclusiva, ao lado da origem: o tronco compartilhado não pode correr por cima dele
            OrigemCena? OrigemDaColuna(int k)
            {
                if (cena.Origem is not OrigemCena o) return cena.Origem;
                double l = Math.Sqrt(o.DirX * o.DirX + o.DirY * o.DirY);
                double dx = l < 0.05 ? 1 : o.DirX / l, dy = l < 0.05 ? 0 : o.DirY / l;
                // as colunas ficam todas do lado oposto aos aparelhos: o trecho de cada uma corre rente ao do tronco sem cruzar a descida das outras
                double lat = outros.Concat(vds).Average(a => (a.X - o.X) * -dy + (a.Y - o.Y) * dx);
                double lado = op.AfastamentoColunasM * (k + 1) * (lat > 0 ? -1 : 1);
                return o with { X = o.X - dy * lado, Y = o.Y + dx * lado };
            }
            var reservados = new List<(double X, double Y)>(op.PontosReservados ?? Array.Empty<(double X, double Y)>());
            if (cena.Origem != null)
                for (int k = 0; k < vds.Count; k++)
                {
                    var oc = OrigemDaColuna(k)!;
                    double l = Math.Sqrt(oc.DirX * oc.DirX + oc.DirY * oc.DirY);
                    double sx = l < 0.05 ? 0 : oc.DirX / l * op.DistanciaSaidaOrigemM, sy = l < 0.05 ? 0 : oc.DirY / l * op.DistanciaSaidaOrigemM;
                    reservados.Add((oc.X, oc.Y)); reservados.Add((oc.X + sx, oc.Y + sy));
                }
            if (outros.Count > 0)
            {
                var principal = GerarArvore(cena with { Aparelhos = outros }, ComPlano(op, zTronco, reservados: reservados));
                segmentos.AddRange(principal.Segmentos); alertas.AddRange(principal.Alertas); tes.AddRange(principal.PontosDeTe);
                registros.AddRange(principal.Registros);
            }

            for (int k = 0; k < vds.Count; k++)
            {
                var vd = vds[k];
                var origem = OrigemDaColuna(k);
                // só VDs com plano fixo (chamada do multi-pavimento): o plano informado já é o da 1ª coluna exclusiva
                int degraus = outros.Count == 0 && op.CotaPlanoFixaM != null ? k : k + 1;
                // a prumada da descarga não pode atravessar o plano do tronco: o plano dela fica do mesmo lado do conector do vaso
                int ladoZ = vd.CotaPontoM < zTronco ? -1 : 1;
                double zVd = PlanoCotas.AjustarParaPrumadas(zTronco + ladoZ * op.DegrauCotaColunaM * degraus, new[] { vd.CotaPontoM }, cena.CotaPisoM, cena.CotaForroM, out _,
                    op.PernaMinimaInternaM, planosOcupadosM: planosUsados, lado: degraus == 0 ? 0 : ladoZ);
                planosUsados.Add(zVd);
                // o pé do ponto desta descarga (cota do conector) também não pode ser plano de outra coluna: o trecho horizontal passaria por ele
                planosUsados.Add(vd.CotaPontoM);
                var opVd = ComPlano(op, zVd, diametroMm: Math.Max(op.DiametroMm, op.DiametroValvulaDescargaMm));
                var sub = GerarArvore(cena with { Aparelhos = new[] { vd }, Origem = origem }, opVd);

                foreach (var s in sub.Segmentos)
                    segmentos.Add(s with { Rotulo = s.Rotulo.Replace(op.Sistema + " - ", "Descarga exclusiva - ", StringComparison.Ordinal) });
                foreach (var a in sub.Alertas.Where(a => !a.StartsWith("Plano horizontal", StringComparison.Ordinal))) alertas.Add(a);

                var reg = PontoDoRegistro(sub.Segmentos);
                if (reg != null) registros.Add(new RegistroPlano($"Registro de gaveta exclusivo - {vd.Nome}", "gaveta", reg, vd.Id));
                else alertas.Add($"'{vd.Nome}': coluna curta demais para o registro de gaveta exclusivo; insira-o manualmente.");

                alertas.Add($"NBR 5626: '{vd.Nome}' (válvula de descarga) tem coluna exclusiva DN {opVd.DiametroMm.ToString("F0", PtBr)} mm, sem dividir tubo com outros pontos. " +
                            (cena.Origem == null ? "Sem origem informada: ligue a coluna ao barrilete/reservatório." : "Ela parte ao lado da origem: ligue-a ao barrilete por registro de gaveta próprio."));
            }

            int caixas = outros.Count(a => RegraDescarga.Classificar(a) == TipoDescarga.CaixaAcoplada);
            if (caixas > 0) alertas.Add($"{caixas} bacia(s) com caixa acoplada seguem no ramal compartilhado (peso 0,3; DN mínimo {RegraDescarga.DnMinimoCaixaMm:F0} mm).");
            alertas.Add($"{vds.Count} coluna(s) exclusiva(s) de válvula de descarga + {outros.Count} aparelho(s) em ramal compartilhado.");
            return new PlanoDeTracado(segmentos, alertas, tes, null, registros);
        }

        private static OpcoesTracadoAF ComPlano(OpcoesTracadoAF o, double z, double? diametroMm = null, IReadOnlyList<(double X, double Y)>? reservados = null) => new()
        {
            Cotas = o.Cotas, Roteamento = o.Roteamento, Sistema = o.Sistema, DiametroMm = diametroMm ?? o.DiametroMm,
            OffsetLateralM = o.OffsetLateralM, OffsetCotaM = o.OffsetCotaM, DistanciaSaidaOrigemM = o.DistanciaSaidaOrigemM,
            EspacamentoMinimoPrumadasM = o.EspacamentoMinimoPrumadasM, ToleranciaMesmaParedeM = o.ToleranciaMesmaParedeM, AlinhamentoM = o.AlinhamentoM,
            LarguraMaximaUM = o.LarguraMaximaUM, FolgaObstaculoM = o.FolgaObstaculoM, AlcanceParedeM = o.AlcanceParedeM, ParedePorAparelho = o.ParedePorAparelho,
            DiametroValvulaDescargaMm = o.DiametroValvulaDescargaMm, AfastamentoColunasM = o.AfastamentoColunasM, DegrauCotaColunaM = o.DegrauCotaColunaM,
            CotaPlanoFixaM = z, PernaMinimaPontaM = o.PernaMinimaPontaM, PernaMinimaInternaM = o.PernaMinimaInternaM, FolgaVergaM = o.FolgaVergaM,
            LadoCotaPreferido = o.LadoCotaPreferido, FolgaEntreSistemasM = o.FolgaEntreSistemasM, PontosReservados = reservados ?? o.PontosReservados
        };

        /// <summary>Primeiro trecho horizontal com 0,30 m ou mais: o registro vai a 25% dele (mínimo 0,10 m do início).</summary>
        private static Ponto3? PontoDoRegistro(IReadOnlyList<SegmentoTracado> segs)
        {
            foreach (var s in segs)
                for (int i = 1; i < s.Pontos.Count; i++)
                {
                    var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                    if (Math.Abs(a.Z - b.Z) > 1e-6) continue;
                    double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    if (len < 0.30) continue;
                    double t = Math.Max(0.25, 0.10 / len);
                    return new Ponto3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z);
                }
            return null;
        }

        /// <summary>Etapas 1 e 2 do traçado: projeta cada aparelho na parede, acha o quadro ortogonal do prédio e alinha as prumadas.</summary>
        private static (List<string> Alertas, double Theta, List<Term> Termos) Preparar(CenaHidraulica cena, OpcoesTracadoAF op, double zPlano)
        {
            var alertas = new List<string>();
            var espessura = new Dictionary<string, double>();

            // ---------- 1) snapping perpendicular
            var proj = new List<(AparelhoCena A, double PX, double PY, double NX, double NY, bool Sem)>();
            foreach (var a in cena.Aparelhos)
            {
                ProjecaoParede? p = null;
                if (op.ParedePorAparelho != null && op.ParedePorAparelho.TryGetValue(a.Id, out var idPreferida))
                {
                    var so = cena.Paredes.Where(w => w.Id == idPreferida).ToList();
                    if (so.Count > 0) p = ProjetorParede.Projetar(a.X, a.Y, a.CotaPontoM, so, op.AlcanceParedeM, direcaoPreferida: (a.DirX, a.DirY), ambientes: cena.Ambientes);
                    if (p == null) alertas.Add($"'{a.Nome}': a parede sugerida '{idPreferida}' não alcança o aparelho; usada a mais próxima.");
                }
                p ??= ProjetorParede.Projetar(a.X, a.Y, a.CotaPontoM, cena.Paredes, op.AlcanceParedeM, direcaoPreferida: (a.DirX, a.DirY), ambientes: cena.Ambientes);
                if (p != null)
                {
                    if (!p.Perpendicular) alertas.Add($"'{a.Nome}': a parede mais próxima termina antes do aparelho (projeção presa à ponta).");
                    if (p.LadoIndeterminado) alertas.Add($"'{a.Nome}': o ponto está sobre o eixo da parede e não há direção nem ambiente que diga o lado; lado arbitrário. Clique na face da parede, do lado do aparelho.");
                    if (!p.LadoNoAmbiente) alertas.Add($"'{a.Nome}': nenhuma parede alcançável tem o lado do aparelho dentro de um ambiente interno; usada a mais próxima (pode ser parede externa).");
                    proj.Add((a, p.X + p.NormalX * op.OffsetLateralM, p.Y + p.NormalY * op.OffsetLateralM, p.NormalX, p.NormalY, false));
                    var w = cena.Paredes.FirstOrDefault(x => x.Id == p.ParedeId);
                    if (w != null) espessura[a.Id] = w.EspessuraM;
                }
                else
                {
                    double l = Math.Sqrt(a.DirX * a.DirX + a.DirY * a.DirY);
                    double nx = l < 0.05 ? 0 : a.DirX / l, ny = l < 0.05 ? 1 : a.DirY / l;
                    proj.Add((a, a.X, a.Y, nx, ny, true));
                    alertas.Add($"'{a.Nome}': nenhuma parede a até {op.AlcanceParedeM.ToString("F2", PtBr)} m; ponto mantido onde está.");
                }
            }

            // ---------- 2) quadro do prédio e coordenadas locais
            double theta = QuadroOrtogonal.EstimarAngulo(proj.Select(t => (t.NX, t.NY, 1.0)));
            if (Math.Abs(theta) > 0) alertas.Add($"Prédio girado {(theta * 180 / Math.PI).ToString("F1", PtBr)}° em relação aos eixos do projeto: tubos alinhados às paredes.");
            double cos = Math.Cos(theta), sin = Math.Sin(theta);

            var termos = proj.Select(t =>
            {
                var l = QuadroOrtogonal.ParaLocal(t.PX, t.PY, theta);
                double nu = t.NX * cos + t.NY * sin, nv = -t.NX * sin + t.NY * cos;
                bool alongU = Math.Abs(nv) >= Math.Abs(nu);
                return new Term { A = t.A, Proj = l, Base = l, NU = nu, NV = nv, AlongU = alongU, Sinal = (alongU ? nv : nu) < 0 ? -1 : 1, SemParede = t.Sem,
                    EspessuraM = espessura.TryGetValue(t.A.Id, out var e) ? e : 0.12 };
            }).ToList();

            AlinharPrumadas(termos, op, theta, zPlano, alertas);
            DesviarDeVaos(termos, cena, op, theta, zPlano, alertas);
            return (alertas, theta, termos);
        }

        /// <summary>
        /// Prumada que cairia dentro do vão de uma porta ou janela (na faixa de altura que ela percorre) é levada, ao longo da parede,
        /// para fora do vão — como em obra: a descida passa ao lado da janela/porta, nunca pelo vão. O ponto acompanha a prumada.
        /// </summary>
        private static void DesviarDeVaos(List<Term> termos, CenaHidraulica cena, OpcoesTracadoAF op, double theta, double zPlano, List<string> alertas)
        {
            var vaos = cena.Obstaculos.Where(o => o.Categoria.Contains("Porta", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Janela", StringComparison.OrdinalIgnoreCase)
                                                || o.Categoria.Contains("Door", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Window", StringComparison.OrdinalIgnoreCase)).ToList();
            if (vaos.Count == 0) return;
            double folga = op.DiametroMm / 2000.0 + 0.03;
            foreach (var t in termos.Where(t => t.Lider && !t.SemParede))
            {
                var alturas = new List<double> { t.A.CotaPontoM, zPlano };
                if (t.Par != null) alturas.Add(t.Par.A.CotaPontoM);
                double z1 = alturas.Min(), z2 = alturas.Max();
                for (int guarda = 0; guarda < 6; guarda++)
                {
                    var (x, y) = QuadroOrtogonal.ParaMundo(t.Base.U, t.Base.V, theta);
                    var vao = vaos.FirstOrDefault(o => x > o.MinX - folga && x < o.MaxX + folga && y > o.MinY - folga && y < o.MaxY + folga && z2 > o.MinZ && z1 < o.MaxZ);
                    if (vao == null) break;
                    // sai pelo lado mais perto do vão, ao longo da parede
                    var cantos = new[] { QuadroOrtogonal.ParaLocal(vao.MinX, vao.MinY, theta), QuadroOrtogonal.ParaLocal(vao.MaxX, vao.MaxY, theta) };
                    double a0 = t.AlongU ? t.Base.U : t.Base.V;
                    double lo = cantos.Min(c => t.AlongU ? c.U : c.V) - folga - 0.02, hi = cantos.Max(c => t.AlongU ? c.U : c.V) + folga + 0.02;
                    double novo = a0 - lo < hi - a0 ? lo : hi;
                    foreach (var m in t.Par == null ? new[] { t } : new[] { t, t.Par })
                        m.Base = m.AlongU ? new Ponto2(novo, m.Base.V) : new Ponto2(m.Base.U, novo);
                    alertas.Add($"'{t.A.Nome}': a prumada cairia no vão de {vao.Categoria.ToLowerInvariant()}; deslocada {Math.Abs(novo - a0).ToString("F2", PtBr)} m ao longo da parede.");
                }
            }
        }

        /// <summary>Cota do plano do ramal (a mesma usada no traçado): fixa, ou a padrão ajustada para as descidas dos aparelhos e da origem.</summary>
        private static double CotaDoPlano(CenaHidraulica cena, OpcoesTracadoAF op, List<string>? alertas = null)
        {
            if (op.CotaPlanoFixaM is double zFixo) return zFixo;
            double z = PlanoCotas.CotaRamal(cena.CotaPisoM, cena.CotaForroM, op.Cotas, out var avisoCota) + op.OffsetCotaM;
            if (avisoCota != null) alertas?.Add(avisoCota);
            // a descida da origem até o plano também é uma "prumada": zero ou ≥ 0,15 m (antes sobrava um tubo de 5 cm entre dois joelhos)
            var alturas = cena.Aparelhos.Select(a => a.CotaPontoM);
            if (cena.Origem is OrigemCena oz) alturas = alturas.Append(oz.Z);
            // o desnível do plano de cada sistema (AQ acima/abaixo da AF) tem que SOBREVIVER ao ajuste das prumadas: o ajuste procura só do mesmo lado
            // do deslocamento pedido; e os planos de outras redes existentes ficam a pelo menos r₁ + r₂ + folga
            int lado = op.LadoCotaPreferido != 0 ? op.LadoCotaPreferido : Math.Sign(op.OffsetCotaM);
            var outras = cena.RedesExistentes?.Where(x => !string.Equals(x.Sistema, op.Sistema, StringComparison.OrdinalIgnoreCase)).ToList();
            var ocupados = CoordenadorSistemasParede.PlanosHorizontais(outras);
            double espaco = CoordenadorSistemasParede.SeparacaoMinimaM(op.DiametroMm, CoordenadorSistemasParede.MaiorRaioM(outras) * 2000.0, op.FolgaEntreSistemasM);
            z = PlanoCotas.AjustarParaPrumadas(z, alturas, cena.CotaPisoM, cena.CotaForroM, out var avisoPrumada, op.PernaMinimaInternaM,
                planosOcupadosM: ocupados.Count > 0 ? ocupados : null, espacoPlanosM: espaco, lado: lado);
            if (avisoPrumada != null) alertas?.Add(avisoPrumada);
            return z;
        }

        /// <summary>Pés das prumadas (coordenadas do projeto) que o traçado vai usar para estes aparelhos: ninguém mais pode descer nesses pontos.</summary>
        public static IReadOnlyList<(double X, double Y)> BasesDasPrumadas(CenaHidraulica cena, OpcoesTracadoAF? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) return Array.Empty<(double, double)>();
            op ??= new OpcoesTracadoAF();
            var (_, theta, termos) = Preparar(cena, op, CotaDoPlano(cena, op));
            return termos.Select(t => QuadroOrtogonal.ParaMundo(t.Base.U, t.Base.V, theta)).Select(w => (w.X, w.Y)).ToList();
        }

        /// <summary>
        /// Leva um ponto desejado (ex.: pé da coluna do pavimento) para cima da linha de tronco da parede mais próxima, a pelo menos
        /// <see cref="OpcoesTracadoAF.PernaMinimaInternaM"/> de qualquer prumada dessa linha. Assim a coluna desce dentro da parede, sobre o tronco,
        /// e nunca sobre um aparelho nem em cima do tubo dele.
        /// </summary>
        public static (double X, double Y, bool Ancorado) AncorarNoTronco(CenaHidraulica cena, OpcoesTracadoAF op, double x, double y,
            Func<double, double, bool>? aceita = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) return (x, y, false);
            op ??= new OpcoesTracadoAF();
            var (_, theta, termos) = Preparar(cena, op, CotaDoPlano(cena, op));
            var comParede = termos.Where(t => !t.SemParede).ToList();
            if (comParede.Count == 0) return (x, y, false);
            var loc = QuadroOrtogonal.ParaLocal(x, y, theta);
            double Perp(Ponto2 p, bool alongU) => alongU ? p.V : p.U;
            double Along(Ponto2 p, bool alongU) => alongU ? p.U : p.V;

            var ref0 = comParede.OrderBy(t => Math.Abs(Perp(loc, t.AlongU) - Perp(t.Base, t.AlongU)))
                .ThenBy(t => Math.Abs(Along(loc, t.AlongU) - Along(t.Base, t.AlongU))).ThenBy(t => t.A.Id, StringComparer.Ordinal).First();
            bool alongU = ref0.AlongU;
            double linha = Perp(ref0.Base, alongU);
            // toda prumada (de qualquer parede) pode chegar ao tronco por uma reta perpendicular a ele: a coluna fica longe de todas
            var bases = termos.Select(t => Along(t.Base, alongU)).Distinct().ToList();
            double c0 = Along(loc, alongU), gap = Math.Max(op.EspacamentoMinimoPrumadasM, op.PernaMinimaInternaM);

            (double X, double Y) Mundo(double c)
            {
                var local = alongU ? new Ponto2(c, linha) : new Ponto2(linha, c);
                return QuadroOrtogonal.ParaMundo(local.U, local.V, theta);
            }
            bool LivreDePrumadas(double c) => bases.All(b => Math.Abs(c - b) >= gap - 1e-9);
            bool Ok(double c) { if (!LivreDePrumadas(c)) return false; if (aceita == null) return true; var w = Mundo(c); return aceita(w.X, w.Y); }

            var candidatas = new List<double> { c0 };
            foreach (double b in bases) { candidatas.Add(b + gap); candidatas.Add(b - gap); }
            if (aceita != null)
            {
                // pontos onde um desvio lateral qualquer vira exatamente zero (a linha do barrilete cruza a do tronco)
                for (int k = 1; k <= 400; k++) { candidatas.Add(c0 + k * 0.01); candidatas.Add(c0 - k * 0.01); }
            }
            foreach (double c in candidatas.OrderBy(c => Math.Abs(c - c0)))
                if (Ok(c)) { var w = Mundo(c); return (w.X, w.Y, true); }

            // sem solução com a regra do barrilete: a distância às prumadas vale mais (ponto entre duas prumadas gera tubo sobreposto)
            var livres = new List<double> { c0 };
            foreach (double b in bases) { livres.Add(b + gap); livres.Add(b - gap); }
            foreach (double c in livres.OrderBy(c => Math.Abs(c - c0)))
                if (LivreDePrumadas(c)) { var w2 = Mundo(c); return (w2.X, w2.Y, true); }
            var wm = Mundo(c0);
            return (wm.X, wm.Y, true);
        }

        private static PlanoDeTracado GerarArvore(CenaHidraulica cena, OpcoesTracadoAF op)
        {
            // ---------- 3) plano de cota (antes das prumadas: o par de aparelhos geminados depende dele)
            var avisosPlano = new List<string>();
            double zRamal = CotaDoPlano(cena, op, avisosPlano);
            var (alertas, theta, termos) = Preparar(cena, op, zRamal);
            alertas.AddRange(avisosPlano);
            foreach (var t in termos.Where(t => t.Par != null && t.Lider))
                alertas.Add($"'{t.A.Nome}' e '{t.Par!.A.Nome}' ficam um de cada lado da parede, na mesma posição: dividem a prumada, com tê passante.");

            // ---------- 4) raiz da árvore
            Ponto2 raiz;
            Ponto3? origem3 = null; Ponto3? saida3 = null;
            Term? termRaiz = null;
            if (cena.Origem is OrigemCena o)
            {
                double l = Math.Sqrt(o.DirX * o.DirX + o.DirY * o.DirY);
                double dx = l < 0.05 ? 0 : o.DirX / l, dy = l < 0.05 ? 0 : o.DirY / l;
                origem3 = new Ponto3(o.X, o.Y, o.Z);
                saida3 = new Ponto3(o.X + dx * op.DistanciaSaidaOrigemM, o.Y + dy * op.DistanciaSaidaOrigemM, o.Z);
                raiz = QuadroOrtogonal.ParaLocal(saida3.X, saida3.Y, theta);
            }
            else
            {
                double cu = termos.Average(t => t.Base.U), cv = termos.Average(t => t.Base.V);
                termRaiz = termos.OrderByDescending(t => Math.Abs(t.Base.U - cu) + Math.Abs(t.Base.V - cv)).ThenBy(t => t.A.Id, StringComparer.Ordinal).First();
                raiz = termRaiz.Base;
                alertas.Add("Nenhuma origem de água informada: a árvore parte do aparelho mais afastado do centro. Ligue-a à origem depois.");
            }

            // ---------- 5) grade e obstáculos do plano
            double raioTubo = op.DiametroMm / 2000.0;
            double folga = raioTubo + op.FolgaObstaculoM;
            var retsObs = new List<Retangulo2>();
            var vaosPlano = new List<VaoPlano>();
            foreach (var ob in cena.Obstaculos)
            {
                if (ob.MaxZ < zRamal - raioTubo || ob.MinZ > zRamal + raioTubo) continue;
                var cantos = new[] { QuadroOrtogonal.ParaLocal(ob.MinX, ob.MinY, theta), QuadroOrtogonal.ParaLocal(ob.MinX, ob.MaxY, theta),
                                     QuadroOrtogonal.ParaLocal(ob.MaxX, ob.MinY, theta), QuadroOrtogonal.ParaLocal(ob.MaxX, ob.MaxY, theta) };
                var ret = new Retangulo2(cantos.Min(c => c.U), cantos.Max(c => c.U), cantos.Min(c => c.V), cantos.Max(c => c.V)).Expandir(folga);
                // porta/janela: o ramal nunca passa pelo vão, mas pode transpô-lo por cima da verga (ou por baixo do peitoril)
                double? zPonte = EhVao(ob) ? CotaDePonte(ob, cena, raioTubo, op) : null;
                if (zPonte is double zp)
                    vaosPlano.Add(new VaoPlano(ret, zp, 2.0 * Math.Abs(zp - zRamal) + 4.0 * op.Roteamento.CustoCurvaM));
                else retsObs.Add(ret);
            }
            var paredesPlano = cena.Paredes
                .Where(w => w.ZMaxM >= cena.CotaPisoM && w.ZMinM <= zRamal + 0.46)
                .Select(w => new ParedePlano(QuadroOrtogonal.ParaLocal(w.X1, w.Y1, theta), QuadroOrtogonal.ParaLocal(w.X2, w.Y2, theta), w.EspessuraM + 2.0 * Math.Abs(op.OffsetLateralM))).ToList();

            var lideres = termos.Where(t => t.Lider).ToList();
            var chaves = lideres.Select(t => t.Base).Append(raiz).ToList();
            var grade = GradeHanan.Criar(chaves, retsObs, paredesPlano, op.Roteamento, vaos: vaosPlano);
            foreach (var c in chaves) { int no = grade.NoExato(c); if (no >= 0) grade.Liberar(no); }
            // nenhum trecho raspa na prumada de outro aparelho (ou na coluna): ou chega nela, ou passa a uma distância segura
            double folgaPrumada = raioTubo * 2 + 0.02;
            // (no nó da grade: chaves a menos de 1 cm se fundem e a prumada fica no nó vizinho)
            foreach (var c in chaves) { int no = grade.NoExato(c); grade.BloquearArestasPerto(no >= 0 ? grade.Pos(no) : c, folgaPrumada); }
            // pontos de partida de colunas/redes já traçadas no plano: a árvore chega perto, mas nunca raspa neles
            foreach (var (rx, ry) in op.PontosReservados ?? Array.Empty<(double X, double Y)>())
                grade.BloquearArestasPerto(QuadroOrtogonal.ParaLocal(rx, ry, theta), folgaPrumada);
            // aparelho na altura do plano: a perna dele (conector → frente da parede → pé da prumada) fica NO plano; nenhum ramal passa por ela
            foreach (var t in termos.Where(t => Math.Abs(t.A.CotaPontoM - zRamal) < folgaPrumada))
            {
                var pontaL = PontoNaParede(t, theta);
                foreach (var (a, b) in new[] { (pontaL, t.Base) })
                {
                    double l = Math.Abs(b.U - a.U) + Math.Abs(b.V - a.V);
                    int n = Math.Max(1, (int)Math.Ceiling(l / 0.02));
                    for (int i = 0; i <= n; i++)
                    {
                        var q = new Ponto2(a.U + (b.U - a.U) * i / n, a.V + (b.V - a.V) * i / n);
                        if (Math.Abs(q.U - t.Base.U) + Math.Abs(q.V - t.Base.V) < folgaPrumada + 0.015) continue;
                        grade.BloquearArestasPerto(q, folgaPrumada);
                    }
                }
            }

            // ---------- 6) árvore de Steiner
            var terminais = lideres.Select(t => (t.A.Id, t.Base)).ToList();
            // alimentação no próprio plano (origem na cota do ramal): nenhum ramal chega à raiz voltando por cima dela
            int proibida = -1;
            if (origem3 != null && Math.Abs(origem3.Z - zRamal) < 1e-6)
            {
                var ol = QuadroOrtogonal.ParaLocal(origem3.X, origem3.Y, theta);
                double du = ol.U - raiz.U, dv = ol.V - raiz.V;
                if (Math.Abs(du) > 1e-6 || Math.Abs(dv) > 1e-6) proibida = Math.Abs(du) >= Math.Abs(dv) ? (du > 0 ? 0 : 1) : (dv > 0 ? 2 : 3);
            }
            var arvore = ArvoreSteiner.Construir(grade, raiz, terminais, op.Roteamento, proibida);
            foreach (var id in arvore.NaoRoteados)
                alertas.Add($"'{cena.Aparelhos.First(a => a.Id == id).Nome}': sem caminho livre até a rede (obstáculos). Trace este ponto manualmente.");

            // ---------- 7) pós-processamento
            bool Livre(Ponto2 a, Ponto2 b)
            {
                double dist = Math.Abs(b.U - a.U) + Math.Abs(b.V - a.V);
                int n = Math.Max(2, (int)Math.Ceiling(dist / 0.05));
                for (int i = 0; i <= n; i++)
                {
                    double t = (double)i / n, u = a.U + (b.U - a.U) * t, v = a.V + (b.V - a.V) * t;
                    if (retsObs.Any(r => r.Contem(u, v)) || vaosPlano.Any(r => r.Retangulo.Contem(u, v))) return false;
                }
                return true;
            }

            var ramos = arvore.Ramos.Where(r => r.Roteado).ToList();
            var bruto = ramos.Select(r => (IReadOnlyList<Ponto2>)r.Pontos).ToList();
            var alinhado = PosProcessadorTracado.AlinharCoordenadas(bruto, op.AlinhamentoM,
                chaves.Select(c => c.U), chaves.Select(c => c.V));
            var semU = alinhado.Select(p => PosProcessadorTracado.RemoverU(p, op.LarguraMaximaUM, Livre)).ToList();
            // o pós-processamento (alinhar quase-colineares, tirar "U") só vale se não estragar nenhuma conexão: junção fora do
            // hospedeiro, tê sem corrida reta num pé de prumada/coluna, mais de 3 tubos num ponto ou pedaço curto entre conexões
            var pesVerticais = new List<Ponto2> { raiz };
            pesVerticais.AddRange(lideres.Where(t => Math.Abs(t.A.CotaPontoM - zRamal) > 1e-6 || (t.Par != null && Math.Abs(t.Par.A.CotaPontoM - zRamal) > 1e-6)).Select(t => t.Base));
            var stubs = lideres.Where(t => Math.Abs(t.A.CotaPontoM - zRamal) < 1e-6 && !t.SemParede)
                .Select(t => (t.Base, Ponta: PontoNaParede(t, theta))).ToList();
            bool Bom(List<List<Ponto2>> pl) => JuncoesIntactas(pl, raiz) && ConexoesMontaveis(pl, pesVerticais, stubs, op.PernaMinimaInternaM);
            var finais = Bom(semU) ? semU : Bom(alinhado) ? alinhado : bruto.Select(p => p.ToList()).ToList();
            finais = finais.Select(p => PosProcessadorTracado.Limpar(p)).ToList();
            if (!JuncoesIntactas(finais, raiz))
            {
                finais = bruto.Select(p => p.ToList()).ToList();
                alertas.Add("Pós-processamento desfeito: o alinhamento desfazia uma junção.");
            }

            // ---------- 8) tês: parte os hospedeiros nas junções
            var itens = ramos.Select((r, i) => (Ramo: r, Poli: finais[i], Cortes: new SortedSet<int>())).ToList();
            var tes = new List<Ponto2>();
            for (int k = 0; k < itens.Count; k++)
            {
                var poli = itens[k].Poli;
                var j = poli[^1];
                if (Igual(j, raiz)) continue;
                bool achou = false;
                for (int h = 0; h < itens.Count && !achou; h++)
                {
                    if (h == k) continue;
                    var host = itens[h].Poli;
                    for (int s = 0; s < host.Count; s++)
                    {
                        if (Igual(host[s], j))
                        {
                            if (s > 0 && s < host.Count - 1) itens[h].Cortes.Add(s);
                            else if (host.Count > 1) { /* ponta do hospedeiro: cotovelo, não tê */ }
                            achou = true; break;
                        }
                        if (s + 1 < host.Count && SobreSegmento(host[s], host[s + 1], j))
                        {
                            host.Insert(s + 1, j);
                            // reindexa cortes já gravados depois de s
                            var novos = itens[h].Cortes.Select(c => c > s ? c + 1 : c).ToList();
                            itens[h].Cortes.Clear(); foreach (var c in novos) itens[h].Cortes.Add(c);
                            itens[h].Cortes.Add(s + 1);
                            achou = true; break;
                        }
                    }
                }
                if (achou) { if (!tes.Any(t => Igual(t, j))) tes.Add(j); }
                else alertas.Add($"Junção de '{itens[k].Ramo.TerminalId}' sem trecho hospedeiro; confira o traçado.");
            }
            // raiz com dois ramais (um de cada lado) e a alimentação/coluna chegando: é um tê, não um cotovelo
            int ramaisNaRaiz = itens.Count(i => i.Poli.Count > 1 && Igual(i.Poli[^1], raiz));
            if (ramaisNaRaiz + (origem3 != null ? 1 : 0) >= 3 && !tes.Any(t => Igual(t, raiz))) tes.Add(raiz);

            // ---------- 9) 3D
            Ponto3 M(Ponto2 p, double z) { var (x, y) = QuadroOrtogonal.ParaMundo(p.U, p.V, theta); return new Ponto3(x, y, z); }
            var segmentos = new List<SegmentoTracado>();
            var tesPares = new List<Ponto3>();
            int sistemaRot = 0;

            if (origem3 != null && saida3 != null)
            {
                var pts = Limpar3D(new[] { origem3, saida3, new Ponto3(saida3.X, saida3.Y, zRamal) });
                if (pts.Count >= 2) segmentos.Add(new SegmentoTracado($"{op.Sistema} - alimentação", op.Sistema, op.DiametroMm, 0, pts));
            }

            foreach (var (ramo, poli, cortes) in itens)
            {
                var term = termos.First(t => t.A.Id == ramo.TerminalId);
                var a = term.A;
                var corte = cortes.ToList();
                var limites = new List<int> { 0 }; limites.AddRange(corte); limites.Add(poli.Count - 1);
                int partes = limites.Count - 1;
                for (int pIdx = 0; pIdx < partes; pIdx++)
                {
                    var fatia = poli.Skip(limites[pIdx]).Take(limites[pIdx + 1] - limites[pIdx] + 1).ToList();
                    var pts3 = new List<Ponto3>();
                    if (pIdx == 0)
                    {
                        if (term.Par == null)
                        {
                            // ponto de utilização -> entra perpendicular na parede até o pé da prumada -> sobe/desce reto até o plano.
                            // Antes o tubo "deslizava" à frente da parede até a prumada: dois joelhos a mais e uma ponta solta no ambiente.
                            pts3.Add(M(PontoNaParede(term, theta), a.CotaPontoM));
                            pts3.Add(M(term.Base, a.CotaPontoM));
                        }
                        else
                        {
                            // par geminado: uma prumada só; cada aparelho sai dela perpendicular, no próprio nível (tê passante)
                            var membros = new[] { term, term.Par };
                            var niveis = membros.Select(m => m.A.CotaPontoM).Append(zRamal).Select(z => Math.Round(z, 6)).Distinct().OrderBy(z => z).ToList();
                            foreach (var m in membros)
                            {
                                var ponta = Limpar3D(new[] { M(PontoNaParede(m, theta), m.A.CotaPontoM), M(term.Base, m.A.CotaPontoM) });
                                if (ponta.Count >= 2) segmentos.Add(new SegmentoTracado($"{op.Sistema} - {m.A.Nome}", op.Sistema, op.DiametroMm, 0, ponta, m.A.Id));
                            }
                            for (int k = 1; k < niveis.Count; k++)
                                segmentos.Add(new SegmentoTracado($"{op.Sistema} - prumada {term.A.Nome} + {term.Par.A.Nome} ({k}/{niveis.Count - 1})", op.Sistema, op.DiametroMm, 0,
                                    new[] { M(term.Base, niveis[k - 1]), M(term.Base, niveis[k]) }));
                            foreach (var z in niveis)
                            {
                                int verticais = (z > niveis[0] + 1e-9 ? 1 : 0) + (z < niveis[^1] - 1e-9 ? 1 : 0);
                                int pontas = membros.Count(m => Math.Abs(m.A.CotaPontoM - z) < 1e-6);
                                int ramal = Math.Abs(z - zRamal) < 1e-6 && fatia.Count >= 2 ? 1 : 0;
                                if (verticais + pontas + ramal == 3) tesPares.Add(M(term.Base, z));
                            }
                        }
                    }
                    EmitirComPontes(pts3, fatia, zRamal, vaosPlano, M);
                    var limpo = Limpar3D(pts3);
                    if (limpo.Count < 2) continue;
                    string nome = term.Par == null ? a.Nome : $"{a.Nome} + {term.Par.A.Nome}";
                    string rot = partes > 1 ? $"{op.Sistema} - {nome} ({pIdx + 1}/{partes})" : $"{op.Sistema} - {nome}";
                    segmentos.Add(new SegmentoTracado(rot, op.Sistema, op.DiametroMm, 0, limpo, pIdx == 0 && term.Par == null ? a.Id : null));
                    sistemaRot++;
                }
            }

            // aparelho que fica no meio de um tronco (a árvore passa pelo conector dele) não ganha trecho próprio: o trecho seguinte nasce no
            // conector e leva o id dele (ponta livre aceita pelo auditor e ligada pelo Construtor); o anterior termina ali, no mesmo ponto
            var comTrecho = new HashSet<string>(segmentos.Where(sg => sg.AparelhoId != null).Select(sg => sg.AparelhoId!));
            foreach (var tm in termos)
            {
                if (comTrecho.Contains(tm.A.Id)) continue;
                int idx = segmentos.FindIndex(sg => sg.AparelhoId == null && sg.Pontos.Count >= 2 && sg.Rotulo.StartsWith(op.Sistema + " - ", StringComparison.Ordinal)
                    && !sg.Rotulo.Contains("prumada", StringComparison.Ordinal) && !sg.Rotulo.EndsWith("alimentação", StringComparison.Ordinal)
                    && Math.Sqrt((sg.Pontos[0].X - tm.A.X) * (sg.Pontos[0].X - tm.A.X) + (sg.Pontos[0].Y - tm.A.Y) * (sg.Pontos[0].Y - tm.A.Y)) <= 0.35);
                if (idx >= 0) { segmentos[idx] = segmentos[idx] with { AparelhoId = tm.A.Id }; comTrecho.Add(tm.A.Id); }
            }

            foreach (var seg in segmentos)
                foreach (var v in vaosPlano)
                    if (seg.Pontos.Any(q => Math.Abs(q.Z - v.ZPonteM) < 1e-9))
                    {
                        alertas.Add($"'{seg.Rotulo}': transpõe porta/janela por {(v.ZPonteM > zRamal ? "cima da verga" : "baixo do peitoril")}, na cota {(v.ZPonteM - cena.CotaPisoM).ToString("F2", PtBr)} m (subida/descida reta dentro da parede).");
                        break;
                    }
            alertas.Add($"Plano horizontal em {(zRamal - cena.CotaPisoM).ToString("F2", PtBr)} m acima do piso; {termos.Count} aparelho(s), {tes.Count} tê(s) em árvore.");
            return new PlanoDeTracado(segmentos, alertas, tes.Select(t => M(t, zRamal)).Concat(tesPares).ToList());
        }

        /// <summary>
        /// Ponto de utilização no plano local: na posição do pé da prumada ao longo da parede e na distância do conector até ela.
        /// Aparelho a mais de 0,30 m da parede (ponto de inserção no meio da peça): o ponto fica na face da parede (ponto de espera,
        /// ligação por flexível), como num projeto executivo, e não pendurado no meio do ambiente.
        /// </summary>
        private static Ponto2 PontoNaParede(Term t, double theta)
        {
            var fix = QuadroOrtogonal.ParaLocal(t.A.X, t.A.Y, theta);
            double perpFix = t.AlongU ? fix.V : fix.U, perpBase = t.AlongU ? t.Base.V : t.Base.U;
            double perp = perpFix;
            if (!t.SemParede && Math.Abs(perpFix - perpBase) > 0.30) perp = perpBase + Math.Sign(perpFix - perpBase) * (t.EspessuraM / 2 + 0.02);
            else if (!t.SemParede)
            {
                // Prumada dentro da parede e conector junto da face clicada: a perna horizontal até o pé ficava < 10 cm e o Revit não montava o
                // joelho (a prumada terminava "seca"). A ponta sai da parede, para o lado do aparelho, até o mínimo de perna de ponta (10 cm):
                // joelho no pé da prumada + trecho perpendicular à parede, para fora, onde o aparelho é ligado. Só alonga até 5 cm
                // (tolerância da ligação ao conector); conector bem dentro da parede não é deslocado.
                double perna = Math.Abs(perpFix - perpBase), falta = ComprimentoMinimoTrecho.MinimoPontaAparelhoM - perna;
                if (falta > 1e-9 && falta <= 0.05 && (perpFix - perpBase) * t.Sinal >= -1e-9)
                    perp = perpBase + t.Sinal * ComprimentoMinimoTrecho.MinimoPontaAparelhoM;
            }
            return t.AlongU ? new Ponto2(t.Base.U, perp) : new Ponto2(perp, t.Base.V);
        }

        private static List<Ponto3> Limpar3D(IEnumerable<Ponto3> pts)
            => GeometriaPolilinha.RemoverColineares(pts.Select(p => new Vetor3(p.X, p.Y, p.Z)).ToList(), removerRetornos: true)
                .Select(v => new Ponto3(v.X, v.Y, v.Z)).ToList();

        /// <summary>
        /// Prumadas de uma mesma parede ficam na MESMA linha (mediana) e espaçadas ao longo dela. Duas regras de construtibilidade:
        /// a perna do conector até a linha tem ao menos <see cref="OpcoesTracadoAF.PernaMinimaPontaM"/> (a linha entra na parede o necessário), e o
        /// deslocamento da prumada ao longo da parede é zero ou ao menos <see cref="OpcoesTracadoAF.PernaMinimaInternaM"/> (nada de "jogo" de poucos cm).
        /// </summary>
        private static void AlinharPrumadas(List<Term> termos, OpcoesTracadoAF op, double theta, double zPlano, List<string>? alertas = null)
        {
            double gap = Math.Max(op.EspacamentoMinimoPrumadasM, op.PernaMinimaInternaM);
            // aparelhos dos DOIS lados da mesma parede (ex.: vasos de banheiros geminados) dividem a mesma linha de prumadas e o
            // espaçamento ao longo dela; agrupar também pelo lado punha duas prumadas no mesmo ponto (tubos sobrepostos)
            foreach (var grupoOrient in termos.GroupBy(t => (t.AlongU, t.SemParede)))
            {
                var faixas = new List<List<Term>>();
                foreach (var t in grupoOrient.OrderBy(t => t.AlongU ? t.Proj.V : t.Proj.U))
                {
                    double coord = t.AlongU ? t.Proj.V : t.Proj.U;
                    var ult = faixas.Count > 0 ? faixas[^1][^1] : null;
                    if (ult != null && coord - (ult.AlongU ? ult.Proj.V : ult.Proj.U) <= op.ToleranciaMesmaParedeM) faixas[^1].Add(t);
                    else faixas.Add(new List<Term> { t });
                }
                foreach (var f in faixas)
                {
                    var coords = f.Select(t => t.AlongU ? t.Proj.V : t.Proj.U).OrderBy(x => x).ToList();
                    double mediana = coords.Count % 2 == 1 ? coords[coords.Count / 2] : (coords[coords.Count / 2 - 1] + coords[coords.Count / 2]) / 2.0;
                    var ordenados = f.OrderBy(t => t.AlongU ? t.Proj.U : t.Proj.V).ToList();

                    // posição real de cada conector, no quadro local: perpendicular à parede (perp) e ao longo dela (along)
                    var fix = ordenados.Select(t => QuadroOrtogonal.ParaLocal(t.A.X, t.A.Y, theta)).ToList();
                    var fixPerp = fix.Select((p, i) => ordenados[i].AlongU ? p.V : p.U).ToList();
                    var fixAlong = fix.Select((p, i) => ordenados[i].AlongU ? p.U : p.V).ToList();

                    if (!ordenados[0].SemParede && Math.Abs(op.OffsetLateralM) < 1e-9)
                    {
                        // Lado clicado: se todos os aparelhos da linha estão do MESMO lado da parede, o pé da prumada nunca cruza o EIXO
                        // (limite = eixo, no lado do clique), em vez da face oposta. Com o conector na face clicada de uma parede
                        // fina, a perna mínima (10-15 cm) levava o pé para a metade/face OPOSTA (ex.: −3,5 cm do eixo numa parede de 12 cm),
                        // isto é, o tubo saía do lado de fora do ambiente. Sem espaço para a perna mínima na metade clicada, a prumada
                        // fica no próprio eixo (dentro da parede) com perna curta: ela desce por dentro da parede, nunca à frente dela. Linha compartilhada por lados OPOSTOS (geminados) mantém
                        // o limite antigo (face oposta): uma única linha não pode estar dos dois lados.
                        bool ladoUnico = ordenados.All(t => t.Sinal == ordenados[0].Sinal);

                        // perna de ponta: a linha entra na parede até a distância mínima do conector mais próximo, de cada lado
                        double hi = double.PositiveInfinity, lo = double.NegativeInfinity;
                        for (int i = 0; i < ordenados.Count; i++)
                        {
                            // o pé da prumada nunca passa da face OPOSTA da parede (menos o cobrimento). A perna mínima (15 cm) em parede fina
                            // empurrava o pé para fora dela: o tubo corria na face externa. Se a parede não comporta a perna mínima, usa-se a
                            // mínima de ponta de aparelho (10 cm) e, em último caso, o limite da parede.
                            double axis = ordenados[i].AlongU ? ordenados[i].Proj.V : ordenados[i].Proj.U;
                            double meia = ladoUnico ? -MargemEixoM
                                        : ordenados[i].EspessuraM > 0.04 ? ordenados[i].EspessuraM / 2.0 - CobrimentoNaParedeM : double.PositiveInfinity;
                            bool semLugar = false;
                            if (ordenados[i].Sinal > 0)
                            {
                                double longe = axis - meia;                       // face oposta (lado negativo)
                                double h = fixPerp[i] - op.PernaMinimaPontaM;
                                if (h < longe)
                                {
                                    double h2 = fixPerp[i] - ComprimentoMinimoTrecho.MinimoPontaAparelhoM;
                                    if (h2 >= longe) h = h2;
                                    else if (ladoUnico) h = longe;   // prumada DENTRO da parede, no eixo (metade clicada): perna curta, nunca à frente nem atrás
                                    else semLugar = true;
                                }
                                if (semLugar) lo = Math.Max(lo, fixPerp[i] + op.PernaMinimaPontaM);   // à frente da parede, do lado do aparelho
                                else { hi = Math.Min(hi, h); lo = Math.Max(lo, longe); }
                            }
                            else
                            {
                                double longe = axis + meia;                       // face oposta (lado positivo)
                                double l = fixPerp[i] + op.PernaMinimaPontaM;
                                if (l > longe)
                                {
                                    double l2 = fixPerp[i] + ComprimentoMinimoTrecho.MinimoPontaAparelhoM;
                                    if (l2 <= longe) l = l2;
                                    else if (ladoUnico) l = longe;
                                    else semLugar = true;
                                }
                                if (semLugar) hi = Math.Min(hi, fixPerp[i] - op.PernaMinimaPontaM);
                                else { lo = Math.Max(lo, l); hi = Math.Min(hi, longe); }
                            }
                            // conector dentro da parede, sem espaço para a perna antes da face oposta: a perna vai para a FRENTE da parede, do
                            // lado do aparelho/clique, nunca para trás (o tubo iria para o lado oposto ao do ponto hidrossanitário)
                            if (semLugar) alertas?.Add($"'{ordenados[i].A.Nome}': o conector está dentro da parede ({ordenados[i].EspessuraM * 100:F0} cm); a perna mínima foi levada para a frente da parede, do lado do aparelho.");
                        }
                        mediana = lo <= hi ? Math.Clamp(mediana, lo, hi) : (lo + hi) / 2.0;
                    }

                    // pares geminados: um aparelho de cada lado da parede, na mesma posição (±0,10 m) — dividem a prumada com tê passante,
                    // como em obra (antes cada um tinha a sua, a 0,15 m da outra, e o segundo "deslizava" à frente da parede com dois joelhos)
                    var unidadeDe = Enumerable.Range(0, ordenados.Count).ToArray();
                    var alongUnidade = fixAlong.ToArray();
                    if (!ordenados[0].SemParede)
                        for (int i = 0; i < ordenados.Count; i++)
                        {
                            if (unidadeDe[i] != i || ordenados[i].Par != null) continue;
                            for (int j = i + 1; j < ordenados.Count; j++)
                            {
                                if (unidadeDe[j] != j || ordenados[j].Par != null || ordenados[j].Sinal == ordenados[i].Sinal) continue;
                                if (Math.Abs(fixAlong[j] - fixAlong[i]) > ToleranciaParM) continue;
                                double hi = ordenados[i].A.CotaPontoM, hj = ordenados[j].A.CotaPontoM, media = (fixAlong[i] + fixAlong[j]) / 2;
                                if ((hi - zPlano) * (hj - zPlano) > 1e-9)
                                {
                                    // os dois do mesmo lado do plano: UMA prumada com tê passante (o ramal pode passar reto pelo pé dela)
                                    unidadeDe[j] = i;
                                    ordenados[i].Par = ordenados[j]; ordenados[j].Par = ordenados[i]; ordenados[j].Lider = false;
                                    alongUnidade[i] = media;
                                }
                                else
                                {
                                    // no plano (ou um acima e outro abaixo dele): uma prumada para cada, simétricas em torno do ponto comum
                                    // (cada ponto desloca só meio espaçamento) — dividir o pé poria 4 tubos no mesmo ponto
                                    double meio = gap / 2;
                                    bool iPrimeiro = fixAlong[i] <= fixAlong[j];
                                    alongUnidade[i] = media + (iPrimeiro ? -meio : meio);
                                    alongUnidade[j] = media + (iPrimeiro ? meio : -meio);
                                    ordenados[i].Par = ordenados[j].Par = null;
                                }
                                break;
                            }
                        }
                    var unidades = Enumerable.Range(0, ordenados.Count).Where(i => unidadeDe[i] == i)
                        .Select(i => (Membros: Enumerable.Range(0, ordenados.Count).Where(k => unidadeDe[k] == i).ToList(), Along: alongUnidade[i]))
                        .OrderBy(u => u.Along).ToList();

                    // ao longo da parede: espaçamento mínimo entre prumadas e deslocamento zero ou ≥ mínimo em relação ao conector
                    var along = new double[unidades.Count];
                    for (int i = 0; i < unidades.Count; i++)
                    {
                        double alvo = unidades[i].Along;
                        if (i > 0 && alvo < along[i - 1] + gap) alvo = along[i - 1] + gap;
                        double desloc = alvo - unidades[i].Along;
                        if (desloc > 1e-3 && desloc < op.PernaMinimaInternaM) alvo = unidades[i].Along + op.PernaMinimaInternaM;
                        along[i] = alvo;
                    }
                    for (int u = 0; u < unidades.Count; u++)
                        foreach (int i in unidades[u].Membros)
                        {
                            var t = ordenados[i];
                            double perp = t.SemParede ? fixPerp[i] : mediana;   // sem parede: a prumada fica no próprio aparelho (nada de perna de poucos mm)
                            t.Base = t.AlongU ? new Ponto2(along[u], perp) : new Ponto2(perp, along[u]);
                        }
                }
            }
        }

        private static bool EhVao(ObstaculoCena o)
            => o.Categoria.Contains("Porta", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Janela", StringComparison.OrdinalIgnoreCase)
               || o.Categoria.Contains("Door", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Window", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Cota de transposição de um vão: acima da verga (MaxZ + folga + raio) se couber abaixo do forro/topo da parede; senão abaixo do
        /// peitoril (MinZ − folga − raio) se ficar acima do piso; senão o vão é intransponível (obstáculo).
        /// </summary>
        public static double? CotaDePonte(ObstaculoCena vao, CenaHidraulica cena, double raioTubo, OpcoesTracadoAF op)
        {
            const double margem = 0.10;
            double teto = cena.CotaForroM ?? cena.Paredes
                .Where(w => DistanciaCaixa(w, vao) < 0.30)
                .Select(w => w.ZMaxM).DefaultIfEmpty(cena.CotaPisoM + 2.60).Max();
            double acima = vao.MaxZ + op.FolgaVergaM + raioTubo;
            if (acima <= teto - margem + 1e-9) return acima;
            double abaixo = vao.MinZ - op.FolgaVergaM - raioTubo;
            if (abaixo >= cena.CotaPisoM + margem - 1e-9) return abaixo;
            return null;
        }

        private static double DistanciaCaixa(ParedeCena w, ObstaculoCena o)
        {
            double cx = Math.Clamp((o.MinX + o.MaxX) / 2, Math.Min(w.X1, w.X2), Math.Max(w.X1, w.X2));
            double cy = Math.Clamp((o.MinY + o.MaxY) / 2, Math.Min(w.Y1, w.Y2), Math.Max(w.Y1, w.Y2));
            double dx = Math.Max(Math.Max(o.MinX - cx, 0), cx - o.MaxX), dy = Math.Max(Math.Max(o.MinY - cy, 0), cy - o.MaxY);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Polilinha do plano → 3D. Cada trecho que atravessa um vão transponível vira: plano → sobe reto na borda do vão → corre na
        /// cota da ponte → desce reto na outra borda → plano. As bordas são as do vão expandido pela folga: a subida fica fora do vão.
        /// </summary>
        private static void EmitirComPontes(List<Ponto3> dst, List<Ponto2> fatia, double zRamal, List<VaoPlano> vaos, Func<Ponto2, double, Ponto3> m)
        {
            for (int i = 0; i < fatia.Count; i++)
            {
                if (i == 0) { dst.Add(m(fatia[0], zRamal)); continue; }
                var a = fatia[i - 1]; var b = fatia[i];
                var cortes = new List<(double T0, double T1, double Z)>();
                foreach (var v in vaos)
                    if (IntervaloDentro(a, b, v.Retangulo) is (double t0, double t1)) cortes.Add((t0, t1, v.ZPonteM));
                foreach (var (t0, t1, z) in cortes.OrderBy(c => c.T0))
                {
                    var p0 = new Ponto2(a.U + (b.U - a.U) * t0, a.V + (b.V - a.V) * t0);
                    var p1 = new Ponto2(a.U + (b.U - a.U) * t1, a.V + (b.V - a.V) * t1);
                    dst.Add(m(p0, zRamal)); dst.Add(m(p0, z)); dst.Add(m(p1, z)); dst.Add(m(p1, zRamal));
                }
                dst.Add(m(b, zRamal));
            }
        }

        /// <summary>Intervalo paramétrico (t0, t1) ⊂ [0, 1] em que o trecho ortogonal a→b está no interior do retângulo; null se não entra.</summary>
        internal static (double, double)? IntervaloDentro(Ponto2 a, Ponto2 b, Retangulo2 r)
        {
            double t0 = 0, t1 = 1;
            bool Clip(double p0, double d, double lo, double hi)
            {
                if (Math.Abs(d) < 1e-12) return p0 > lo + 1e-9 && p0 < hi - 1e-9;
                double ta = (lo - p0) / d, tb = (hi - p0) / d;
                if (ta > tb) (ta, tb) = (tb, ta);
                t0 = Math.Max(t0, ta); t1 = Math.Min(t1, tb);
                return t1 - t0 > 1e-9;
            }
            if (!Clip(a.U, b.U - a.U, r.MinU, r.MaxU) || !Clip(a.V, b.V - a.V, r.MinV, r.MaxV)) return null;
            return (t0, t1);
        }

        /// <summary>Dois aparelhos de lados opostos da parede com posições ao longo dela até esta distância dividem a prumada (m).</summary>
        private const double ToleranciaParM = 0.10;

        private static bool Igual(Ponto2 a, Ponto2 b) => Math.Abs(a.U - b.U) < 1e-6 && Math.Abs(a.V - b.V) < 1e-6;

        private static bool SobreSegmento(Ponto2 a, Ponto2 b, Ponto2 p)
        {
            if (Math.Abs(a.U - b.U) < 1e-6) return Math.Abs(p.U - a.U) < 1e-6 && p.V > Math.Min(a.V, b.V) + 1e-6 && p.V < Math.Max(a.V, b.V) - 1e-6;
            if (Math.Abs(a.V - b.V) < 1e-6) return Math.Abs(p.V - a.V) < 1e-6 && p.U > Math.Min(a.U, b.U) + 1e-6 && p.U < Math.Max(a.U, b.U) - 1e-6;
            return false;
        }

        /// <summary>
        /// Em cada ponto onde se encontram trechos do plano (mais a prumada/coluna vertical e a perna do aparelho no plano, quando há):
        /// no máximo 3 tubos; com 3, dois deles alinhados (tê de corrida reta); com um vertical e 2 no plano, os 2 alinhados. E nenhum
        /// pedaço entre duas conexões menor que o mínimo.
        /// </summary>
        private static bool ConexoesMontaveis(List<List<Ponto2>> polis, List<Ponto2> verticais, List<(Ponto2 Base, Ponto2 Ponta)> stubs, double minimo)
        {
            var dirs = new Dictionary<(long, long), List<(double, double)>>();
            (long, long) K(Ponto2 p) => ((long)Math.Round(p.U * 1e5), (long)Math.Round(p.V * 1e5));
            void Add(Ponto2 p, Ponto2 q)
            {
                double du = q.U - p.U, dv = q.V - p.V, l = Math.Sqrt(du * du + dv * dv);
                if (l < 1e-9) return;
                if (!dirs.TryGetValue(K(p), out var lst)) dirs[K(p)] = lst = new List<(double, double)>();
                if (!lst.Any(d => Math.Abs(d.Item1 - du / l) < 1e-6 && Math.Abs(d.Item2 - dv / l) < 1e-6)) lst.Add((du / l, dv / l));
            }
            foreach (var pl in polis)
                for (int i = 1; i < pl.Count; i++)
                {
                    Add(pl[i - 1], pl[i]); Add(pl[i], pl[i - 1]);
                    double len = Math.Abs(pl[i].U - pl[i - 1].U) + Math.Abs(pl[i].V - pl[i - 1].V);
                    // pedaço curto só conta entre dois pontos que são conexões (curva, junção, pé)
                    if (len < minimo - 1e-6 && i > 1 && i < pl.Count - 1) return false;
                }
            foreach (var (b, pt) in stubs) Add(b, pt);
            var vert = new HashSet<(long, long)>(verticais.Select(K));
            foreach (var (k, lst) in dirs)
            {
                int n = lst.Count + (vert.Contains(k) ? 1 : 0);
                if (n > 3) return false;
                bool alinhados = lst.Count >= 2 && lst.Any(a => lst.Any(b => a.Item1 * b.Item1 + a.Item2 * b.Item2 < -0.999));
                if (n == 3 && !alinhados) return false;
            }
            return true;
        }

        /// <summary>Toda ponta de ramo (exceto na raiz) ainda cai sobre outro ramo.</summary>
        private static bool JuncoesIntactas(IReadOnlyList<List<Ponto2>> polis, Ponto2 raiz)
        {
            for (int k = 0; k < polis.Count; k++)
            {
                var poli = polis[k];
                if (poli.Count < 2) continue;
                var j = poli[^1];
                if (Igual(j, raiz)) continue;
                bool ok = false;
                for (int h = 0; h < polis.Count && !ok; h++)
                {
                    if (h == k) continue;
                    var host = polis[h];
                    for (int s = 0; s < host.Count && !ok; s++)
                        ok = Igual(host[s], j) || (s + 1 < host.Count && SobreSegmento(host[s], host[s + 1], j));
                }
                if (!ok) return false;
            }
            return true;
        }
    }
}
