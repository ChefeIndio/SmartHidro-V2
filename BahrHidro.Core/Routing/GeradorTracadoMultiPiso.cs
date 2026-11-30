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
        public double RegistroAbaixoDoBarrileteM { get; init; } = 0.30;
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
        }

        public static ResultadoMultiPiso Gerar(CenaHidraulica cena, OpcoesMultiPiso? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) throw new ArgumentException("Nenhum aparelho na cena.", nameof(cena));
            op ??= new OpcoesMultiPiso();
            var alertas = new List<string>();

            // ---------- pavimentos (do mais alto ao mais baixo)
            var pisos = AgruparPisos(cena, op);
            var nomes = pisos.OrderBy(p => p.Cota).Select((p, i) => (p, n: $"Piso {i + 1}")).ToList();
            foreach (var (p, n) in nomes) p.Nome = n;
            bool terreo = pisos.Count == 1;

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
                if (op.Modo == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao) grupos.Add(comRamal.ToList());
                else if (op.Modo == ModoDistribuicaoVertical.RamificacaoNoBarrilete) grupos.AddRange(comRamal.Select(p => new List<Piso> { p }));
                else
                    foreach (var p in comRamal)
                    {
                        var g = grupos.FirstOrDefault(x => Dist(x[0].SX, x[0].SY, p.SX, p.SY) <= op.ToleranciaAlinhamentoM);
                        if (g != null) g.Add(p); else grupos.Add(new List<Piso> { p });
                    }
                adotado = grupos.Any(g => g.Count > 1) ? ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao : ModoDistribuicaoVertical.RamificacaoNoBarrilete;
                foreach (var g in grupos)
                {
                    if (op.Modo == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao && g.Skip(1).Any(p => Dist(g[0].SX, g[0].SY, p.SX, p.SY) > op.ToleranciaAlinhamentoM))
                        alertas.Add("Coluna única pedida com pavimentos deslocados em planta: a derivação de cada piso corre na horizontal a partir do shaft do piso mais alto.");
                    paradas.Add(new Parada { X = g[0].SX, Y = g[0].SY, Pisos = g });
                }
            }
            else adotado = op.Modo;

            // ---------- válvula de descarga: coluna exclusiva a partir do barrilete
            int kVd = 0;
            foreach (var p in pisos)
                foreach (var vd in p.Vds)
                {
                    kVd++;
                    double lado = op.AfastamentoColunasM * kVd * (kVd % 2 == 1 ? 1 : -1);
                    double sx = p.SX + lado, sy = p.SY;
                    paradas.Add(new Parada { X = sx, Y = sy, Vd = vd, PisoDoVd = p });
                }
            // duas colunas nunca no mesmo eixo (ex.: ramificação forçada em pavimentos alinhados)
            for (int i = 1; i < paradas.Count; i++)
            {
                int guarda = 0;
                while (guarda++ < 40 && paradas.Take(i).Any(o => Dist(o.X, o.Y, paradas[i].X, paradas[i].Y) < Math.Max(op.AfastamentoColunasM, 0.30) - 1e-9))
                    paradas[i].X += Math.Max(op.AfastamentoColunasM, 0.30);
            }
            // coluna de descarga quase alinhada ao vaso: a perna lateral de ligação ficaria < 0,15 m e o Revit não monta o joelho.
            // Alinha de vez (sem perna) quando não colide com outra coluna; senão afasta até 0,15 m.
            foreach (var pr in paradas.Where(x => x.Vd != null))
            {
                var vd = pr.Vd!;
                // vaso a menos de 0,60 m da coluna: descida vertical direta sobre o ponto do vaso (sem cantos nem pernas curtas)
                if (Dist(pr.X, pr.Y, vd.X, vd.Y) < 0.60 && !paradas.Any(o => !ReferenceEquals(o, pr) && Dist(o.X, o.Y, vd.X, vd.Y) < 0.30 - 1e-9))
                { pr.X = vd.X; pr.Y = vd.Y; continue; }
                var (eix, eiy) = EixoDominante(vd.X - pr.X, vd.Y - pr.Y);
                bool axisY = eix == 0;
                double lateral = axisY ? Math.Abs(vd.X - pr.X) : Math.Abs(vd.Y - pr.Y);
                if (lateral >= ComprimentoMinimoTrecho.MinimoM) continue;
                double nx = axisY ? vd.X : pr.X, ny = axisY ? pr.Y : vd.Y;
                if (!paradas.Any(o => !ReferenceEquals(o, pr) && Dist(o.X, o.Y, nx, ny) < 0.30 - 1e-9)) { pr.X = nx; pr.Y = ny; }
                else
                {
                    double sinal = axisY ? Math.Sign(pr.X - vd.X == 0 ? 1 : pr.X - vd.X) : Math.Sign(pr.Y - vd.Y == 0 ? 1 : pr.Y - vd.Y);
                    if (axisY) pr.X = vd.X + sinal * ComprimentoMinimoTrecho.MinimoM; else pr.Y = vd.Y + sinal * ComprimentoMinimoTrecho.MinimoM;
                }
            }
            if (terreo) adotado = ModoDistribuicaoVertical.Automatico;
            alertas.Add(terreo
                ? "Casa térrea: Caixa d'água → Barrilete → Coluna → Piso 1, sem etapa intermediária."
                : $"Distribuição vertical: {(adotado == ModoDistribuicaoVertical.ColunaCompartilhadaDerivacao ? "coluna única com derivação em tê + registro de gaveta em cada pavimento" : "colunas independentes a partir do barrilete, cada uma com seu registro de gaveta")} (pedido: {op.Modo}).");

            // ---------- segmentos
            var segs = new List<SegmentoTracado>();
            var tes = new List<Ponto3>();
            var regs = new List<RegistroPlano>();

            // saída da caixa: registro geral antes da distribuição
            var alvo0 = paradas.OrderBy(q => Dist(caixa.X, caixa.Y, q.X, q.Y)).First();
            var (dx, dy) = EixoDominante(alvo0.X - caixa.X, alvo0.Y - caixa.Y);
            // saída da caixa (0,50 m, menor se a 1ª coluna estiver perto): termina sempre ≥ 0,15 m antes da coluna, para caber o joelho.
            // A 1ª coluna fica à frente da saída (≥ 0,30 m) e alinhada ao barrilete (desvio lateral zero ou ≥ 0,15 m).
            double saidaM = op.SaidaCaixaM;
            if (alvo0.Vd == null)
            {
                var piso0 = alvo0.Pisos[0];
                var (ax, ay, ok) = GeradorTracadoAguaFria.AncorarNoTronco(cena with { Aparelhos = piso0.Outros, CotaPisoM = piso0.Cota }, op.Af, alvo0.X, alvo0.Y,
                    (x, y) => AceitaParada(x, y, caixa.X, caixa.Y, dx, dy, 0.30));
                if (ok) { alvo0.X = ax; alvo0.Y = ay; }
                double along0 = (alvo0.X - caixa.X) * dx + (alvo0.Y - caixa.Y) * dy;
                if (along0 < 0.20) alertas.Add("A coluna ficou a menos de 0,20 m da saída da caixa d'água: o barrilete tem trechos curtos nesse ponto. Se o Revit recusar, afaste a caixa ou a coluna.");
                // a coluna fica sobre a linha do tronco; a saída da caixa encurta para sobrar ao menos ~0,15 m até a coluna
                saidaM = Math.Max(0.05, Math.Min(op.SaidaCaixaM, Math.Max(along0 - ComprimentoMinimoTrecho.MinimoM, along0 / 2)));
            }
            var c = new Ponto3(caixa.X, caixa.Y, zb);
            var h0 = new Ponto3(caixa.X + dx * saidaM, caixa.Y + dy * saidaM, zb);
            segs.Add(new SegmentoTracado("Barrilete - saída da caixa d'água", op.Af.Sistema, op.DiametroBarrileteMm, 0, new[] { c, h0 }));
            regs.Add(new RegistroPlano("Registro de gaveta geral - saída da caixa d'água", "gaveta", new Ponto3(caixa.X + dx * saidaM / 2, caixa.Y + dy * saidaM / 2, zb)));

            // paradas em ordem de proximidade ao longo do barrilete (cadeia): cada uma com sua coluna
            var ordem = paradas.OrderBy(q => Math.Abs(q.X - h0.X) + Math.Abs(q.Y - h0.Y)).ThenBy(q => q.Vd == null ? 0 : 1).ToList();
            var atual = h0;
            double dirX = dx, dirY = dy;                       // sentido em que o barrilete chega a cada parada
            for (int i = 0; i < ordem.Count; i++)
            {
                var q = ordem[i];
                if (q.Vd == null && i > 0)
                {
                    // desvio lateral menor que 0,15 m entre duas paradas vira "jogo" curto, e parada logo à frente não comporta o joelho:
                    // reposiciona a coluna sobre a linha do tronco, em ponto que o barrilete alcança sem perna curta
                    var pisoQ = q.Pisos[0];
                    var (ax, ay, ok) = GeradorTracadoAguaFria.AncorarNoTronco(cena with { Aparelhos = pisoQ.Outros, CotaPisoM = pisoQ.Cota }, op.Af, q.X, q.Y,
                        (x, y) => AceitaParada(x, y, atual.X, atual.Y, dirX, dirY, ComprimentoMinimoTrecho.MinimoM));
                    if (ok) { q.X = ax; q.Y = ay; }
                }
                var destino = new Ponto3(q.X, q.Y, zb);
                var hop = Limpar(HopRetoNasParadas(atual, destino, dirX, dirY));
                if (hop.Count >= 2)
                {
                    var pa = hop[^2]; var pb = hop[^1];
                    double lh = ComprimentoMinimoTrecho.Comprimento(pa, pb);
                    if (lh > 1e-9) { dirX = (pb.X - pa.X) / lh; dirY = (pb.Y - pa.Y) / lh; }
                }
                if (hop.Count >= 2) segs.Add(new SegmentoTracado($"Barrilete - trecho {i + 1}", op.Af.Sistema, op.DiametroBarrileteMm, 0, hop));
                bool haMais = i < ordem.Count - 1;
                if (haMais) tes.Add(destino);
                atual = destino;

                if (q.Vd != null) ColunaDescarga(q, destino, zb, op, cena, segs, regs, alertas);
                else ColunaDePisos(q, destino, zb, op, cena, segs, tes, regs, alertas);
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

            var resumo = pisos.OrderByDescending(p => p.Cota)
                .Select(p => new PavimentoResumo(p.Nome, p.Cota, p.Ramal, p.SX, p.SY, p.Total, p.Vds.Count)).ToList();
            return new ResultadoMultiPiso(new PlanoDeTracado(finais, alertas, tes, null, regs), terreo, adotado, caixa, zb, resumo);
        }

        // ------------------------------------------------------------------ colunas

        private static void ColunaDePisos(Parada q, Ponto3 topo, double zb, OpcoesMultiPiso op, CenaHidraulica cena,
            List<SegmentoTracado> segs, List<Ponto3> tes, List<RegistroPlano> regs, List<string> alertas)
        {
            var pisos = q.Pisos; // do topo para baixo
            double zRegistro = zb - op.RegistroAbaixoDoBarrileteM;
            string tipo = pisos.Count > 1 ? "Coluna compartilhada" : $"Coluna {pisos[0].Nome}";
            regs.Add(new RegistroPlano($"Registro de gaveta - {tipo}", "gaveta", new Ponto3(q.X, q.Y, Math.Max(zRegistro, pisos[0].Ramal + 0.30))));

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
                var (ex, ey) = EixoDominante(Media(p.Outros, a => a.X) - q.X, Media(p.Outros, a => a.Y) - q.Y);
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
            if (Math.Abs(q.X - vd.X) < 1e-6 && Math.Abs(q.Y - vd.Y) < 1e-6)
            {
                // descida direta do barrilete até o ponto da válvula de descarga: um único tubo vertical, coluna exclusiva
                segs.Add(new SegmentoTracado($"Descarga exclusiva - coluna {vd.Nome} ({p.Nome})", op.Af.Sistema, dn, 0,
                    new[] { new Ponto3(vd.X, vd.Y, zb), new Ponto3(vd.X, vd.Y, vd.CotaPontoM) }, vd.Id));
                regs.Add(new RegistroPlano($"Registro de gaveta exclusivo - {vd.Nome}", "gaveta",
                    new Ponto3(vd.X, vd.Y, Math.Max(zb - op.RegistroAbaixoDoBarrileteM, vd.CotaPontoM + 0.30)), vd.Id));
                alertas.Add($"NBR 5626: '{vd.Nome}' ({p.Nome}) tem coluna exclusiva DN {dn.ToString("F0", PtBr)} mm direto do barrilete, com registro de gaveta próprio, sem dividir coluna com outro ponto.");
                alertas.Add($"'{vd.Nome}' está a menos de 0,60 m do eixo da coluna: descida vertical direta até a válvula de descarga. Confira a ligação ao conector do vaso.");
                return;
            }
            int ladoVd = vd.CotaPontoM < p.Ramal ? -1 : 1;        // a prumada da descarga não atravessa o plano do tronco do pavimento
            double zRamal = PlanoCotas.AjustarParaPrumadas(p.Ramal + ladoVd * op.Af.DegrauCotaColunaM * (1 + p.PlanosVd.Count), new[] { vd.CotaPontoM }, p.Cota, cena.CotaForroM, out _,
                op.Af.PernaMinimaInternaM, planosOcupadosM: p.PlanosVd.Append(p.Ramal), lado: ladoVd);
            p.PlanosVd.Add(zRamal);
            var fundo = new Ponto3(q.X, q.Y, zRamal);
            segs.Add(new SegmentoTracado($"Descarga exclusiva - coluna {vd.Nome} ({p.Nome})", op.Af.Sistema, dn, 0, new[] { new Ponto3(q.X, q.Y, zb), fundo }, vd.Id));
            regs.Add(new RegistroPlano($"Registro de gaveta exclusivo - {vd.Nome}", "gaveta",
                new Ponto3(q.X, q.Y, Math.Max(zb - op.RegistroAbaixoDoBarrileteM, zRamal + 0.30)), vd.Id));

            var (ex, ey) = EixoDominante(vd.X - q.X, vd.Y - q.Y);
            var origem = new OrigemCena($"Coluna exclusiva {vd.Nome}", q.X, q.Y, zRamal, ex, ey);
            var opVd = new OpcoesTracadoAF
            {
                Cotas = op.Af.Cotas, Roteamento = op.Af.Roteamento, Sistema = op.Af.Sistema, DiametroMm = op.Af.DiametroMm,
                OffsetLateralM = op.Af.OffsetLateralM, OffsetCotaM = op.Af.OffsetCotaM,
                DistanciaSaidaOrigemM = SaidaSemPernaCurta(Math.Abs(ex) > 0 ? Math.Abs(vd.X - q.X) : Math.Abs(vd.Y - q.Y), op.Af.DistanciaSaidaOrigemM),
                EspacamentoMinimoPrumadasM = op.Af.EspacamentoMinimoPrumadasM,
                ToleranciaMesmaParedeM = op.Af.ToleranciaMesmaParedeM, AlinhamentoM = op.Af.AlinhamentoM, LarguraMaximaUM = op.Af.LarguraMaximaUM,
                FolgaObstaculoM = op.Af.FolgaObstaculoM, AlcanceParedeM = op.Af.AlcanceParedeM, ParedePorAparelho = op.Af.ParedePorAparelho,
                DiametroValvulaDescargaMm = op.Af.DiametroValvulaDescargaMm,
                AfastamentoColunasM = 0.0,                       // a coluna já está no afastamento certo
                DegrauCotaColunaM = op.Af.DegrauCotaColunaM,
                CotaPlanoFixaM = zRamal, PernaMinimaPontaM = op.Af.PernaMinimaPontaM, PernaMinimaInternaM = op.Af.PernaMinimaInternaM
            };
            var plano = GeradorTracadoAguaFria.Gerar(cena with { Aparelhos = new[] { vd }, CotaPisoM = p.Cota, Origem = origem }, opVd);
            foreach (var s in plano.Segmentos)
                segs.Add(s with { Rotulo = s.Rotulo.StartsWith("Descarga exclusiva", StringComparison.Ordinal) ? $"{p.Nome} - {s.Rotulo}" : $"{p.Nome} - Descarga exclusiva - {s.Rotulo}" });
            // o registro exclusivo já está no topo da coluna; os demais alertas do gerador seguem
            foreach (var a in plano.Alertas.Where(a => !a.StartsWith("Plano horizontal", StringComparison.Ordinal))) alertas.Add($"{p.Nome}: {a}");
            alertas.Add($"NBR 5626: '{vd.Nome}' ({p.Nome}) tem coluna exclusiva DN {dn.ToString("F0", PtBr)} mm direto do barrilete, com registro de gaveta próprio, sem dividir coluna com outro ponto.");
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
            var pisos = new List<Piso>();
            foreach (var g in grupos)
            {
                double cota = g.Average(a => a.CotaPisoM);
                var (sx, sy) = Shaft(g, cena.Paredes, cota);
                var p = new Piso { Cota = cota, SX = sx, SY = sy };
                foreach (var a in g)
                    if (RegraDescarga.Classificar(a) == TipoDescarga.ValvulaDescarga) p.Vds.Add(a); else p.Outros.Add(a);
                if (p.Outros.Count > 0)
                {
                    // a coluna desce DENTRO da parede, sobre a linha do tronco, afastada das prumadas dos aparelhos
                    var (ax, ay, ancorado) = GeradorTracadoAguaFria.AncorarNoTronco(cena with { Aparelhos = p.Outros, CotaPisoM = cota }, op.Af, sx, sy);
                    if (ancorado) { p.SX = ax; p.SY = ay; }
                }
                double z0 = PlanoCotas.CotaRamal(cota, cena.CotaForroM, op.Af.Cotas, out _) + op.Af.OffsetCotaM;
                var alturas = (p.Outros.Count > 0 ? p.Outros : p.Vds).Select(a => a.CotaPontoM);
                p.Ramal = PlanoCotas.AjustarParaPrumadas(z0, alturas, cota, cena.CotaForroM, out _, op.Af.PernaMinimaInternaM);
                pisos.Add(p);
            }
            return pisos.OrderByDescending(p => p.Cota).ToList();
        }

        /// <summary>
        /// Posição do shaft/parede hidráulica do pavimento: centro de carga (ponderado pelos pesos) levado ao eixo da parede mais próxima,
        /// do lado do ambiente (meia espessura + 5 cm). Sem parede, o próprio centro de carga.
        /// </summary>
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
