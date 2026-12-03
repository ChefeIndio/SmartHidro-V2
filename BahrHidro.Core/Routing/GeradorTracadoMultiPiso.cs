using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    /// <summary>Como o ponto da caixa d'água foi definido.</summary>
    public enum OrigemPontoCaixa { Automatico, CaixaExistente, PontoClicado }

    /// <summary>Saída da caixa d'água (m, coordenadas do projeto). Z = cota do eixo da saída/barrilete.</summary>
    public sealed record PontoCaixaAgua(double X, double Y, double Z, OrigemPontoCaixa Origem = OrigemPontoCaixa.Automatico, string? Descricao = null);

    /// <summary>Distribuição vertical entre pavimentos (NBR 5626).</summary>
    public enum ModoDistribuicaoVertical
    {
        /// <summary>Pavimentos alinhados em planta (tolerância 0,15 m) → coluna única; deslocados → colunas independentes.</summary>
        Automatico,
        /// <summary>O barrilete divide o fluxo logo após o registro geral: uma coluna por pavimento, cada uma com seu registro.</summary>
        RamificacaoNoBarrilete,
        /// <summary>Uma coluna desce pelo shaft e deriva por tê + registro de gaveta em cada pavimento intermediário.</summary>
        ColunaCompartilhadaDerivacao
    }

    public sealed class OpcoesMultiPiso
    {
        public PontoCaixaAgua? Caixa { get; init; }
        public ModoDistribuicaoVertical Modo { get; init; } = ModoDistribuicaoVertical.Automatico;
        /// <summary>Cota do barrilete (m). Padrão: Z da caixa; sem caixa, último piso + <see cref="AlturaBarrileteSobreUltimoPisoM"/>.</summary>
        public double? CotaBarrileteM { get; init; }
        public double AlturaBarrileteSobreUltimoPisoM { get; init; } = 2.60;
        public double ToleranciaAlinhamentoM { get; init; } = 0.15;
        public double TolerarMesmoPavimentoM { get; init; } = 1.00;
        public OpcoesTracadoAF Af { get; init; } = new();
        public double DiametroBarrileteMm { get; init; } = 40.0;
        public double DiametroColunaMm { get; init; } = 32.0;
        public double SaidaCaixaM { get; init; } = 0.50;
        public double SuspiroAlturaM { get; init; } = 0.40;
        public double DiametroSuspiroMm { get; init; } = 50.0;
        public double AfastamentoColunasM { get; init; } = 0.16;
        /// <summary>Registro de gaveta da coluna abaixo do barrilete (m): longe o bastante do joelho/tê do topo e da redução para caber a peça.</summary>
        public double RegistroAbaixoDoBarrileteM { get; init; } = 0.50;
        /// <summary>Altura de operação do registro de gaveta do ambiente acima do piso (m), como nos projetos executivos.</summary>
        public double AlturaRegistroGavetaM { get; init; } = 1.80;
        /// <summary>Cada ambiente (aparelhos encadeados a menos de <see cref="DistanciaAmbienteM"/>) tem a sua descida e o seu registro.</summary>
        public bool DescidaPorAmbiente { get; init; } = true;
        public double DistanciaAmbienteM { get; init; } = 1.80;
        /// <summary>Plano do ramal por ambiente (padrão da prancha): banheiro baixo; cozinha/lavanderia na altura dos pontos.</summary>
        public bool PlanoPorAmbiente { get; init; } = true;
        public double AlturaRamalBanheiroM { get; init; } = 0.30;
    }

    public sealed record PavimentoResumo(string Nome, double CotaPisoM, double CotaRamalM, double ShaftX, double ShaftY, int Aparelhos, int ValvulasDescarga);

    public sealed record ResultadoMultiPiso(
        PlanoDeTracado Plano, bool Terreo, ModoDistribuicaoVertical ModoAdotado, PontoCaixaAgua Caixa, double CotaBarrileteM,
        IReadOnlyList<PavimentoResumo> Pavimentos);

    /// <summary>
    /// Cérebro do traçado vertical: Caixa d'água → saída (registro geral + suspiro) → barrilete → colunas → Piso 2 (se existir) → Piso 1.
    /// A distribuição horizontal de cada pavimento continua no <see cref="GeradorTracadoAguaFria"/>; aqui só nascem barrilete, colunas,
    /// derivações e registros. Válvula de descarga: sempre coluna exclusiva a partir do barrilete (nunca da coluna compartilhada).
    /// Ordem dos segmentos = ordem de fluxo (caixa → barrilete → coluna → pavimentos), a mesma da numeração Tubo 01, 02…
    /// </summary>
    public static class GeradorTracadoMultiPiso
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        private sealed class Piso
        {
            public string Nome = "";
            public double Cota;
            public double Ramal;
            public double SX, SY;
            public List<AparelhoCena> Outros = new();
            public List<AparelhoCena> Vds = new();
            public List<double> PlanosVd = new();
            public int Total => Outros.Count + Vds.Count;
        }

        private sealed class Parada
        {
            public double X, Y;
            public List<Piso> Pisos = new();        // coluna compartilhada/individual (do topo para baixo)
            public AparelhoCena? Vd;                // coluna exclusiva de válvula de descarga
            public Piso? PisoDoVd;
            public double NX, NY;                   // VD: normal da parede (da coluna para o vaso); zero = sem parede
            public bool PernaNaParede = true;       // VD: perna até o vaso dentro da parede (senão, à frente dela)
        }

        public static ResultadoMultiPiso Gerar(CenaHidraulica cena, OpcoesMultiPiso? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) throw new ArgumentException("Nenhum aparelho na cena.", nameof(cena));
            op ??= new OpcoesMultiPiso();
            var alertas = new List<string>();
            // ambientes sem aparelho (circulação, dormitório, sacada) não recebem coluna nem ramal
            cena = cena with { Ambientes = GeometriaAmbiente.MarcarHidraulicos(cena.Ambientes, cena.Aparelhos) };

            // ---------- pavimentos (do mais alto ao mais baixo)
            var pisos = AgruparPisos(cena, op);
            // um pavimento pode ter vários ambientes (banheiros, cozinha, lavanderia), cada um com a sua descida: o nome vem da cota
            var cotasDistintas = pisos.Select(p => Math.Round(p.Cota, 2)).Distinct().OrderBy(c => c).ToList();
            foreach (var p in pisos) p.Nome = $"Piso {cotasDistintas.IndexOf(Math.Round(p.Cota, 2)) + 1}";
            bool terreo = cotasDistintas.Count == 1;

            // ---------- caixa e barrilete
            double somaPeso = 0, cx = 0, cy = 0;
            foreach (var p in pisos) { double w = Math.Max(0.1, p.Outros.Concat(p.Vds).Sum(a => a.Peso)); somaPeso += w; cx += p.SX * w; cy += p.SY * w; }
            PontoCaixaAgua caixa = op.Caixa ?? new PontoCaixaAgua(cx / somaPeso, cy / somaPeso,
                op.CotaBarrileteM ?? pisos.Max(p => p.Cota) + op.AlturaBarrileteSobreUltimoPisoM, OrigemPontoCaixa.Automatico,
                "centro de carga dos shafts, na cota do barrilete");
            double zb = op.CotaBarrileteM ?? caixa.Z;
            double ramalTopo = pisos.Max(p => p.Ramal) + op.Af.DegrauCotaColunaM * (pisos.Max(p => p.Vds.Count) + 1);
            if (zb < ramalTopo + 0.50)
            {
                alertas.Add($"Cota do barrilete ({zb.ToString("F2", PtBr)} m) abaixo do ramal mais alto + 0,50 m: ajustada para {(ramalTopo + 0.50).ToString("F2", PtBr)} m. Confira o nível da caixa d'água.");
                zb = ramalTopo + 0.50;
            }
            caixa = caixa with { Z = zb };
            alertas.Add(caixa.Origem switch
            {
                OrigemPontoCaixa.PontoClicado => $"Caixa d'água: ponto definido pelo usuário ({caixa.X.ToString("F2", PtBr)}; {caixa.Y.ToString("F2", PtBr)}; {zb.ToString("F2", PtBr)}).",
                OrigemPontoCaixa.CaixaExistente => $"Caixa d'água existente usada como origem ({caixa.Descricao ?? "família do projeto"}).",
                _ => $"Caixa d'água posicionada automaticamente em ({caixa.X.ToString("F2", PtBr)}; {caixa.Y.ToString("F2", PtBr)}; {zb.ToString("F2", PtBr)}) — centro de carga sobre os shafts."
            });

            // ---------- colunas: quem divide coluna com quem
            var paradas = new List<Parada>();
            var comRamal = pisos.Where(p => p.Outros.Count > 0).ToList();
            ModoDistribuicaoVertical adotado;
            if (comRamal.Count > 0)
            {
                var grupos = new List<List<Piso>>();
                if (op.Modo == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao)
                {
                    // coluna única: o maior ambiente de cada pavimento; os demais ambientes têm descida própria
                    var principais = comRamal.GroupBy(p => p.Nome).Select(g => g.OrderByDescending(x => x.Outros.Count).First()).ToList();
                    grupos.Add(principais);
                    grupos.AddRange(comRamal.Except(principais).Select(p => new List<Piso> { p }));
                }
                else if (op.Modo == ModoDistribuicaoVertical.RamificacaoNoBarrilete) grupos.AddRange(comRamal.Select(p => new List<Piso> { p }));
                else
                    foreach (var p in comRamal)
                    {
                        var g = grupos.FirstOrDefault(x => Dist(x[0].SX, x[0].SY, p.SX, p.SY) <= op.ToleranciaAlinhamentoM);
                        if (g != null) g.Add(p); else grupos.Add(new List<Piso> { p });
                    }
                grupos = SepararPisosForaDeAmbienteHidraulico(grupos, pisos, cena.Ambientes, alertas);
                adotado = grupos.Any(g => g.Count > 1) ? ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao : ModoDistribuicaoVertical.RamificacaoNoBarrilete;
                foreach (var g in grupos)
                {
                    if (op.Modo == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao && g.Skip(1).Any(p => Dist(g[0].SX, g[0].SY, p.SX, p.SY) > op.ToleranciaAlinhamentoM))
                        alertas.Add("Coluna única pedida com pavimentos deslocados em planta: a derivação de cada piso corre na horizontal a partir do shaft do piso mais alto.");
                    paradas.Add(new Parada { X = g[0].SX, Y = g[0].SY, Pisos = g });
                }
            }
            else adotado = op.Modo;

            // duas colunas compartilhadas nunca no mesmo eixo (ex.: ramificação forçada em pavimentos alinhados)
            for (int i = 1; i < paradas.Count; i++)
            {
                int guarda = 0;
                while (guarda++ < 40 && paradas.Take(i).Any(o => Dist(o.X, o.Y, paradas[i].X, paradas[i].Y) < Math.Max(op.AfastamentoColunasM, 0.30) - 1e-9))
                    paradas[i].X += Math.Max(op.AfastamentoColunasM, 0.30);
            }

            if (terreo) adotado = ModoDistribuicaoVertical.Automatico;
            alertas.Add(terreo
                ? "Casa térrea: Caixa d'água → Barrilete → Coluna → Piso 1, sem etapa intermediária."
                : $"Distribuição vertical: {(adotado == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao ? "coluna única com derivação em tê + registro de gaveta em cada pavimento" : "colunas independentes a partir do barrilete, cada uma com seu registro de gaveta")} (pedido: {op.Modo}).");

            // ---------- segmentos
            var segs = new List<SegmentoTracado>();
            var tes = new List<Ponto3>();
            var regs = new List<RegistroPlano>();

            // 1ª coluna compartilhada (a mais perto da caixa): à frente da saída (≥ 0,30 m) e alinhada a ela (desvio lateral zero ou ≥ 0,10 m)
            if (paradas.Count > 0)
            {
                var alvoC = paradas.OrderBy(q => Dist(caixa.X, caixa.Y, q.X, q.Y)).First();
                var (cdx, cdy) = EixoDominante(alvoC.X - caixa.X, alvoC.Y - caixa.Y, cena);
                var piso0 = alvoC.Pisos[0];
                var (ax, ay, ok) = GeradorTracadoAguaFria.AncorarNoTronco(cena with { Aparelhos = piso0.Outros, CotaPisoM = piso0.Cota }, ComPlanoFixo(op.Af, piso0.Ramal, 0.0), alvoC.X, alvoC.Y,
                    (x, y) => AceitaParada(x, y, caixa.X, caixa.Y, cdx, cdy, 0.30) && paradas.Where(o => !ReferenceEquals(o, alvoC)).All(o => Dist(o.X, o.Y, x, y) >= 0.30 - 1e-9)
                              && !NoVao(cena, x, y, alvoC.Pisos.Min(pp => pp.Ramal), zb, op.DiametroColunaMm));
                if (ok) { alvoC.X = ax; alvoC.Y = ay; }
            }

            // colunas compartilhadas e ramais dos pavimentos primeiro: as colunas de descarga são postas depois, desviando do que já existe
            var porParada = new Dictionary<Parada, (List<SegmentoTracado> Segs, List<Ponto3> Tes, List<RegistroPlano> Regs)>();
            foreach (var q in paradas)
            {
                var item = (Segs: new List<SegmentoTracado>(), Tes: new List<Ponto3>(), Regs: new List<RegistroPlano>());
                // as colunas das outras paradas que atravessam os pavimentos desta são obstáculos para os ramais dela
                var outrasColunas = paradas.Where(o => !ReferenceEquals(o, q)).Select(o =>
                {
                    double r = op.DiametroColunaMm / 2000.0 + 0.02;
                    return new ObstaculoCena("Coluna", o.X - r, o.X + r, o.Y - r, o.Y + r, o.Pisos.Min(x => x.Ramal), zb);
                }).ToList();
                ColunaDePisos(q, new Ponto3(q.X, q.Y, zb), zb, op, cena with { Obstaculos = cena.Obstaculos.Concat(outrasColunas).ToList() },
                    item.Segs, item.Tes, item.Regs, alertas);
                porParada[q] = item;
            }

            // ---------- válvula de descarga: coluna exclusiva DENTRO da parede atrás do próprio vaso, a partir do barrilete.
            // Antes as colunas eram afastadas só em X a partir do shaft (alternando lados): em banheiros geminados a coluna de um vaso
            // caía do lado do outro e o tubo atravessava a parede passando sobre o conector vizinho. Agora cada candidato é testado em 3D
            // contra os ramais já traçados de TODOS os pavimentos (a coluna atravessa os de cima) e contra as outras descargas.
            var ocupacao = porParada.Values.SelectMany(v => v.Segs).SelectMany(Pecas).ToList();
            foreach (var p in pisos)
                foreach (var vd in p.Vds)
                {
                    var (sx, sy, nx, ny, naParede) = PosicaoColunaDescarga(vd, p, cena, op, paradas, ocupacao, zb, alertas);
                    var nova = new Parada { X = sx, Y = sy, Vd = vd, PisoDoVd = p, NX = nx, NY = ny, PernaNaParede = naParede };
                    paradas.Add(nova);
                    var item = (Segs: new List<SegmentoTracado>(), Tes: new List<Ponto3>(), Regs: new List<RegistroPlano>());
                    ColunaDescarga(nova, new Ponto3(sx, sy, zb), zb, op, cena, item.Segs, item.Regs, alertas);
                    porParada[nova] = item;
                    ocupacao.AddRange(item.Segs.SelectMany(Pecas));
                }

            // saída da caixa: registro geral antes da distribuição; sentido para a coluna mais próxima, sem passar sobre nenhuma coluna
            var alvo0 = paradas.OrderBy(q => Dist(caixa.X, caixa.Y, q.X, q.Y)).First();
            var (dx, dy) = EixoDominante(alvo0.X - caixa.X, alvo0.Y - caixa.Y, cena);
            double along0 = (alvo0.X - caixa.X) * dx + (alvo0.Y - caixa.Y) * dy;
            double saidaM = Math.Max(SaidaMinimaM, Math.Min(op.SaidaCaixaM, along0 - ComprimentoMinimoTrecho.MinimoM));
            bool CorredorLivre(double ex, double ey, double l) => paradas.All(q =>
            {
                double a = (q.X - caixa.X) * ex + (q.Y - caixa.Y) * ey, lat = Math.Abs(-(q.X - caixa.X) * ey + (q.Y - caixa.Y) * ex);
                return lat >= 0.10 || a < -0.05 || a > l + ComprimentoMinimoTrecho.MinimoM;
            });
            if (!CorredorLivre(dx, dy, saidaM))
                foreach (var (ex, ey) in new[] { (-dy, dx), (dy, -dx), (-dx, -dy) })
                    if (CorredorLivre(ex, ey, SaidaMinimaM)) { dx = ex; dy = ey; saidaM = SaidaMinimaM; break; }
            var c = new Ponto3(caixa.X, caixa.Y, zb);
            var h0 = new Ponto3(caixa.X + dx * saidaM, caixa.Y + dy * saidaM, zb);
            segs.Add(new SegmentoTracado("Barrilete - saída da caixa d'água", op.Af.Sistema, op.DiametroBarrileteMm, 0, new[] { c, h0 }));
            regs.Add(new RegistroPlano("Registro de gaveta geral - saída da caixa d'água", "gaveta", new Ponto3(caixa.X + dx * saidaM / 2, caixa.Y + dy * saidaM / 2, zb)));

            // barrilete em árvore (saída da caixa → topos das colunas), na cota do barrilete
            var ids = paradas.Select((q, k) => ($"col{k}", q.X, q.Y)).ToList();
            var barrilete = RotearBarrileteNoQuadro(h0, ids, (c.X, c.Y), AnguloDoPredio(cena));
            int nTrecho = 0;
            foreach (var t in barrilete.Trechos)
                segs.Add(new SegmentoTracado($"Barrilete - trecho {++nTrecho}", op.Af.Sistema, op.DiametroBarrileteMm, 0, t));
            tes.AddRange(barrilete.Tes);
            foreach (var id in barrilete.NaoLigadas)
            {
                var q = paradas[int.Parse(id.Substring(3), CultureInfo.InvariantCulture)];
                alertas.Add($"Barrilete: a coluna em ({q.X.ToString("F2", PtBr)}; {q.Y.ToString("F2", PtBr)}) ficou sem caminho; ligue-a manualmente.");
            }

            // colunas na ordem em que o barrilete chega a elas (= ordem de fluxo, a da numeração Tubo 01, 02…)
            int Ordem(Parada q)
            {
                for (int k = 0; k < barrilete.Trechos.Count; k++)
                    if (barrilete.Trechos[k].Any(p => Math.Abs(p.X - q.X) < 1e-6 && Math.Abs(p.Y - q.Y) < 1e-6)) return k;
                return int.MaxValue;
            }
            foreach (var q in paradas.OrderBy(Ordem).ThenBy(q => Dist(h0.X, h0.Y, q.X, q.Y)).ToList())
            {
                var (ss, tt, rr) = porParada[q];
                segs.AddRange(ss); tes.AddRange(tt); regs.AddRange(rr);
            }

            // suspiro da caixa (fora da rede pressurizada, sistema próprio)
            var s0 = new Ponto3(caixa.X - dy * 0.15, caixa.Y + dx * 0.15, zb + 0.30);
            segs.Add(new SegmentoTracado("Suspiro da caixa d'água", "Ventilação", op.DiametroSuspiroMm, 0,
                new[] { s0, new Ponto3(s0.X, s0.Y, s0.Z + op.SuspiroAlturaM) }));
            alertas.Add($"Suspiro/ventilação DN {op.DiametroSuspiroMm.ToString("F0", PtBr)} mm ao lado da saída: ligue-o ao topo da caixa d'água e termine com tela anti-inseto.");

            // comprimento mínimo de 0,15 m e rótulos
            var finais = new List<SegmentoTracado>();
            foreach (var s in segs)
            {
                var pts = ComprimentoMinimoTrecho.Garantir(s.Pontos);
                if (pts.Count < 2) continue;
                int curtas = ComprimentoMinimoTrecho.ViolacoesComPontaDeAparelho(pts, s.AparelhoId != null).Count;
                if (curtas > 0) alertas.Add($"'{s.Rotulo}': {curtas} perna(s) < 0,15 m que não puderam ser alongadas sem mover as pontas.");
                finais.Add(s with { Pontos = pts });
            }

            var resumo = pisos.GroupBy(p => p.Nome).Select(g => g.OrderByDescending(x => x.Total).First())
                .OrderByDescending(p => p.Cota)
                .Select(p => new PavimentoResumo(p.Nome, p.Cota, p.Ramal, p.SX, p.SY, pisos.Where(x => x.Nome == p.Nome).Sum(x => x.Total), pisos.Where(x => x.Nome == p.Nome).Sum(x => x.Vds.Count))).ToList();
            return new ResultadoMultiPiso(new PlanoDeTracado(finais, alertas, tes, null, regs), terreo, adotado, caixa, zb, resumo);
        }

        // ------------------------------------------------------------------ colunas

        private static void ColunaDePisos(Parada q, Ponto3 topo, double zb, OpcoesMultiPiso op, CenaHidraulica cena,
            List<SegmentoTracado> segs, List<Ponto3> tes, List<RegistroPlano> regs, List<string> alertas)
        {
            var pisos = q.Pisos; // do topo para baixo
            double zRegistro = zb - op.RegistroAbaixoDoBarrileteM;
            string tipo = pisos.Count > 1 ? "Coluna compartilhada" : $"Coluna {pisos[0].Nome}";
            // coluna de um pavimento: registro de gaveta à altura de operação (1,80 m do piso), na entrada do ambiente, quando a coluna passa por ela;
            // senão (ramal pelo forro ou coluna compartilhada), logo abaixo do barrilete
            double zOperacao = pisos[0].Cota + op.AlturaRegistroGavetaM;
            double zReg;
            if (pisos.Count == 1 && EhBanheiro(pisos[0]) && zb - pisos[0].Ramal >= 0.60)
                zReg = pisos[0].Ramal + 0.15;                 // banheiro: na descida, logo acima do ramal (padrão da prancha: sob o lavatório)
            else if (pisos.Count == 1 && zOperacao > pisos[0].Ramal + 0.15 && zOperacao < zb - 0.30)
                zReg = zOperacao;                             // cozinha/lavanderia: 1,80 m, na descida
            else zReg = Math.Max(zRegistro, pisos[0].Ramal + 0.30);
            regs.Add(new RegistroPlano($"Registro de gaveta - {tipo}", "gaveta", new Ponto3(q.X, q.Y, zReg)));

            double zAtual = zb;
            for (int i = 0; i < pisos.Count; i++)
            {
                var p = pisos[i];
                bool ultimo = i == pisos.Count - 1;
                var tee = new Ponto3(q.X, q.Y, p.Ramal);
                string rotulo = pisos.Count == 1 ? $"Coluna AF - {p.Nome}" : $"Coluna AF - até {p.Nome}";
                segs.Add(new SegmentoTracado(rotulo, op.Af.Sistema, op.DiametroColunaMm, 0, new[] { new Ponto3(q.X, q.Y, zAtual), tee }));
                zAtual = p.Ramal;

                // ramal do pavimento, a partir do pé da coluna / tê de derivação
                var (ex, ey) = EixoDominante(Media(p.Outros, a => a.X) - q.X, Media(p.Outros, a => a.Y) - q.Y, cena);
                var origem = new OrigemCena($"Coluna {p.Nome}", q.X, q.Y, p.Ramal, ex, ey);
                var cenaPiso = cena with { Aparelhos = p.Outros, CotaPisoM = p.Cota, Origem = origem };
                var plano = GeradorTracadoAguaFria.Gerar(cenaPiso, ComPlanoFixo(op.Af, p.Ramal, 0.0));
                foreach (var s in plano.Segmentos) segs.Add(s with { Rotulo = $"{p.Nome} - {s.Rotulo}" });
                tes.AddRange(plano.PontosDeTe);
                regs.AddRange(plano.Registros);
                foreach (var a in plano.Alertas) alertas.Add($"{p.Nome}: {a}");

                if (!ultimo)
                {
                    tes.Add(tee);
                    regs.Add(new RegistroPlano($"Registro de gaveta - derivação {p.Nome}", "gaveta",
                        new Ponto3(q.X + ex * Math.Min(0.10, op.Af.DistanciaSaidaOrigemM / 2), q.Y + ey * Math.Min(0.10, op.Af.DistanciaSaidaOrigemM / 2), p.Ramal)));
                }
            }
        }

        private static void ColunaDescarga(Parada q, Ponto3 topo, double zb, OpcoesMultiPiso op, CenaHidraulica cena,
            List<SegmentoTracado> segs, List<RegistroPlano> regs, List<string> alertas)
        {
            var p = q.PisoDoVd!; var vd = q.Vd!;
            double dn = Math.Max(op.DiametroColunaMm, Math.Max(op.Af.DiametroValvulaDescargaMm, RegraDescarga.DnMinimoValvulaMm));
            double zPe = vd.CotaPontoM;
            string nomeColuna = $"Descarga exclusiva - coluna {vd.Nome} ({p.Nome})";
            double zReg = Math.Max(zb - op.RegistroAbaixoDoBarrileteM, zPe + 0.30);

            if (Dist(q.X, q.Y, vd.X, vd.Y) < 0.05)
            {
                // a coluna desce direto sobre o ponto da válvula de descarga: um único tubo vertical
                segs.Add(new SegmentoTracado(nomeColuna, op.Af.Sistema, dn, 0, new[] { new Ponto3(vd.X, vd.Y, zb), new Ponto3(vd.X, vd.Y, zPe) }, vd.Id));
                regs.Add(new RegistroPlano($"Registro de gaveta exclusivo - {vd.Nome}", "gaveta", new Ponto3(vd.X, vd.Y, zReg), vd.Id));
                alertas.Add($"NBR 5626: '{vd.Nome}' ({p.Nome}) tem coluna exclusiva DN {dn.ToString("F0", PtBr)} mm direto do barrilete até o ponto da válvula, com registro de gaveta próprio.");
                return;
            }

            // coluna na parede atrás do vaso, do barrilete até a altura do ponto; daí uma perna curta até o conector (no máximo uma curva no plano)
            var pe = new Ponto3(q.X, q.Y, zPe);
            segs.Add(new SegmentoTracado(nomeColuna, op.Af.Sistema, dn, 0, new[] { new Ponto3(q.X, q.Y, zb), pe }));
            regs.Add(new RegistroPlano($"Registro de gaveta exclusivo - {vd.Nome}", "gaveta", new Ponto3(q.X, q.Y, zReg), vd.Id));

            var c = new Ponto3(vd.X, vd.Y, zPe);
            List<Ponto3> pts;
            if (Math.Abs(q.NX) + Math.Abs(q.NY) > 1e-9) pts = PernaDescarga(c, pe, q.NX, q.NY, q.PernaNaParede);
            else
            {
                pts = new List<Ponto3> { c };
                if (Math.Abs(vd.X - q.X) > 1e-3 && Math.Abs(vd.Y - q.Y) > 1e-3) pts.Add(new Ponto3(q.X, vd.Y, zPe));
                pts.Add(pe);
            }
            segs.Add(new SegmentoTracado($"{p.Nome} - Descarga exclusiva - {vd.Nome}", op.Af.Sistema, dn, 0, pts, vd.Id));
            alertas.Add($"NBR 5626: '{vd.Nome}' ({p.Nome}) tem coluna exclusiva DN {dn.ToString("F0", PtBr)} mm direto do barrilete, na parede atrás do vaso, com registro de gaveta próprio, sem dividir coluna com outro ponto.");
        }

        /// <summary>
        /// Ponto da coluna exclusiva da válvula de descarga: no eixo da parede atrás do vaso, na projeção do conector ou deslocado ao longo
        /// da parede (deslocamento zero ou ≥ 0,15 m). Cada candidato é testado em 3D contra o que já ocupa a parede — prumadas e pernas dos
        /// demais aparelhos, o ramal do pavimento, a coluna compartilhada e as outras colunas de descarga com suas pernas — e só é aceito
        /// se nada passar a menos de 1 cm entre as superfícies dos tubos. A perna até o vaso corre dentro da parede (preferida) ou, se
        /// cruzar algo, à frente dela.
        /// </summary>
        private static (double X, double Y, double NX, double NY, bool NaParede) PosicaoColunaDescarga(AparelhoCena vd, Piso p, CenaHidraulica cena, OpcoesMultiPiso op,
            List<Parada> paradas, List<(Ponto3 A, Ponto3 B, double R)> ocupacao, double zb, List<string> alertas)
        {
            var paredes = cena.Paredes.Where(w => w.ZMaxM >= p.Cota && w.ZMinM <= p.Cota + 1.5).ToList();
            var proj = ProjetorParede.Projetar(vd.X, vd.Y, vd.CotaPontoM, paredes, op.Af.AlcanceParedeM, direcaoPreferida: (vd.DirX, vd.DirY), ambientes: cena.Ambientes);
            double gap = Math.Max(op.Af.EspacamentoMinimoPrumadasM, op.Af.PernaMinimaInternaM);
            double rVd = Math.Max(op.Af.DiametroValvulaDescargaMm, RegraDescarga.DnMinimoValvulaMm) / 2000.0;
            var basesPiso = p.Outros.Count > 0 ? GeradorTracadoAguaFria.BasesDasPrumadas(cena with { Aparelhos = p.Outros, CotaPisoM = p.Cota }, ComPlanoFixo(op.Af, p.Ramal, 0.0)) : Array.Empty<(double X, double Y)>();
            if (proj == null) return (vd.X, vd.Y, 0, 0, true);

            double nx = proj.NormalX, ny = proj.NormalY, tx = -ny, ty = nx;
            var conector = new Ponto3(vd.X, vd.Y, vd.CotaPontoM);
            bool Livre(IEnumerable<(Ponto3 A, Ponto3 B)> geo)
                => geo.All(g => ocupacao.All(o => VerificadorColisoes.DistanciaSegmentos(g.A, g.B, o.A, o.B, out _) - rVd - o.R >= 0.02 - 1e-9));

            // conector colado na parede (perna < 0,15 m até o eixo): a coluna desce direto sobre o ponto, sem perna horizontal curta
            double perpConector = (vd.X - proj.X) * nx + (vd.Y - proj.Y) * ny;
            if (perpConector < ComprimentoMinimoTrecho.MinimoM
                && !paradas.Any(o => Dist(o.X, o.Y, vd.X, vd.Y) < gap - 1e-9) && !basesPiso.Any(b => Dist(b.X, b.Y, vd.X, vd.Y) < gap - 1e-9)
                && Livre(new[] { (new Ponto3(vd.X, vd.Y, zb), conector) }))
                return (vd.X, vd.Y, 0, 0, true);

            for (int k = 0; k <= 120; k++)
                foreach (int sinal in k == 0 ? new[] { 1 } : new[] { 1, -1 })
                {
                    double cAl = sinal * k * 0.05;
                    if (k > 0 && Math.Abs(cAl) < ComprimentoMinimoTrecho.MinimoM - 1e-9) continue;   // deslocamento zero ou ≥ 0,15 m
                    double x = proj.X + tx * cAl, y = proj.Y + ty * cAl;
                    if (paradas.Any(o => Dist(o.X, o.Y, x, y) < gap - 1e-9) || basesPiso.Any(b => Dist(b.X, b.Y, x, y) < gap - 1e-9)) continue;
                    if (NoVao(cena, x, y, vd.CotaPontoM, zb, op.Af.DiametroValvulaDescargaMm)) continue;
                    var pe = new Ponto3(x, y, vd.CotaPontoM);
                    var coluna = (new Ponto3(x, y, zb), pe);
                    foreach (bool naParede in new[] { true, false })
                    {
                        var perna = PernaDescarga(conector, pe, nx, ny, naParede);
                        var geo = new List<(Ponto3, Ponto3)> { coluna };
                        for (int i = 1; i < perna.Count; i++) geo.Add((perna[i - 1], perna[i]));
                        // a 1ª perna sai do próprio conector: não conta o encosto no aparelho
                        if (!Livre(geo)) continue;
                        return (x, y, nx, ny, naParede);
                    }
                }
            // sem ponto livre na parede (ex.: ramal na mesma altura do ponto da descarga ao longo de toda a parede):
            // a coluna exclusiva desce direto sobre o ponto, à frente da parede
            if (!paradas.Any(o => Dist(o.X, o.Y, vd.X, vd.Y) < gap - 1e-9) && !basesPiso.Any(b => Dist(b.X, b.Y, vd.X, vd.Y) < gap - 1e-9)
                && Livre(new[] { (new Ponto3(vd.X, vd.Y, zb), conector) }))
            {
                alertas.Add($"'{vd.Nome}': a parede está ocupada pelo ramal na altura da descarga; a coluna exclusiva desce direto sobre o ponto, à frente da parede.");
                return (vd.X, vd.Y, 0, 0, true);
            }
            // último recurso: o ponto mais perto, ao longo da parede, longe das outras colunas (pode cruzar o ramal: há alerta)
            for (int k = 0; k <= 120; k++)
                foreach (int sinal in k == 0 ? new[] { 1 } : new[] { 1, -1 })
                {
                    double cAl = sinal * k * 0.05;
                    double x = proj.X + tx * cAl, y = proj.Y + ty * cAl;
                    if (paradas.Any(o => Dist(o.X, o.Y, x, y) < gap - 1e-9) || basesPiso.Any(b => Dist(b.X, b.Y, x, y) < gap - 1e-9)) continue;
                    alertas.Add($"'{vd.Nome}': não houve ponto livre na parede para a coluna exclusiva; confira cruzamentos com o ramal.");
                    return (x, y, nx, ny, true);
                }
            alertas.Add($"'{vd.Nome}': não houve ponto livre na parede para a coluna exclusiva; ela desce na projeção do vaso. Confira cruzamentos.");
            return (proj.X, proj.Y, nx, ny, true);
        }

        /// <summary>Perna da coluna da descarga até o conector, na altura do ponto: dentro da parede (sai perpendicular do conector e corre no eixo) ou à frente dela.</summary>
        private static List<Ponto3> PernaDescarga(Ponto3 conector, Ponto3 pe, double nx, double ny, bool naParede)
        {
            var pts = new List<Ponto3> { conector };
            double ddx = conector.X - pe.X, ddy = conector.Y - pe.Y;
            double perp = ddx * nx + ddy * ny, along = ddx * -ny + ddy * nx;
            if (Math.Abs(along) > 1e-3 && Math.Abs(perp) > 1e-3)
                pts.Add(naParede ? new Ponto3(pe.X + -ny * along, pe.Y + nx * along, pe.Z) : new Ponto3(pe.X + nx * perp, pe.Y + ny * perp, pe.Z));
            pts.Add(pe);
            return pts;
        }

        private const double SaidaMinimaM = 0.30;

        /// <summary>Agrupa os aparelhos de um pavimento em ambientes por encadeamento (ligação simples) a menos de <paramref name="dist"/>.</summary>
        private static List<List<AparelhoCena>> Ambientes(List<AparelhoCena> aps, double dist)
        {
            var grupo = Enumerable.Range(0, aps.Count).ToArray();
            int Raiz(int i) { while (grupo[i] != i) i = grupo[i] = grupo[grupo[i]]; return i; }
            for (int i = 0; i < aps.Count; i++)
                for (int j = i + 1; j < aps.Count; j++)
                    if (Dist(aps[i].X, aps[i].Y, aps[j].X, aps[j].Y) <= dist) grupo[Raiz(i)] = Raiz(j);
            return Enumerable.Range(0, aps.Count).GroupBy(Raiz).Select(g => g.Select(i => aps[i]).ToList()).ToList();
        }

        /// <summary>Ambiente molhado de banho (chuveiro, bacia, ducha): o registro de gaveta fica na descida logo acima do ramal, sob o lavatório.</summary>
        private static bool EhBanheiro(Piso p) => p.Outros.Concat(p.Vds).Any(a =>
        {
            string t = ClassificadorRegistro.Normalizar(a.Categoria + " " + a.Nome);
            return t.Contains("chuveiro") || t.Contains("ducha") || t.Contains("bacia") || t.Contains("vaso") || t.Contains("banheira");
        });

        /// <summary>Uma coluna vertical em (x, y) entre z1 e z2 passaria pelo vão de uma porta ou janela.</summary>
        private static bool NoVao(CenaHidraulica cena, double x, double y, double z1, double z2, double dnMm)
        {
            double f = dnMm / 2000.0 + 0.03;
            return cena.Obstaculos.Any(o => (o.Categoria.Contains("Porta", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Janela", StringComparison.OrdinalIgnoreCase))
                && x > o.MinX - f && x < o.MaxX + f && y > o.MinY - f && y < o.MaxY + f && Math.Max(z1, z2) > o.MinZ && Math.Min(z1, z2) < o.MaxZ);
        }

        /// <summary>Peças retas (3D) de um trecho, com o raio do tubo.</summary>
        private static IEnumerable<(Ponto3 A, Ponto3 B, double R)> Pecas(SegmentoTracado s)
        {
            for (int i = 1; i < s.Pontos.Count; i++) yield return (s.Pontos[i - 1], s.Pontos[i], s.DiametroMm / 2000.0);
        }

        /// <summary>A coluna compartilhada não pode cair sobre uma coluna exclusiva de válvula de descarga.</summary>
        private static bool LongeDasColunasVd(List<Parada> paradas, Parada propria, double x, double y, OpcoesMultiPiso op)
        {
            double gap = Math.Max(op.Af.EspacamentoMinimoPrumadasM, op.Af.PernaMinimaInternaM);
            return paradas.Where(o => o.Vd != null && !ReferenceEquals(o, propria)).All(o => Dist(o.X, o.Y, x, y) >= gap - 1e-9);
        }

        /// <summary>Saída da coluna até o aparelho: nenhuma das duas pernas horizontais pode ficar abaixo de 0,15 m.</summary>
        private static double SaidaSemPernaCurta(double vaoM, double padraoM)
        {
            double minimo = ComprimentoMinimoTrecho.MinimoM;
            if (vaoM - padraoM >= minimo || vaoM <= padraoM - 1e-6 && vaoM >= minimo) return Math.Max(padraoM, minimo);
            double saida = vaoM - minimo;
            return saida >= minimo ? saida : Math.Max(padraoM, minimo);
        }

        /// <summary>
        /// Ponto aceito para uma coluna em relação ao barrilete que chega de (ox, oy) no sentido (dx, dy): sem desvio lateral entre 0 e 0,15 m e,
        /// quando alinhado, com pelo menos <paramref name="alongMinM"/> à frente (o tubo precisa de espaço para o joelho/tê).
        /// </summary>
        private static bool AceitaParada(double x, double y, double ox, double oy, double dx, double dy, double alongMinM)
        {
            double along = (x - ox) * dx + (y - oy) * dy, lat = -(x - ox) * dy + (y - oy) * dx;
            const double min = 0.10;                 // desvio lateral mínimo do barrilete (a linha do tronco é fixa; não dá para exigir 0,15 m sempre)
            if (Math.Abs(lat) < 1e-6) return along >= alongMinM - 1e-9;
            return Math.Abs(lat) >= min - 1e-9 && along >= alongMinM - 1e-9;
        }

        private static OpcoesTracadoAF ComPlanoFixo(OpcoesTracadoAF o, double z, double saidaM) => new()
        {
            Cotas = o.Cotas, Roteamento = o.Roteamento, Sistema = o.Sistema, DiametroMm = o.DiametroMm, OffsetLateralM = o.OffsetLateralM,
            OffsetCotaM = o.OffsetCotaM, DistanciaSaidaOrigemM = saidaM, EspacamentoMinimoPrumadasM = o.EspacamentoMinimoPrumadasM,
            ToleranciaMesmaParedeM = o.ToleranciaMesmaParedeM, AlinhamentoM = o.AlinhamentoM, LarguraMaximaUM = o.LarguraMaximaUM,
            FolgaObstaculoM = o.FolgaObstaculoM, AlcanceParedeM = o.AlcanceParedeM, ParedePorAparelho = o.ParedePorAparelho,
            DiametroValvulaDescargaMm = o.DiametroValvulaDescargaMm, AfastamentoColunasM = o.AfastamentoColunasM, DegrauCotaColunaM = o.DegrauCotaColunaM,
            CotaPlanoFixaM = z, PernaMinimaPontaM = o.PernaMinimaPontaM, PernaMinimaInternaM = o.PernaMinimaInternaM
        };

        // ------------------------------------------------------------------ pavimentos e shaft

        private static List<Piso> AgruparPisos(CenaHidraulica cena, OpcoesMultiPiso op)
        {
            var ordenados = cena.Aparelhos.OrderByDescending(a => a.CotaPisoM).ToList();
            var grupos = new List<List<AparelhoCena>>();
            foreach (var a in ordenados)
            {
                var g = grupos.FirstOrDefault(x => Math.Abs(x[0].CotaPisoM - a.CotaPisoM) <= op.TolerarMesmoPavimentoM);
                if (g != null) g.Add(a); else grupos.Add(new List<AparelhoCena> { a });
            }
            // cada pavimento se divide em AMBIENTES (aparelhos encadeados a menos de DistanciaAmbienteM): cada ambiente recebe a sua
            // descida do barrilete e o seu registro, como no projeto executivo (banheiros, cozinha e lavanderia com descidas próprias)
            if (op.DescidaPorAmbiente)
            {
                var porAmbiente = new List<List<AparelhoCena>>();
                foreach (var g in grupos)
                {
                    double cotaG = g.Average(a => a.CotaPisoM);
                    foreach (var amb in Ambientes(g, op.DistanciaAmbienteM))
                        porAmbiente.Add(amb.Select(a => a with { CotaPisoM = a.CotaPisoM }).ToList());
                }
                grupos = porAmbiente;
            }
            var pisos = new List<Piso>();
            foreach (var g in grupos)
            {
                double cota = g.Average(a => a.CotaPisoM);
                var (sx, sy) = Shaft(g, cena.Paredes, cota, cena.Ambientes);
                var p = new Piso { Cota = cota, SX = sx, SY = sy };
                foreach (var a in g)
                    if (RegraDescarga.Classificar(a) == TipoDescarga.ValvulaDescarga) p.Vds.Add(a); else p.Outros.Add(a);
                double z0 = PlanoCotas.CotaRamal(cota, cena.CotaForroM, op.Af.Cotas, out _) + op.Af.OffsetCotaM;
                var alturas = (p.Outros.Count > 0 ? p.Outros : p.Vds).Select(a => a.CotaPontoM).ToList();
                // ambiente só com pontos altos (pia, tanque, máquina): o ramal corre na altura do ponto mais baixo e a descida vem direto
                // do forro até ele (antes descia até o ramal baixo e cada ponto subia de volta: dois tubos paralelos)
                // padrão da prancha: banheiro com ramal baixo (~0,30 m) dentro da parede, pontos subindo/descendo dele
                if (op.Af.CotaPlanoFixaM == null && op.PlanoPorAmbiente && EhBanheiro(p))
                    z0 = cota + op.AlturaRamalBanheiroM + op.Af.OffsetCotaM;
                else if (op.Af.CotaPlanoFixaM == null && alturas.Min() >= z0 + 0.25)
                {
                    double zAlto = alturas.Min();
                    double x0 = g.Min(a => a.X) - 1.0, x1 = g.Max(a => a.X) + 1.0, y0 = g.Min(a => a.Y) - 1.0, y1 = g.Max(a => a.Y) + 1.0;
                    bool bateEmVao = cena.Obstaculos.Any(o => (o.Categoria.Contains("Porta", StringComparison.OrdinalIgnoreCase) || o.Categoria.Contains("Janela", StringComparison.OrdinalIgnoreCase))
                        && o.MaxX > x0 && o.MinX < x1 && o.MaxY > y0 && o.MinY < y1 && zAlto > o.MinZ - 0.05 && zAlto < o.MaxZ + 0.05);
                    if (!bateEmVao) z0 = zAlto;
                }
                p.Ramal = PlanoCotas.AjustarParaPrumadas(z0, alturas, cota, cena.CotaForroM, out _, op.Af.PernaMinimaInternaM);
                if (p.Outros.Count > 0)
                {
                    // a coluna desce DENTRO da parede, sobre a linha do tronco, afastada das prumadas dos aparelhos
                    // (prumadas calculadas no plano real deste ambiente: o pé do par geminado depende dele)
                    var (ax, ay, ancorado) = GeradorTracadoAguaFria.AncorarNoTronco(cena with { Aparelhos = p.Outros, CotaPisoM = cota }, ComPlanoFixo(op.Af, p.Ramal, 0.0), sx, sy,
                        (x, y) => !NoVao(cena, x, y, cota, cota + 3.0, op.DiametroColunaMm));
                    if (ancorado) { p.SX = ax; p.SY = ay; }
                }
                pisos.Add(p);
            }
            return pisos.OrderByDescending(p => p.Cota).ToList();
        }

        /// <summary>
        /// Posição do shaft/parede hidráulica do pavimento: centro de carga (ponderado pelos pesos) levado ao eixo da parede mais próxima,
        /// do lado do ambiente (meia espessura + 5 cm). Sem parede, o próprio centro de carga.
        /// </summary>
        /// <summary>
        /// Shaft dentro de um ambiente que tem aparelho do grupo. Se o ponto clássico (parede mais próxima do centro de carga) cair em
        /// circulação, dormitório ou sacada, vai para o contorno do ambiente do aparelho mais pesado, recuado para dentro dele.
        /// </summary>
        public static (double X, double Y) Shaft(IReadOnlyList<AparelhoCena> aparelhos, IReadOnlyList<ParedeCena> paredes, double cotaPisoM, IReadOnlyList<AmbienteCena>? ambientes)
        {
            var (x, y) = Shaft(aparelhos, paredes, cotaPisoM);
            if (ambientes == null || ambientes.Count == 0) return (x, y);
            double z = cotaPisoM + 1.0;
            var sit = GeometriaAmbiente.Classificar(ambientes, x, y, z, ToleranciaShaftM);
            if (sit is GeometriaAmbiente.Situacao.Valido or GeometriaAmbiente.Situacao.SemAmbienteNaCota) return (x, y);

            var ref0 = aparelhos.OrderByDescending(a => a.Peso).First();
            var amb = GeometriaAmbiente.NaCota(ambientes, z).Where(a => !a.Externo && a.Hidraulico)
                .Where(a => GeometriaAmbiente.Contem(a.Contorno, ref0.X, ref0.Y) || GeometriaAmbiente.DistanciaAoContorno(a.Contorno, ref0.X, ref0.Y) <= ToleranciaShaftM)
                .OrderBy(a => GeometriaAmbiente.DistanciaAoContorno(a.Contorno, ref0.X, ref0.Y)).FirstOrDefault();
            if (amb == null) return (x, y);
            var (qx, qy) = GeometriaAmbiente.PontoMaisProximoDoContorno(amb.Contorno, ref0.X, ref0.Y);
            double vx = ref0.X - qx, vy = ref0.Y - qy, l = Math.Sqrt(vx * vx + vy * vy);
            return l < 1e-6 ? (ref0.X, ref0.Y) : (qx + vx / l * 0.06, qy + vy / l * 0.06);
        }

        private const double ToleranciaShaftM = GeometriaAmbiente.ToleranciaPadraoM;

        /// <summary>
        /// Coluna compartilhada passa pelo eixo do shaft do piso mais alto. Piso cujo trecho da coluna caia em ambiente sem aparelho
        /// (em qualquer pavimento entre o topo e ele) sai do grupo e ganha coluna própria, no shaft dele.
        /// </summary>
        private static List<List<Piso>> SepararPisosForaDeAmbienteHidraulico(List<List<Piso>> grupos, List<Piso> todos, IReadOnlyList<AmbienteCena>? ambientes, List<string> alertas)
        {
            if (ambientes == null || ambientes.Count == 0) return grupos;
            var resultado = new List<List<Piso>>();
            var novos = new List<List<Piso>>();
            foreach (var g in grupos)
            {
                var ficam = new List<Piso> { g[0] };
                foreach (var p in g.Skip(1))
                {
                    var cotas = todos.Select(x => x.Cota).Append(p.Cota).Where(c => c <= g[0].Cota + 0.01 && c >= p.Cota - 0.01).Distinct();
                    bool ok = cotas.All(c => GeometriaAmbiente.Classificar(ambientes, g[0].SX, g[0].SY, c + 1.0, ToleranciaShaftM)
                        is GeometriaAmbiente.Situacao.Valido or GeometriaAmbiente.Situacao.SemAmbienteNaCota);
                    if (ok) ficam.Add(p);
                    else
                    {
                        novos.Add(new List<Piso> { p });
                        alertas.Add($"{p.Nome}: a coluna compartilhada passaria por ambiente sem aparelho (circulação/dormitório/sacada); o pavimento ganhou coluna própria no shaft dele.");
                    }
                }
                resultado.Add(ficam);
            }
            resultado.AddRange(novos);
            return resultado;
        }

        public static (double X, double Y) Shaft(IReadOnlyList<AparelhoCena> aparelhos, IReadOnlyList<ParedeCena> paredes, double cotaPisoM)
        {
            double w = aparelhos.Sum(a => Math.Max(0.1, a.Peso));
            double cx = aparelhos.Sum(a => a.X * Math.Max(0.1, a.Peso)) / w, cy = aparelhos.Sum(a => a.Y * Math.Max(0.1, a.Peso)) / w;
            ParedeCena? melhor = null; double dMelhor = double.MaxValue; (double X, double Y) pMelhor = (cx, cy);
            foreach (var p in paredes.Where(p => p.ZMaxM >= cotaPisoM && p.ZMinM <= cotaPisoM + 1.5 && p.Comprimento > 0.3))
            {
                double vx = p.X2 - p.X1, vy = p.Y2 - p.Y1, l2 = vx * vx + vy * vy;
                double t = Math.Clamp(((cx - p.X1) * vx + (cy - p.Y1) * vy) / l2, 0, 1);
                double px = p.X1 + t * vx, py = p.Y1 + t * vy, d = Dist(cx, cy, px, py);
                if (d < dMelhor) { dMelhor = d; melhor = p; pMelhor = (px, py); }
            }
            if (melhor == null) return (cx, cy);
            double nx = cx - pMelhor.X, ny = cy - pMelhor.Y, nl = Math.Sqrt(nx * nx + ny * ny);
            if (nl < 1e-6) return pMelhor;
            double recuo = melhor.EspessuraM / 2 + 0.05;
            return (pMelhor.X + nx / nl * recuo, pMelhor.Y + ny / nl * recuo);
        }

        // ------------------------------------------------------------------ geometria auxiliar

        private static double Dist(double x1, double y1, double x2, double y2) => Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        private static double Media(IEnumerable<AparelhoCena> l, Func<AparelhoCena, double> f) => l.Average(f);

        private static (double X, double Y) EixoDominante(double dx, double dy)
            => Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6 ? (1.0, 0.0) : Math.Abs(dx) >= Math.Abs(dy) ? (Math.Sign(dx), 0.0) : (0.0, Math.Sign(dy));

        /// <summary>Ângulo (rad) do quadro ortogonal do prédio, pelas paredes (peso = comprimento). 0 = prédio alinhado aos eixos globais.</summary>
        internal static double AnguloDoPredio(CenaHidraulica cena)
            => QuadroOrtogonal.EstimarAngulo((cena.Paredes ?? Array.Empty<ParedeCena>()).Select(w => (w.X2 - w.X1, w.Y2 - w.Y1, w.Comprimento)));

        /// <summary>Eixo dominante NO QUADRO DO PRÉDIO (e não nos eixos globais): em prédio girado, a saída da caixa e o ramal do piso
        /// saíam na diagonal em relação às paredes, o que o Revit recebe como tubo torto.</summary>
        private static (double X, double Y) EixoDominante(double dx, double dy, CenaHidraulica cena)
        {
            double th = AnguloDoPredio(cena);
            if (th == 0.0) return EixoDominante(dx, dy);
            var l = QuadroOrtogonal.ParaLocal(dx, dy, th);
            var (eu, ev) = EixoDominante(l.U, l.V);
            var m = QuadroOrtogonal.ParaMundo(eu, ev, th);
            return (Math.Round(m.X, 12), Math.Round(m.Y, 12));
        }

        /// <summary>Barrilete roteado no quadro do prédio (a grade de Hanan usa os eixos U/V que lhe damos).</summary>
        private static BarrileteRoteado RotearBarrileteNoQuadro(Ponto3 raiz, List<(string Id, double X, double Y)> ids, (double, double) saidaDe, double th)
        {
            if (th == 0.0) return RoteadorBarrilete.Rotear(raiz, ids, saidaDe);
            var r = QuadroOrtogonal.ParaLocal(raiz.X, raiz.Y, th);
            var idsL = ids.Select(i => { var l = QuadroOrtogonal.ParaLocal(i.X, i.Y, th); return (i.Id, l.U, l.V); }).ToList();
            var sd = QuadroOrtogonal.ParaLocal(saidaDe.Item1, saidaDe.Item2, th);
            var res = RoteadorBarrilete.Rotear(new Ponto3(r.U, r.V, raiz.Z), idsL, (sd.U, sd.V));
            Ponto3 Mundo(Ponto3 q)
            {
                var m = QuadroOrtogonal.ParaMundo(q.X, q.Y, th);
                // pontos que são terminais (raiz, topos das colunas) voltam EXATAMENTE para onde estavam
                if (Math.Abs(m.X - raiz.X) < 1e-6 && Math.Abs(m.Y - raiz.Y) < 1e-6) return new Ponto3(raiz.X, raiz.Y, q.Z);
                foreach (var i in ids) if (Math.Abs(m.X - i.X) < 1e-6 && Math.Abs(m.Y - i.Y) < 1e-6) return new Ponto3(i.X, i.Y, q.Z);
                return new Ponto3(m.X, m.Y, q.Z);
            }
            return new BarrileteRoteado(res.Trechos.Select(t => (IReadOnlyList<Ponto3>)t.Select(Mundo).ToList()).ToList(), res.Tes.Select(Mundo).ToList(), res.NaoLigadas);
        }

        /// <summary>
        /// Trecho de barrilete entre duas paradas que sempre SAI da parada no mesmo sentido em que chegou: assim o tê da coluna
        /// tem duas pontas alinhadas (corrida) e uma derivação, que é o que o Revit consegue construir.
        /// Se o destino não está à frente com folga, o tubo avança um pouco além, faz a lateral e volta.
        /// </summary>
        internal static List<Ponto3> HopRetoNasParadas(Ponto3 a, Ponto3 b, double dx, double dy)
        {
            const double Folga = 0.30, Min = ComprimentoMinimoTrecho.MinimoM;
            double vx = b.X - a.X, vy = b.Y - a.Y;
            double along = vx * dx + vy * dy;                     // componente à frente
            double px = vx - along * dx, py = vy - along * dy;    // componente lateral
            double lateral = Math.Sqrt(px * px + py * py);
            var pts = new List<Ponto3> { a };
            if (lateral < 1e-6)
            {
                pts.Add(b);                                        // mesma linha (a folga entre paradas é garantida antes)
                return pts;
            }
            if (along >= Min)
            {
                pts.Add(new Ponto3(a.X + dx * along, a.Y + dy * along, a.Z));
                pts.Add(b);
                return pts;
            }
            double e = Math.Max(Folga, along + Folga);            // avança além, vira, e volta ao destino
            var f = new Ponto3(a.X + dx * e, a.Y + dy * e, a.Z);
            pts.Add(f);
            pts.Add(new Ponto3(f.X + px, f.Y + py, a.Z));
            pts.Add(b);
            return pts;
        }

        /// <summary>Linha comum a todas as colunas (todas a menos de 1 cm dela), ou null.</summary>
        private static (double OX, double OY, double UX, double UY)? LinhaComum(List<Parada> paradas)
        {
            var a = paradas[0];
            var b = paradas.Skip(1).OrderByDescending(q => Dist(a.X, a.Y, q.X, q.Y)).First();
            double l = Dist(a.X, a.Y, b.X, b.Y);
            if (l < 0.10) return null;
            double ux = (b.X - a.X) / l, uy = (b.Y - a.Y) / l;
            if (Math.Abs(ux) > 1e-6 && Math.Abs(uy) > 1e-6 && Math.Abs(Math.Abs(ux) - 1) > 1e-6 && Math.Abs(Math.Abs(uy) - 1) > 1e-6) return null;  // só linhas ortogonais
            foreach (var q in paradas)
                if (Math.Abs(-(q.X - a.X) * uy + (q.Y - a.Y) * ux) > 0.01) return null;
            return (a.X, a.Y, ux, uy);
        }

        /// <summary>Remove vértices em linha reta (o tubo segue reto: não há conexão a criar ali).</summary>
        private static List<Ponto3> SemColineares(List<Ponto3> pts)
        {
            var r = new List<Ponto3>();
            foreach (var p in pts)
            {
                r.Add(p);
                while (r.Count >= 3)
                {
                    var a = r[^3]; var b = r[^2]; var c = r[^1];
                    double abx = b.X - a.X, aby = b.Y - a.Y, abz = b.Z - a.Z, bcx = c.X - b.X, bcy = c.Y - b.Y, bcz = c.Z - b.Z;
                    double cx = aby * bcz - abz * bcy, cy = abz * bcx - abx * bcz, cz = abx * bcy - aby * bcx;
                    bool mesmoSentido = abx * bcx + aby * bcy + abz * bcz > 0;
                    if (Math.Sqrt(cx * cx + cy * cy + cz * cz) < 1e-9 && mesmoSentido) r.RemoveAt(r.Count - 2); else break;
                }
            }
            return r;
        }

        private static Ponto3 CantoOrtogonal(Ponto3 a, Ponto3 b)
            => Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y) ? new Ponto3(b.X, a.Y, a.Z) : new Ponto3(a.X, b.Y, a.Z);

        private static List<Ponto3> Limpar(IReadOnlyList<Ponto3> pts)
        {
            var r = new List<Ponto3>();
            foreach (var p in pts)
                if (r.Count == 0 || ComprimentoMinimoTrecho.Comprimento(r[^1], p) > 1e-6) r.Add(p);
            return r;
        }
    }
}
