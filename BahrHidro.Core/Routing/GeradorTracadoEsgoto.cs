using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Hydraulic.Sewer;

namespace BahrHidro.Core.Routing
{
    public sealed class OpcoesTracadoEsgoto
    {
        public OpcoesRoteamento Roteamento { get; init; } = new();
        public string Sistema { get; init; } = "Esgoto Sanitário";
        /// <summary>Distância da saída do tubo de queda até o início do ramal (m).</summary>
        public double DistanciaSaidaOrigemM { get; init; } = 0.20;
        /// <summary>Entrada da caixa sifonada abaixo do piso (m).</summary>
        public double EntradaCaixaAbaixoPisoM { get; init; } = 0.08;
        /// <summary>Saída da caixa sifonada abaixo do piso (m).</summary>
        public double SaidaCaixaAbaixoPisoM { get; init; } = 0.14;
        /// <summary>Aparelhos de banheiro a até esta distância compartilham uma caixa sifonada (m).</summary>
        public double AlcanceCaixaM { get; init; } = 3.0;
        /// <summary>Lado dos catetos da junção a 45° (m). 0 desliga os 45° (junção a 90°).</summary>
        public double Junção45M { get; init; } = 0.15;
        /// <summary>Cota do eixo do coletor abaixo do piso quando não há tubo de queda informado (m).</summary>
        public double ColetorAbaixoPisoM { get; init; } = 0.24;
        public double AlinhamentoM { get; init; } = 0.02;
    }

    /// <summary>
    /// Cérebro do traçado de esgoto (NBR 8160), no Core. Estrutura em dois níveis:
    ///   nível 1: aparelhos de banheiro (lavatório, chuveiro, bidê, ralo) → CAIXA SIFONADA (um ramal secundário nunca vai direto ao tubo de queda);
    ///   nível 2: vasos, aparelhos de cozinha/lavanderia e as caixas sifonadas → tubo de queda.
    /// Cada nível é uma árvore de Steiner (tês, não tubos paralelos). O caimento é CONTÍNUO: a cota é calculada da raiz para as
    /// pontas (cota = cota do pai + declividade × comprimento), com a declividade mínima da norma para o DN, que é
    /// dimensionado pela soma de UHC a jusante. Junções horizontais saem a 45° (Y), com catetos de Junção45M.
    /// </summary>
    public static class GeradorTracadoEsgoto
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        private enum Grupo { Vaso, ServidaBanheiro, Cozinha }

        private sealed class Terminal
        {
            public string Id = "";
            public Ponto2 P;
            public double Uhc;
            public int DnMin;
            public double CotaAlvoM;      // cota máxima admitida para o fim do ramal (saída do aparelho/caixa)
            public AparelhoCena? Aparelho;
            public string? CaixaId;
        }

        private sealed class No { public Ponto2 P; public int Pai = -1; public double Dist; public double Z; public List<int> Vizinhos = new(); public double Uhc; public int DnMin; }

        private sealed class ArvoreResolvida
        {
            public List<No> Nos = new();
            public List<List<int>> Corridas = new();          // ids de nó, já cortadas nos tês
            public Dictionary<string, int> NoDoTerminal = new();
            public int Raiz;
            public int Tes;
            public List<Ponto2> PontosDeTe = new();
        }

        public static PlanoDeTracado Gerar(CenaHidraulica cena, OpcoesTracadoEsgoto? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) throw new ArgumentException("Nenhum aparelho na cena.", nameof(cena));
            op ??= new OpcoesTracadoEsgoto();
            var alertas = new List<string>();
            double piso = cena.CotaPisoM;

            // ---------- classificação
            var vasos = new List<AparelhoCena>(); var servidas = new List<AparelhoCena>(); var cozinha = new List<AparelhoCena>();
            foreach (var a in cena.Aparelhos)
                switch (Classificar(a)) { case Grupo.Vaso: vasos.Add(a); break; case Grupo.ServidaBanheiro: servidas.Add(a); break; default: cozinha.Add(a); break; }

            var segmentos = new List<SegmentoTracado>();
            var caixas = new List<CaixaSifonadaPlano>();
            var tes = new List<Ponto3>();
            var terminaisNivel2 = new List<Terminal>();

            // ---------- nível 1: caixas sifonadas
            var clusters = Agrupar(servidas, op.AlcanceCaixaM);
            int numCaixa = 0;
            foreach (var cl in clusters)
            {
                numCaixa++;
                string idCx = "CS-" + numCaixa.ToString("D2", CultureInfo.InvariantCulture);
                var pos = PosicaoDaCaixa(cl);
                var terms = cl.Select(a => new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = DnMinDe(a), Aparelho = a, CotaAlvoM = piso - 0.03 }).ToList();
                double zEntrada = piso - op.EntradaCaixaAbaixoPisoM;
                var arv = ResolverArvore(cena, op, terms, new Ponto2(pos.U, pos.V), zEntrada, 0, alertas, "caixa " + idCx);
                if (arv == null) { alertas.Add($"Caixa {idCx}: não foi possível rotear os aparelhos até a caixa."); continue; }

                double uhcCx = terms.Sum(t => t.Uhc);
                int dnCx = Nbr8160Tabelas.DnCaixaSifonada(uhcCx);
                var cxTopo = new Ponto3(pos.U, pos.V, piso);
                var cxEntrada = new Ponto3(pos.U, pos.V, zEntrada);
                var cxSaida = new Ponto3(pos.U, pos.V, piso - op.SaidaCaixaAbaixoPisoM);
                caixas.Add(new CaixaSifonadaPlano(idCx, cxTopo, cxEntrada, cxSaida, dnCx, cl.Select(a => a.Id).ToList()));
                EmitirArvore(arv, terms, op, piso, segmentos, tes, alertas, $"{op.Sistema} - ramal {idCx}");
                terminaisNivel2.Add(new Terminal { Id = idCx, P = new Ponto2(pos.U, pos.V), Uhc = uhcCx, DnMin = dnCx, CotaAlvoM = piso - op.SaidaCaixaAbaixoPisoM, CaixaId = idCx });
            }

            foreach (var a in vasos)
                terminaisNivel2.Add(new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = 100, Aparelho = a, CotaAlvoM = piso - 0.03 });
            foreach (var a in cozinha)
                terminaisNivel2.Add(new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = Math.Max(50, DnMinDe(a)), Aparelho = a, CotaAlvoM = piso - 0.03 });

            // ---------- nível 2: coletor até o tubo de queda
            Ponto2 raiz; double zRaiz;
            Ponto3? origem3 = null, saida3 = null;
            if (cena.Origem is OrigemCena o)
            {
                double l = Math.Sqrt(o.DirX * o.DirX + o.DirY * o.DirY);
                double dx = l < 0.05 ? 0 : o.DirX / l, dy = l < 0.05 ? 0 : o.DirY / l;
                origem3 = new Ponto3(o.X, o.Y, o.Z);
                saida3 = new Ponto3(o.X + dx * op.DistanciaSaidaOrigemM, o.Y + dy * op.DistanciaSaidaOrigemM, o.Z);
                raiz = new Ponto2(saida3.X, saida3.Y); zRaiz = o.Z;
            }
            else
            {
                var longe = terminaisNivel2.OrderByDescending(t => Math.Abs(t.P.U - terminaisNivel2.Average(x => x.P.U)) + Math.Abs(t.P.V - terminaisNivel2.Average(x => x.P.V))).First();
                raiz = longe.P; zRaiz = piso - op.ColetorAbaixoPisoM;
                alertas.Add("Nenhum tubo de queda informado: o coletor termina num ponto virtual no aparelho mais afastado. Ligue-o ao tubo de queda depois.");
            }

            var arv2 = terminaisNivel2.Count > 0 ? ResolverArvore(cena, op, terminaisNivel2, raiz, zRaiz, 0, alertas, "coletor") : null;
            if (arv2 != null)
            {
                if (origem3 != null && saida3 != null)
                {
                    double uhcTotal = terminaisNivel2.Sum(t => t.Uhc);
                    int dnTotal = DnPorUhc(uhcTotal, terminaisNivel2.Max(t => t.DnMin));
                    segmentos.Add(new SegmentoTracado($"{op.Sistema} - ligação ao tubo de queda", op.Sistema, dnTotal, 0, new[] { origem3, saida3 }));
                }
                EmitirArvore(arv2, terminaisNivel2, op, piso, segmentos, tes, alertas, $"{op.Sistema} - coletor");

                foreach (var cx in caixas)
                {
                    var n = arv2.NoDoTerminal.TryGetValue(cx.Id, out int id) ? arv2.Nos[id] : null;
                    if (n == null) continue;
                    double zChegada = n.Z;
                    if (zChegada < cx.Saida.Z - 1e-3)
                        segmentos.Add(new SegmentoTracado($"{op.Sistema} - saída {cx.Id}", op.Sistema, cx.DnSaidaMm < 50 ? 50 : cx.DnSaidaMm, 0,
                            new[] { cx.Saida, new Ponto3(cx.Saida.X, cx.Saida.Y, zChegada) }));
                    if (zChegada > cx.Saida.Z + 1e-6)
                        alertas.Add($"Caixa {cx.Id}: o caimento exige a cota {(zChegada - piso).ToString("F2", PtBr)} m na saída, acima da saída da caixa ({(cx.Saida.Z - piso).ToString("F2", PtBr)} m). Rebaixe o coletor ou aproxime a caixa do tubo de queda.");
                }
            }
            else alertas.Add("Coletor: não foi possível rotear (obstáculos).");

            alertas.Add($"Esgoto NBR 8160: {vasos.Count} vaso(s), {caixas.Count} caixa(s) sifonada(s), {cozinha.Count} ponto(s) de cozinha/lavanderia; caimento contínuo da ponta ao tubo de queda.");
            return new PlanoDeTracado(segmentos, alertas, tes, caixas);
        }

        // ================================================================= árvore: Steiner + 45° + cotas
        private static ArvoreResolvida? ResolverArvore(CenaHidraulica cena, OpcoesTracadoEsgoto op, List<Terminal> terms, Ponto2 raiz, double zRaiz, double _, List<string> alertas, string rotulo)
        {
            double piso = cena.CotaPisoM;
            var retsObs = cena.Obstaculos
                .Where(o => o.MaxZ >= piso - 0.6 && o.MinZ <= piso)
                .Select(o => new Retangulo2(o.MinX, o.MaxX, o.MinY, o.MaxY).Expandir(0.05)).ToList();
            var paredes = cena.Paredes.Where(w => w.ZMaxM >= piso && w.ZMinM <= piso + 0.5)
                .Select(w => new ParedePlano(new Ponto2(w.X1, w.Y1), new Ponto2(w.X2, w.Y2))).ToList();

            var chaves = terms.Select(t => t.P).Append(raiz).ToList();
            var grade = GradeHanan.Criar(chaves, retsObs, paredes, op.Roteamento);
            foreach (var c in chaves) { int no = grade.NoExato(c); if (no >= 0) grade.Liberar(no); }
            var arvore = ArvoreSteiner.Construir(grade, raiz, terms.Select(t => (t.Id, t.P)).ToList(), op.Roteamento);
            foreach (var id in arvore.NaoRoteados) alertas.Add($"{rotulo}: '{id}' sem caminho livre.");

            var ramos = arvore.Ramos.Where(r => r.Roteado).ToList();
            if (ramos.Count == 0) return null;
            var bruto = ramos.Select(r => (IReadOnlyList<Ponto2>)r.Pontos).ToList();
            var alinhado = PosProcessadorTracado.AlinharCoordenadas(bruto, op.AlinhamentoM, chaves.Select(c => c.U), chaves.Select(c => c.V))
                .Select(p => PosProcessadorTracado.Limpar(p)).ToList();
            var polis = Intactas(alinhado, raiz) ? alinhado : bruto.Select(p => p.ToList()).ToList();

            // 1ª passada: topologia a 90° só para descobrir o sentido do fluxo em cada junção
            var passada1 = Montar(polis.Select(p => p.ToList()).ToList(), ramos.Select(r => r.TerminalId).ToList(), raiz, terms);
            if (op.Junção45M > 0 && passada1 != null)
                polis = Aplicar45(polis, passada1, raiz, op.Junção45M, alertas, rotulo);

            if (op.Junção45M > 0)
                polis = Chanfrar90(polis, op.Junção45M);

            var final = Montar(polis, ramos.Select(r => r.TerminalId).ToList(), raiz, terms);
            if (final == null) return null;

            // ---- UHC a jusante, DN e cotas (da raiz para as pontas)
            var ordem = Enumerable.Range(0, final.Nos.Count).Where(i => final.Nos[i].Dist < double.MaxValue).OrderBy(i => final.Nos[i].Dist).ToList();
            foreach (var t in terms) if (final.NoDoTerminal.TryGetValue(t.Id, out int idT)) { final.Nos[idT].Uhc += t.Uhc; final.Nos[idT].DnMin = Math.Max(final.Nos[idT].DnMin, t.DnMin); }
            for (int k = ordem.Count - 1; k >= 0; k--)
            {
                var n = final.Nos[ordem[k]];
                if (n.Pai >= 0) { final.Nos[n.Pai].Uhc += n.Uhc; final.Nos[n.Pai].DnMin = Math.Max(final.Nos[n.Pai].DnMin, n.DnMin); }
            }
            final.Nos[final.Raiz].Z = zRaiz;
            foreach (int i in ordem)
            {
                var n = final.Nos[i];
                if (n.Pai < 0) continue;
                var pai = final.Nos[n.Pai];
                double len = Math.Abs(n.P.U - pai.P.U) + Math.Abs(n.P.V - pai.P.V);
                if (Math.Min(Math.Abs(n.P.U - pai.P.U), Math.Abs(n.P.V - pai.P.V)) > 1e-6) len = Math.Sqrt(Math.Pow(n.P.U - pai.P.U, 2) + Math.Pow(n.P.V - pai.P.V, 2));
                int dn = DnPorUhc(n.Uhc, n.DnMin);
                n.Z = pai.Z + Nbr8160Tabelas.DeclividadeMinimaPercent(dn) / 100.0 * len;
            }
            return final;
        }

        /// <summary>
        /// NBR 8160: mudança de direção horizontal com duas curvas de 45° (nunca joelho de 90°). Cada canto de 90° vira uma diagonal
        /// de 45°; só é feito quando as duas pernas têm 2d ou mais e nenhuma ponta de ramo (junção/terminal) cai a menos de d do canto.
        /// </summary>
        private static List<List<Ponto2>> Chanfrar90(List<List<Ponto2>> polis, double d)
        {
            var pontas = polis.SelectMany(p => p.Count == 0 ? Array.Empty<Ponto2>() : new[] { p[0], p[^1] }).ToList();
            var saida = new List<List<Ponto2>>();
            foreach (var p in polis)
            {
                var r = new List<Ponto2> { p[0] };
                for (int i = 1; i < p.Count - 1; i++)
                {
                    var a = p[i - 1]; var c = p[i]; var b = p[i + 1];
                    double ux = c.U - a.U, uy = c.V - a.V, vx = b.U - c.U, vy = b.V - c.V;
                    double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
                    bool reto90 = lu > 1e-6 && lv > 1e-6 && Math.Abs(ux * vx + uy * vy) < 1e-6 * lu * lv;
                    bool cabe = lu >= 2 * d - 1e-9 && lv >= 2 * d - 1e-9;
                    bool livre = !pontas.Any(q => !Igual(q, a) && !Igual(q, b) && !Igual(q, c) && (Perto(q, c, d)));
                    if (reto90 && cabe && livre)
                    {
                        r.Add(new Ponto2(c.U - ux / lu * d, c.V - uy / lu * d));
                        r.Add(new Ponto2(c.U + vx / lv * d, c.V + vy / lv * d));
                    }
                    else r.Add(c);
                }
                if (p.Count > 1) r.Add(p[^1]);
                saida.Add(r);
            }
            return saida;
        }

        private static bool Perto(Ponto2 q, Ponto2 c, double d) => Math.Abs(q.U - c.U) < d - 1e-9 && Math.Abs(q.V - c.V) < d - 1e-9;

        /// <summary>Insere as junções nos hospedeiros, monta o grafo e calcula pai/distância a partir da raiz.</summary>
        private static ArvoreResolvida? Montar(List<List<Ponto2>> polis, List<string> ids, Ponto2 raiz, List<Terminal> terms)
        {
            var r = new ArvoreResolvida();
            var cortes = polis.Select(_ => new SortedSet<int>()).ToList();
            for (int k = 0; k < polis.Count; k++)
            {
                var j = polis[k][^1];
                if (Igual(j, raiz)) continue;
                if (polis[k].Count == 1) j = polis[k][0];
                bool achou = false;
                for (int h = 0; h < polis.Count && !achou; h++)
                {
                    if (h == k) continue;
                    var host = polis[h];
                    for (int s = 0; s < host.Count; s++)
                    {
                        if (Igual(host[s], j)) { achou = true; break; }
                        if (s + 1 < host.Count && SobreSegmento(host[s], host[s + 1], j)) { host.Insert(s + 1, j); achou = true; break; }
                    }
                }
                if (achou && !r.PontosDeTe.Any(t => Igual(t, j))) r.PontosDeTe.Add(j);
            }

            var indice = new Dictionary<(long, long), int>();
            int No(Ponto2 p)
            {
                var chave = ((long)Math.Round(p.U * 10000), (long)Math.Round(p.V * 10000));
                if (!indice.TryGetValue(chave, out int id)) { id = r.Nos.Count; indice[chave] = id; r.Nos.Add(new No { P = p, Dist = double.MaxValue }); }
                return id;
            }
            foreach (var p in polis)
                for (int i = 0; i < p.Count; i++)
                {
                    int a = No(p[i]);
                    if (i + 1 < p.Count) { int b = No(p[i + 1]); if (a != b) { if (!r.Nos[a].Vizinhos.Contains(b)) r.Nos[a].Vizinhos.Add(b); if (!r.Nos[b].Vizinhos.Contains(a)) r.Nos[b].Vizinhos.Add(a); } }
                }
            r.Raiz = No(raiz);

            var fila = new Queue<int>();
            r.Nos[r.Raiz].Dist = 0; fila.Enqueue(r.Raiz);
            while (fila.Count > 0)
            {
                int a = fila.Dequeue();
                foreach (int b in r.Nos[a].Vizinhos.OrderBy(x => x))
                {
                    double d = r.Nos[a].Dist + Math.Sqrt(Math.Pow(r.Nos[a].P.U - r.Nos[b].P.U, 2) + Math.Pow(r.Nos[a].P.V - r.Nos[b].P.V, 2));
                    if (d < r.Nos[b].Dist - 1e-9) { r.Nos[b].Dist = d; r.Nos[b].Pai = a; fila.Enqueue(b); }
                }
            }
            for (int k = 0; k < ids.Count; k++) r.NoDoTerminal[ids[k]] = No(polis[k][0]);

            // corridas: cada polilinha cortada nos nós com 3+ vizinhos
            foreach (var p in polis)
            {
                var atual = new List<int>();
                for (int i = 0; i < p.Count; i++)
                {
                    int id = No(p[i]);
                    atual.Add(id);
                    if (i > 0 && i < p.Count - 1 && r.Nos[id].Vizinhos.Count >= 3) { r.Corridas.Add(atual); atual = new List<int> { id }; }
                }
                if (atual.Count >= 2) r.Corridas.Add(atual);
            }
            r.Tes = r.PontosDeTe.Count;
            return r.Nos.All(n => n.Dist < double.MaxValue) ? r : null;
        }

        /// <summary>Junções horizontais a 45°: o ramo chega à calha pelo cateto de 45° no sentido do fluxo (Y, não T).</summary>
        private static List<List<Ponto2>> Aplicar45(List<List<Ponto2>> polis, ArvoreResolvida g, Ponto2 raiz, double d, List<string> alertas, string rotulo)
        {
            var saida = polis.Select(p => p.ToList()).ToList();
            for (int k = 0; k < saida.Count; k++)
            {
                var p = saida[k];
                if (p.Count < 2) continue;
                var j = p[^1];
                if (Igual(j, raiz)) continue;
                int idJ = g.Nos.FindIndex(n => Igual(n.P, j));
                if (idJ < 0 || g.Nos[idJ].Vizinhos.Count != 3) continue;

                // vizinho do tronco = o que NÃO é o ponto anterior do ramo; o pai (a jusante) é o mais próximo da raiz
                var anterior = p[^2];
                var hospedeiros = g.Nos[idJ].Vizinhos.Where(v => !Igual(g.Nos[v].P, anterior)).ToList();
                if (hospedeiros.Count != 2) continue;
                int idPai = g.Nos[idJ].Pai;
                if (idPai < 0 || !hospedeiros.Contains(idPai)) continue;
                var pai = g.Nos[idPai].P;

                double fu = pai.U - j.U, fv = pai.V - j.V, fl = Math.Sqrt(fu * fu + fv * fv);
                double au = anterior.U - j.U, av = anterior.V - j.V, al = Math.Sqrt(au * au + av * av);
                if (fl < d + 0.10 || al < d + 0.05) continue;
                fu /= fl; fv /= fl; au /= al; av /= al;
                if (Math.Abs(fu * au + fv * av) > 1e-6) continue;   // só junções perpendiculares

                var j2 = new Ponto2(j.U + fu * d, j.V + fv * d);
                var kk = new Ponto2(j.U + au * d, j.V + av * d);
                // o tronco deve ser reto de J até J2 (sem vértice entre eles) e o ponto J não pode ser um vértice original do tronco
                bool jEraVerticeDeTronco = false;
                for (int h = 0; h < polis.Count && !jEraVerticeDeTronco; h++) if (h != k) jEraVerticeDeTronco = polis[h].Any(q => Igual(q, j));
                if (jEraVerticeDeTronco) continue;

                p.RemoveAt(p.Count - 1);
                p.Add(kk); p.Add(j2);
            }
            return saida;
        }

        // ================================================================= saída
        private static void EmitirArvore(ArvoreResolvida arv, List<Terminal> terms, OpcoesTracadoEsgoto op, double piso, List<SegmentoTracado> segmentos, List<Ponto3> tes, List<string> alertas, string rotulo)
        {
            int n = 0;
            foreach (var corrida in arv.Corridas)
            {
                var pts = corrida.Select(i => new Ponto3(arv.Nos[i].P.U, arv.Nos[i].P.V, arv.Nos[i].Z)).ToList();
                var noJusante = arv.Nos[corrida[0]].Dist <= arv.Nos[corrida[^1]].Dist ? arv.Nos[corrida[^1]] : arv.Nos[corrida[0]];
                int dn = DnPorUhc(noJusante.Uhc, noJusante.DnMin);
                n++;
                segmentos.Add(new SegmentoTracado($"{rotulo} ({n})", op.Sistema, dn, Nbr8160Tabelas.DeclividadeMinimaPercent(dn), pts));
            }
            foreach (var p in arv.PontosDeTe)
            {
                var no = arv.Nos.First(x => Igual(x.P, p));
                tes.Add(new Ponto3(p.U, p.V, no.Z));
            }

            // descida vertical: saída do aparelho (no piso) até o início do ramal
            foreach (var t in terms)
            {
                if (t.Aparelho == null || !arv.NoDoTerminal.TryGetValue(t.Id, out int id)) continue;
                double zFim = arv.Nos[id].Z;
                var a = t.Aparelho;
                if (zFim > t.CotaAlvoM + 1e-6)
                {
                    alertas.Add($"'{a.Nome}': o caimento exige a cota {(zFim - piso).ToString("F2", PtBr)} m no início do ramal, acima do limite de {(t.CotaAlvoM - piso).ToString("F2", PtBr)} m. Reduza o comprimento do ramal ou rebaixe o coletor.");
                    continue;
                }
                int dnV = DnPorUhc(t.Uhc, t.DnMin);
                segmentos.Add(new SegmentoTracado($"{op.Sistema} - descida {a.Nome}", op.Sistema, dnV, 0,
                    new[] { new Ponto3(a.X, a.Y, a.CotaPisoM), new Ponto3(a.X, a.Y, zFim) }, a.Id));
            }
        }

        // ================================================================= auxiliares
        private static Grupo Classificar(AparelhoCena a)
        {
            string t = Normalizar(a.Categoria + " " + a.Nome);
            if (t.Contains("vaso") || t.Contains("bacia") || t.Contains("sanit") && !t.Contains("caixa")) return Grupo.Vaso;
            if (t.Contains("chuveiro") || t.Contains("ducha") || t.Contains("lavat") || t.Contains("bide") || t.Contains("banheira") || t.Contains("ralo") || t.Contains("lavabo"))
                return Grupo.ServidaBanheiro;
            return Grupo.Cozinha;
        }

        private static double UhcDe(AparelhoCena a)
        {
            var t = Nbr8160Tabelas.ClassificarAparelho(a.Categoria + " " + a.Nome) ?? Nbr8160Tabelas.ClassificarAparelho(a.Nome) ?? Nbr8160Tabelas.ClassificarAparelho(a.Categoria);
            if (t != null) return t.Uhc;
            return Classificar(a) switch { Grupo.Vaso => 6, Grupo.ServidaBanheiro => 1, _ => 3 };
        }

        private static int DnMinDe(AparelhoCena a)
        {
            var t = Nbr8160Tabelas.ClassificarAparelho(a.Categoria + " " + a.Nome) ?? Nbr8160Tabelas.ClassificarAparelho(a.Nome);
            if (t != null) return t.DnMinimoRamalDescarga;
            return Classificar(a) switch { Grupo.Vaso => 100, Grupo.ServidaBanheiro => 40, _ => 50 };
        }

        private static int DnPorUhc(double uhc, int dnMin)
        {
            try { return uhc <= 160 ? Nbr8160Tabelas.DnRamalDeEsgoto(Math.Max(uhc, 0.5), dnMin) : Nbr8160Tabelas.DnSubcoletor(uhc, 1.0); }
            catch (NormativeLimitException) { return Math.Max(150, dnMin); }
        }

        private static List<List<AparelhoCena>> Agrupar(List<AparelhoCena> pts, double alcance)
        {
            var grupos = new List<List<AparelhoCena>>();
            var restantes = pts.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
            while (restantes.Count > 0)
            {
                var g = new List<AparelhoCena> { restantes[0] };
                restantes.RemoveAt(0);
                bool cresceu = true;
                while (cresceu)
                {
                    cresceu = false;
                    foreach (var r in restantes.ToList())
                        if (g.Any(x => Math.Sqrt(Math.Pow(x.X - r.X, 2) + Math.Pow(x.Y - r.Y, 2)) <= alcance)) { g.Add(r); restantes.Remove(r); cresceu = true; }
                }
                grupos.Add(g);
            }
            return grupos;
        }

        private static Ponto2 PosicaoDaCaixa(List<AparelhoCena> cl)
        {
            double cx = cl.Average(a => a.X), cy = cl.Average(a => a.Y);
            if (cl.Count == 1) { var a = cl[0]; double l = Math.Sqrt(a.DirX * a.DirX + a.DirY * a.DirY); return l < 0.05 ? new Ponto2(cx + 0.25, cy) : new Ponto2(cx + a.DirX / l * 0.25, cy + a.DirY / l * 0.25); }
            // caixa fora de cima de um aparelho
            for (int i = 0; i < 8 && cl.Any(a => Math.Abs(a.X - cx) < 0.15 && Math.Abs(a.Y - cy) < 0.15); i++) cx += 0.25;
            return new Ponto2(Math.Round(cx, 3), Math.Round(cy, 3));
        }

        private static string Normalizar(string s)
        {
            var d = (s ?? "").ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
            return new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        }

        private static bool Igual(Ponto2 a, Ponto2 b) => Math.Abs(a.U - b.U) < 1e-6 && Math.Abs(a.V - b.V) < 1e-6;

        private static bool SobreSegmento(Ponto2 a, Ponto2 b, Ponto2 p)
        {
            if (Math.Abs(a.U - b.U) < 1e-6) return Math.Abs(p.U - a.U) < 1e-6 && p.V > Math.Min(a.V, b.V) + 1e-6 && p.V < Math.Max(a.V, b.V) - 1e-6;
            if (Math.Abs(a.V - b.V) < 1e-6) return Math.Abs(p.V - a.V) < 1e-6 && p.U > Math.Min(a.U, b.U) + 1e-6 && p.U < Math.Max(a.U, b.U) - 1e-6;
            return false;
        }

        private static bool Intactas(IReadOnlyList<List<Ponto2>> polis, Ponto2 raiz)
        {
            for (int k = 0; k < polis.Count; k++)
            {
                if (polis[k].Count < 2) continue;
                var j = polis[k][^1];
                if (Igual(j, raiz)) continue;
                bool ok = false;
                for (int h = 0; h < polis.Count && !ok; h++)
                {
                    if (h == k) continue;
                    for (int s = 0; s < polis[h].Count && !ok; s++)
                        ok = Igual(polis[h][s], j) || (s + 1 < polis[h].Count && SobreSegmento(polis[h][s], polis[h][s + 1], j));
                }
                if (!ok) return false;
            }
            return true;
        }
    }
}
