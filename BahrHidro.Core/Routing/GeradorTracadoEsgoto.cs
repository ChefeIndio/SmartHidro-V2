using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Hydraulic.Sewer;

namespace BahrHidro.Core.Routing
{
    public sealed class OpcoesTracadoEsgoto
    {
        /// <summary>Roteador do plano. Entre duas conexões o tubo tem ≥ 0,45 m: cabem duas curvas de 45° (0,15 m cada) e ainda sobram 0,15 m retos.</summary>
        public OpcoesRoteamento Roteamento { get; init; } = new() { TrechoMinimoEntreConexoesM = 0.45 };
        public string Sistema { get; init; } = "Esgoto Sanitário";
        /// <summary>Distância da saída do tubo de queda até o início do coletor (m). ≥ 0,36 m para caber a junção a 45° logo na saída.</summary>
        public double DistanciaSaidaOrigemM { get; init; } = 0.50;
        /// <summary>Profundidade MÁXIMA (mais rasa) da entrada da caixa sifonada abaixo do piso (m); a caixa desce o que o caimento exigir.</summary>
        public double EntradaCaixaAbaixoPisoM { get; init; } = 0.08;
        /// <summary>Desnível entre a entrada e a saída da caixa sifonada (m).</summary>
        public double SaidaCaixaAbaixoEntradaM { get; init; } = 0.06;
        /// <summary>Aparelhos de banheiro a até esta distância compartilham uma caixa sifonada (m).</summary>
        public double AlcanceCaixaM { get; init; } = 3.0;
        /// <summary>Cateto das curvas e junções a 45° (m). 0 desliga os 45° (não recomendado: a NBR 8160 não admite 90° na horizontal).</summary>
        public double Junção45M { get; init; } = 0.15;
        /// <summary>Cota do eixo do coletor abaixo do piso quando não há tubo de queda informado (m).</summary>
        public double ColetorAbaixoPisoM { get; init; } = 0.24;
        public double AlinhamentoM { get; init; } = 0.02;
        /// <summary>Menor descida vertical do conector do aparelho até o ramal (m): perna de ponta, só há joelho de um lado.</summary>
        public double DescidaMinimaAparelhoM { get; init; } = ComprimentoMinimoTrecho.MinimoPontaAparelhoM;
        /// <summary>Menor tubo reto entre duas conexões (m).</summary>
        public double PernaMinimaM { get; init; } = ComprimentoMinimoTrecho.MinimoM;
        /// <summary>Declividade máxima admitida (%).</summary>
        public double DeclividadeMaximaPercent { get; init; } = 5.0;
    }

    /// <summary>
    /// Cérebro do traçado de esgoto (NBR 8160), no Core. Dois níveis:
    ///   nível 1: aparelhos de banheiro (lavatório, chuveiro, bidê, ralo) → CAIXA SIFONADA (secundário nunca vai direto ao tubo de queda);
    ///   nível 2: vasos (DN 100), cozinha/lavanderia e as caixas sifonadas → tubo de queda.
    /// Cada nível é uma árvore de Steiner. Depois de roteada, a árvore vira um GRAFO sobre o qual:
    ///   • cada curva de 90° vira duas de 45° (chanfro de cateto d) e cada derivação em T vira Y a 45° (a diagonal sai de K = I + d·â e entra no
    ///     tronco em J₂ = I + d·f̂, com I = interseção dos eixos e f̂ o sentido do fluxo); a confluência de dois ramos opostos num tronco perpendicular vira
    ///     junção dupla a 45°. O consumo de cada perna é limitado a (L − 0,15)/2 em cada ponta: sobram sempre ≥ 0,15 m retos entre conexões;
    ///   • as cotas são calculadas da saída para as pontas: z(d) = z₀ + i·d, com i = 2 % (DN ≤ 75) ou 1 % (DN ≥ 100) — caimento CONTÍNUO, sem
    ///     contracaimento. A caixa sifonada é posicionada DEPOIS do coletor, na cota que o coletor realmente tem ali.
    /// O quadro de cálculo é o das paredes (prédio girado vira rotação rígida), então 0°/45°/90° valem em relação à alvenaria.
    /// </summary>
    public static class GeradorTracadoEsgoto
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
        private const double RaizDe2 = 1.4142135623730951;

        private enum Grupo { Vaso, ServidaBanheiro, Cozinha }

        private sealed class Terminal
        {
            public string Id = "";
            public Ponto2 P;
            public double Uhc;
            public int DnMin;
            public AparelhoCena? Aparelho;
            public string? CaixaId;
        }

        private sealed class No { public Ponto2 P; public int Pai = -1; public double Dist = double.MaxValue; public double Z; public List<int> Vizinhos = new(); public double Uhc; public int DnMin; public bool Terminal; }

        private sealed class ArvoreResolvida
        {
            public List<No> Nos = new();
            public List<List<int>> Corridas = new();          // ids de nó, cortadas nos tês, nos pés de prumada e na saída
            public Dictionary<string, int> NoDoTerminal = new();
            public int Raiz;                                   // nó de onde o fluxo sai (tubo de queda ou raiz virtual)
            public int NoSaida = -1;                           // ponto 0,50 m à frente do tubo de queda (início do coletor), quando há origem
            public List<Ponto2> PontosDeTe = new();
            public List<string> Avisos = new();
        }

        /// <summary>
        /// Entrada pública. O traçado é calculado no quadro ortogonal das PAREDES (como a água fria): em prédio girado, tudo é rotacionado para
        /// o quadro local, resolvido ali (retas a 0°/90°, diagonais a 45° exatos) e devolvido ao mundo por rotação rígida, que preserva os ângulos.
        /// </summary>
        public static PlanoDeTracado Gerar(CenaHidraulica cena, OpcoesTracadoEsgoto? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            if (cena.Aparelhos.Count == 0) throw new ArgumentException("Nenhum aparelho na cena.", nameof(cena));
            double theta = QuadroOrtogonal.EstimarAngulo(cena.Paredes.Select(w => (w.X2 - w.X1, w.Y2 - w.Y1, w.Comprimento)));
            if (Math.Abs(theta) < 1e-12) return GerarLocal(cena, op);

            Ponto2 L(double x, double y) => QuadroOrtogonal.ParaLocal(x, y, theta);
            var local = new CenaHidraulica(
                cena.Aparelhos.Select(a => { var p = L(a.X, a.Y); var d = L(a.DirX, a.DirY); return a with { X = p.U, Y = p.V, DirX = d.U, DirY = d.V }; }).ToList(),
                cena.Paredes.Select(w => { var a = L(w.X1, w.Y1); var b = L(w.X2, w.Y2); return w with { X1 = a.U, Y1 = a.V, X2 = b.U, Y2 = b.V }; }).ToList(),
                cena.Obstaculos.Select(o =>
                {
                    var c = new[] { L(o.MinX, o.MinY), L(o.MinX, o.MaxY), L(o.MaxX, o.MinY), L(o.MaxX, o.MaxY) };
                    return o with { MinX = c.Min(q => q.U), MaxX = c.Max(q => q.U), MinY = c.Min(q => q.V), MaxY = c.Max(q => q.V) };
                }).ToList(),
                cena.CotaPisoM, cena.CotaForroM,
                cena.Origem is OrigemCena og ? (og with { X = L(og.X, og.Y).U, Y = L(og.X, og.Y).V, DirX = L(og.DirX, og.DirY).U, DirY = L(og.DirX, og.DirY).V }) : null,
                cena.RedesExistentes);

            var pl = GerarLocal(local, op);
            Ponto3 W(Ponto3 q) { var (x, y) = QuadroOrtogonal.ParaMundo(q.X, q.Y, theta); return new Ponto3(x, y, q.Z); }
            var alertas = pl.Alertas.ToList();
            alertas.Insert(0, $"Prédio girado {(theta * 180 / Math.PI).ToString("F1", PtBr)}° em relação aos eixos do projeto: esgoto alinhado às paredes (diagonais de 45° em relação a elas).");
            return new PlanoDeTracado(
                pl.Segmentos.Select(sg => sg with { Pontos = sg.Pontos.Select(W).ToList() }).ToList(), alertas,
                pl.PontosDeTe.Select(W).ToList(),
                pl.CaixasSifonadas.Select(c => c with { Topo = W(c.Topo), Entrada = W(c.Entrada), Saida = W(c.Saida) }).ToList(),
                pl.RegistrosAuto);
        }

        private static PlanoDeTracado GerarLocal(CenaHidraulica cena, OpcoesTracadoEsgoto? op)
        {
            op ??= new OpcoesTracadoEsgoto();
            var alertas = new List<string>();
            double piso = cena.CotaPisoM;

            // ---------- classificação
            var vasos = new List<AparelhoCena>(); var servidas = new List<AparelhoCena>(); var cozinha = new List<AparelhoCena>();
            foreach (var a in cena.Aparelhos)
                switch (Classificar(a)) { case Grupo.Vaso: vasos.Add(a); break; case Grupo.ServidaBanheiro: servidas.Add(a); break; default: cozinha.Add(a); break; }

            // ---------- nível 1 (geometria): caixas sifonadas e seus ramais
            var caixasInfo = new List<(string Id, Ponto2 Pos, List<AparelhoCena> Cl, List<Terminal> Terms, ArvoreResolvida Arv, double Uhc, int Dn)>();
            int numCaixa = 0;
            foreach (var cl in Agrupar(servidas, op.AlcanceCaixaM))
            {
                numCaixa++;
                string idCx = "CS-" + numCaixa.ToString("D2", CultureInfo.InvariantCulture);
                var pos = PosicaoDaCaixa(cl);
                var terms = cl.Select(a => new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = DnMinDe(a), Aparelho = a }).ToList();
                var arv = GerarGeometria(cena, op, terms, new Ponto2(pos.U, pos.V), null, alertas, "caixa " + idCx);
                if (arv == null) { alertas.Add($"Caixa {idCx}: não foi possível rotear os aparelhos até a caixa."); continue; }
                double uhcCx = terms.Sum(t => t.Uhc);
                caixasInfo.Add((idCx, new Ponto2(pos.U, pos.V), cl, terms, arv, uhcCx, Nbr8160Tabelas.DnCaixaSifonada(uhcCx)));
            }

            var terminaisNivel2 = caixasInfo.Select(c => new Terminal { Id = c.Id, P = c.Pos, Uhc = c.Uhc, DnMin = c.Dn, CaixaId = c.Id }).ToList();
            foreach (var a in vasos)
                terminaisNivel2.Add(new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = 100, Aparelho = a });
            foreach (var a in cozinha)
                terminaisNivel2.Add(new Terminal { Id = a.Id, P = new Ponto2(a.X, a.Y), Uhc = UhcDe(a), DnMin = Math.Max(50, DnMinDe(a)), Aparelho = a });

            // ---------- nível 2 (geometria): coletor até o tubo de queda
            Ponto2 raiz; double zRaiz;
            Ponto3? origem3 = null; Ponto2? origemPt = null;
            if (cena.Origem is OrigemCena o)
            {
                double l = Math.Sqrt(o.DirX * o.DirX + o.DirY * o.DirY);
                double dx = l < 0.05 ? 1 : o.DirX / l, dy = l < 0.05 ? 0 : o.DirY / l;
                origem3 = new Ponto3(o.X, o.Y, o.Z);
                origemPt = new Ponto2(o.X, o.Y);
                raiz = new Ponto2(o.X + dx * op.DistanciaSaidaOrigemM, o.Y + dy * op.DistanciaSaidaOrigemM); zRaiz = o.Z;
            }
            else
            {
                double mu = terminaisNivel2.Count == 0 ? 0 : terminaisNivel2.Average(x => x.P.U), mv = terminaisNivel2.Count == 0 ? 0 : terminaisNivel2.Average(x => x.P.V);
                var longe = terminaisNivel2.OrderByDescending(t => Math.Abs(t.P.U - mu) + Math.Abs(t.P.V - mv)).FirstOrDefault();
                raiz = longe?.P ?? new Ponto2(0, 0); zRaiz = piso - op.ColetorAbaixoPisoM;
                alertas.Add("Nenhum tubo de queda informado: o coletor termina num ponto virtual no aparelho mais afastado. Ligue-o ao tubo de queda depois.");
            }

            var segmentos = new List<SegmentoTracado>();
            var tes = new List<Ponto3>();
            ArvoreResolvida? arv2 = terminaisNivel2.Count > 0 ? GerarGeometria(cena, op, terminaisNivel2, raiz, origemPt, alertas, "coletor") : null;
            if (arv2 == null) { alertas.Add("Coletor: não foi possível rotear (obstáculos)."); return new PlanoDeTracado(segmentos, alertas, tes, new List<CaixaSifonadaPlano>()); }

            // ---------- cotas do coletor (da saída para as pontas) e da caixa sifonada (a partir da cota que o coletor tem nela)
            ResolverCotas(arv2, terminaisNivel2, zRaiz);
            EmitirArvore(arv2, terminaisNivel2, op, piso, segmentos, tes, alertas, $"{op.Sistema} - coletor");

            var caixas = new List<CaixaSifonadaPlano>();
            foreach (var c in caixasInfo)
            {
                if (!arv2.NoDoTerminal.TryGetValue(c.Id, out int idNo)) continue;
                double zChegada = arv2.Nos[idNo].Z;
                // saída da caixa = cota do coletor ali (sem degrau); a entrada fica 6 cm acima, até no máximo a 8 cm do piso
                double entrada = Math.Min(piso - op.EntradaCaixaAbaixoPisoM, zChegada + op.SaidaCaixaAbaixoEntradaM);
                double saida = entrada - op.SaidaCaixaAbaixoEntradaM;
                if (saida > zChegada + 1e-6)
                {
                    double degrau = saida - zChegada;
                    if (degrau < op.PernaMinimaM - 1e-9)   // degrau entre 0 e 0,15 m: abaixa a caixa até a cota do coletor
                    { saida = zChegada; entrada = saida + op.SaidaCaixaAbaixoEntradaM; }
                }
                else if (saida < zChegada - 1e-6)
                    alertas.Add($"Caixa {c.Id}: o caimento exige a cota {(zChegada - piso).ToString("F2", PtBr)} m na saída, acima da saída da caixa ({(saida - piso).ToString("F2", PtBr)} m). Rebaixe o coletor ou aproxime a caixa do tubo de queda.");

                ResolverCotas(c.Arv, c.Terms, entrada);
                var cxTopo = new Ponto3(c.Pos.U, c.Pos.V, piso);
                caixas.Add(new CaixaSifonadaPlano(c.Id, cxTopo, new Ponto3(c.Pos.U, c.Pos.V, entrada), new Ponto3(c.Pos.U, c.Pos.V, saida), c.Dn, c.Cl.Select(a => a.Id).ToList()));
                EmitirArvore(c.Arv, c.Terms, op, piso, segmentos, tes, alertas, $"{op.Sistema} - ramal {c.Id}");
                if (saida > zChegada + 1e-3)
                    segmentos.Add(new SegmentoTracado($"{op.Sistema} - saída {c.Id}", op.Sistema, c.Dn < 50 ? 50 : c.Dn, 0,
                        new[] { new Ponto3(c.Pos.U, c.Pos.V, saida), new Ponto3(c.Pos.U, c.Pos.V, zChegada) }));
                if (entrada < piso - 0.20 - 1e-6)
                    alertas.Add($"Caixa {c.Id}: o caimento do ramal leva a entrada a {(piso - entrada).ToString("F2", PtBr)} m abaixo do piso; confira o rebaixo/altura da caixa sifonada.");
            }

            alertas.Add($"Esgoto NBR 8160: {vasos.Count} vaso(s), {caixas.Count} caixa(s) sifonada(s), {cozinha.Count} ponto(s) de cozinha/lavanderia; caimento contínuo da ponta ao tubo de queda.");
            return new PlanoDeTracado(segmentos, alertas, tes, caixas);
        }

        // ================================================================= geometria: Steiner + grafo + 45°
        private static OpcoesRoteamento ComPernaMinima(OpcoesRoteamento r, double minM) => new()
        {
            PassoPreenchimentoM = r.PassoPreenchimentoM, ToleranciaChaveM = r.ToleranciaChaveM, CustoCurvaM = r.CustoCurvaM, DescontoParede = r.DescontoParede,
            BandaParedeM = r.BandaParedeM, CustoAtravessarParedeM = r.CustoAtravessarParedeM, MaxNos = r.MaxNos, PenalidadeForaParede = r.PenalidadeForaParede,
            TrechoMinimoEntreConexoesM = minM
        };

        private static ArvoreResolvida? GerarGeometria(CenaHidraulica cena, OpcoesTracadoEsgoto op, List<Terminal> terms, Ponto2 raiz, Ponto2? origem, List<string> alertas, string rotulo)
        {
            double piso = cena.CotaPisoM;
            var retsObs = cena.Obstaculos
                .Where(o => o.MaxZ >= piso - 0.6 && o.MinZ <= piso)
                .Select(o => new Retangulo2(o.MinX, o.MaxX, o.MinY, o.MaxY).Expandir(0.05)).ToList();
            var paredes = cena.Paredes.Where(w => w.ZMaxM >= piso && w.ZMinM <= piso + 0.5)
                .Select(w => new ParedePlano(new Ponto2(w.X1, w.Y1), new Ponto2(w.X2, w.Y2), w.EspessuraM)).ToList();

            var chaves = terms.Select(t => t.P).Append(raiz).ToList();
            if (origem is Ponto2 og) chaves.Add(og);
            var grade = GradeHanan.Criar(chaves, retsObs, paredes, op.Roteamento);
            foreach (var c in chaves) { int no = grade.NoExato(c); if (no >= 0) grade.Liberar(no); }

            // pernas de 0,45 m (duas curvas de 45° + 0,15 m reto); em espaço apertado, tenta pernas menores antes de desistir de um aparelho
            ArvoreRoteada? arvore = null; double usada = op.Roteamento.TrechoMinimoEntreConexoesM;
            foreach (double minLeg in new[] { op.Roteamento.TrechoMinimoEntreConexoesM, 0.36, op.PernaMinimaM }.Where(m => m <= op.Roteamento.TrechoMinimoEntreConexoesM + 1e-9).Distinct())
            {
                arvore = ArvoreSteiner.Construir(grade, raiz, terms.Select(t => (t.Id, t.P)).ToList(), ComPernaMinima(op.Roteamento, minLeg));
                usada = minLeg;
                if (arvore.NaoRoteados.Count == 0) break;
            }
            if (usada < op.Roteamento.TrechoMinimoEntreConexoesM - 1e-9)
                alertas.Add($"{rotulo}: espaço apertado; pernas entre conexões reduzidas a {usada.ToString("F2", PtBr)} m.");
            foreach (var id in arvore!.NaoRoteados) alertas.Add($"{rotulo}: '{id}' sem caminho livre.");

            var ramos = arvore.Ramos.Where(r => r.Roteado).ToList();
            if (ramos.Count == 0) return null;
            var bruto = ramos.Select(r => (IReadOnlyList<Ponto2>)r.Pontos).ToList();
            var alinhado = PosProcessadorTracado.AlinharCoordenadas(bruto, op.AlinhamentoM, chaves.Select(c => c.U), chaves.Select(c => c.V))
                .Select(p => PosProcessadorTracado.Limpar(p)).ToList();
            var polis = Intactas(alinhado, raiz) ? alinhado : bruto.Select(p => p.ToList()).ToList();

            // ---- grafo da árvore (tês inseridos nos hospedeiros) + ponto do tubo de queda
            var g = new Grafo();
            var termosNo = new Dictionary<string, Ponto2>();
            for (int k = 0; k < polis.Count; k++)
            {
                var p = polis[k];
                termosNo[ramos[k].TerminalId] = p[0];
                int a = g.No(p[0]);
                for (int i = 1; i < p.Count; i++) { int b = g.No(p[i]); g.Liga(a, b); a = b; }
            }
            int noRaiz = g.No(raiz);
            for (int k = 0; k < polis.Count; k++)
            {
                var p = polis[k];
                var j = p.Count >= 2 ? p[^1] : p[0];
                if (Igual(j, raiz)) continue;
                g.Divide(g.No(j));
            }
            foreach (var kv in termosNo) g.Term.Add(g.No(kv.Value));
            int inicio = noRaiz, noOrigem = -1;
            if (origem is Ponto2 op2) { noOrigem = g.No(op2); g.Liga(noOrigem, noRaiz); inicio = noOrigem; }
            if (!g.Conexo(inicio)) { alertas.Add($"{rotulo}: a árvore ficou desconexa; traçado não gerado."); return null; }

            if (op.Junção45M > 0)
            {
                var protegidos = new HashSet<(long, long)> { Grafo.K(g.P[noRaiz]) };
                var h = Converter45(g, inicio, noRaiz, op.Junção45M, op.PernaMinimaM, alertas, rotulo);
                if (h != null && h.Conexo(h.No(g.P[inicio])) && termosNo.Values.All(v => h.Existe(v))) { g = h; noRaiz = g.No(raiz); inicio = g.No(origem ?? raiz); noOrigem = origem is null ? -1 : inicio; }
                else alertas.Add($"{rotulo}: conversão a 45° desfeita (a rede perderia uma conexão); mantidas as curvas originais.");
            }
            return Resolver(g, inicio, noRaiz, noOrigem, termosNo);
        }

        // ------------------------------------------------------------------ grafo
        private sealed class Grafo
        {
            public readonly List<Ponto2> P = new();
            public readonly List<HashSet<int>> Adj = new();
            public readonly List<bool> Vivo = new();
            public readonly HashSet<int> Term = new();
            private readonly Dictionary<(long, long), int> _idx = new();

            public static (long, long) K(Ponto2 p) => ((long)Math.Round(p.U * 10000), (long)Math.Round(p.V * 10000));
            public int No(Ponto2 p)
            {
                var k = K(p);
                if (_idx.TryGetValue(k, out int i) && Vivo[i]) return i;
                i = P.Count; P.Add(p); Adj.Add(new HashSet<int>()); Vivo.Add(true); _idx[k] = i;
                return i;
            }
            public bool Existe(Ponto2 p) => _idx.TryGetValue(K(p), out int i) && Vivo[i];
            public void Liga(int a, int b) { if (a == b) return; Adj[a].Add(b); Adj[b].Add(a); }
            public void Corta(int a, int b) { Adj[a].Remove(b); Adj[b].Remove(a); }
            public void Remove(int n) { foreach (int v in Adj[n].ToList()) Corta(n, v); Vivo[n] = false; _idx.Remove(K(P[n])); }
            public IEnumerable<int> Vivos() { for (int i = 0; i < P.Count; i++) if (Vivo[i]) yield return i; }
            public double Len(int a, int b) => Math.Sqrt((P[a].U - P[b].U) * (P[a].U - P[b].U) + (P[a].V - P[b].V) * (P[a].V - P[b].V));

            /// <summary>Se o nó cai no INTERIOR de uma aresta, parte a aresta nele (tê no hospedeiro).</summary>
            public void Divide(int j)
            {
                foreach (int a in Vivos().ToList())
                    foreach (int b in Adj[a].ToList())
                        if (a < b && a != j && b != j && SobreSegmento(P[a], P[b], P[j])) { Corta(a, b); Liga(a, j); Liga(j, b); return; }
            }

            public bool Conexo(int inicio)
            {
                var vis = new HashSet<int> { inicio }; var f = new Queue<int>(); f.Enqueue(inicio);
                while (f.Count > 0) { int a = f.Dequeue(); foreach (int b in Adj[a]) if (vis.Add(b)) f.Enqueue(b); }
                return Vivos().All(vis.Contains);
            }

            public Dictionary<int, int> Pais(int inicio)
            {
                var pai = new Dictionary<int, int> { [inicio] = -1 }; var f = new Queue<int>(); f.Enqueue(inicio);
                while (f.Count > 0) { int a = f.Dequeue(); foreach (int b in Adj[a].OrderBy(x => x)) if (!pai.ContainsKey(b)) { pai[b] = a; f.Enqueue(b); } }
                return pai;
            }
        }

        private static (double X, double Y) Dir(Ponto2 de, Ponto2 para)
        {
            double dx = para.U - de.U, dy = para.V - de.V, l = Math.Sqrt(dx * dx + dy * dy);
            return l < 1e-12 ? (0, 0) : (dx / l, dy / l);
        }

        /// <summary>
        /// NBR 8160, mudança de direção horizontal só com peças de 45°. Para cada nó planeja, por vizinho, quanto da aresta é "consumido" pela
        /// peça (cateto δ) e quais portas se ligam; depois reconstrói o grafo. Nenhum nó é editado duas vezes e o consumo de cada ponta de aresta
        /// é ≤ (L − 0,15)/2, então a soma nas duas pontas deixa ≥ 0,15 m de tubo reto.
        ///   curva de 90°           → duas de 45° (A na perna a, B na perna b, diagonal A–B);
        ///   tê (tronco + ramo ⊥)   → Y: ramo corta em K = I + δ·â, a diagonal K–J₂ entra no tronco em J₂ = I + δ·f̂ (f̂ = sentido do fluxo);
        ///   dois ramos opostos ⊥ ao tronco → junção dupla: K₁ e K₂ a δ do tê e as duas diagonais entram no tronco em B = I + δ·f̂.
        /// </summary>
        private static Grafo? Converter45(Grafo g, int inicio, int noRaiz, double dPref, double perna, List<string> alertas, string rotulo)
        {
            double dMin = perna / RaizDe2;   // a diagonal d·√2 também precisa de ≥ 0,15 m
            var pai = g.Pais(inicio);
            var corte = new Dictionary<(int No, int Viz), double>();
            var ligas = new Dictionary<int, List<(int, int)>>();
            string Onde(int n) => $"({g.P[n].U.ToString("F2", PtBr)}; {g.P[n].V.ToString("F2", PtBr)})";

            foreach (int n in g.Vivos().ToList())
            {
                if (n == inicio || g.Term.Contains(n)) continue;
                var viz = g.Adj[n].OrderBy(x => x).ToList();
                if (viz.Count == 2)
                {
                    int a = viz[0], b = viz[1];
                    var ua = Dir(g.P[n], g.P[a]); var ub = Dir(g.P[n], g.P[b]);
                    if (Math.Abs(ua.X * ub.X + ua.Y * ub.Y) > 1e-6) continue;   // colinear: nada a fazer
                    double d = Math.Min(dPref, Math.Min((g.Len(n, a) - perna) / 2, (g.Len(n, b) - perna) / 2));
                    if (d < dMin - 1e-9) { alertas.Add($"{rotulo}: curva de 90° em {Onde(n)} mantida (pernas curtas demais para duas curvas de 45°)."); continue; }
                    corte[(n, a)] = d; corte[(n, b)] = d;
                    ligas[n] = new List<(int, int)> { (a, b) };
                }
                else if (viz.Count == 3 && pai.TryGetValue(n, out int p) && p >= 0)
                {
                    var outros = viz.Where(m => m != p).ToList();
                    int u1 = outros[0], u2 = outros[1];
                    var up = Dir(g.P[n], g.P[p]); var d1 = Dir(g.P[n], g.P[u1]); var d2 = Dir(g.P[n], g.P[u2]);
                    bool c1 = up.X * d1.X + up.Y * d1.Y < -0.999, c2 = up.X * d2.X + up.Y * d2.Y < -0.999;
                    if (c1 || c2)
                    {
                        int r = c1 ? u1 : u2, b = c1 ? u2 : u1;
                        double dl = Math.Min(dPref, Math.Min((g.Len(n, p) - perna) / 2, (g.Len(n, b) - perna) / 2));
                        if (dl < dMin - 1e-9) { alertas.Add($"{rotulo}: derivação a 90° em {Onde(n)} mantida (pernas curtas demais para a junção a 45°)."); continue; }
                        corte[(n, p)] = dl; corte[(n, b)] = dl;
                        ligas[n] = new List<(int, int)> { (r, p), (b, p) };
                    }
                    else
                    {
                        double dl = Math.Min(dPref, Math.Min((g.Len(n, p) - perna) / 2, Math.Min((g.Len(n, u1) - perna) / 2, (g.Len(n, u2) - perna) / 2)));
                        if (dl < dMin - 1e-9) { alertas.Add($"{rotulo}: confluência em T em {Onde(n)} mantida (pernas curtas demais para a junção dupla a 45°)."); continue; }
                        corte[(n, p)] = dl; corte[(n, u1)] = dl; corte[(n, u2)] = dl;
                        ligas[n] = new List<(int, int)> { (u1, p), (u2, p) };
                    }
                }
            }

            Ponto2 Porta(int n, int m)
            {
                double c = corte.TryGetValue((n, m), out var v) ? v : 0.0;
                var u = Dir(g.P[n], g.P[m]);
                return new Ponto2(g.P[n].U + u.X * c, g.P[n].V + u.Y * c);
            }

            var h = new Grafo();
            foreach (int u in g.Vivos())
                foreach (int v in g.Adj[u])
                    if (u < v) { var pu = Porta(u, v); var pv = Porta(v, u); h.Liga(h.No(pu), h.No(pv)); }
            foreach (var (n, lst) in ligas)
                foreach (var (m1, m2) in lst) h.Liga(h.No(Porta(n, m1)), h.No(Porta(n, m2)));
            foreach (int t in g.Term) h.Term.Add(h.No(g.P[t]));

            // nós colineares que sobraram (o tê original do Y) deixam de existir: o tubo é uma reta só
            var proteg = new HashSet<(long, long)> { Grafo.K(g.P[inicio]), Grafo.K(g.P[noRaiz]) };
            foreach (int t in g.Term) proteg.Add(Grafo.K(g.P[t]));
            bool mudou = true;
            while (mudou)
            {
                mudou = false;
                foreach (int n in h.Vivos().ToList())
                {
                    if (h.Adj[n].Count != 2 || proteg.Contains(Grafo.K(h.P[n]))) continue;
                    var v = h.Adj[n].ToList();
                    var ua = Dir(h.P[n], h.P[v[0]]); var ub = Dir(h.P[n], h.P[v[1]]);
                    if (ua.X * ub.X + ua.Y * ub.Y > -0.999999) continue;
                    h.Remove(n); h.Liga(v[0], v[1]); mudou = true;
                }
            }
            return h;
        }

        /// <summary>Grafo final → árvore com pai, distância, corridas (cortadas nos tês, pés e na saída) e pontos de tê.</summary>
        private static ArvoreResolvida Resolver(Grafo g, int inicio, int noRaiz, int noOrigem, Dictionary<string, Ponto2> termosNo)
        {
            var r = new ArvoreResolvida();
            var map = new Dictionary<int, int>();
            foreach (int n in g.Vivos()) { map[n] = r.Nos.Count; r.Nos.Add(new No { P = g.P[n], Terminal = g.Term.Contains(n) }); }
            foreach (int n in g.Vivos()) foreach (int m in g.Adj[n]) r.Nos[map[n]].Vizinhos.Add(map[m]);
            r.Raiz = map[inicio];
            r.NoSaida = noOrigem >= 0 && g.Adj[inicio].Count > 0 ? map[g.Adj[inicio].Min()] : -1;   // 1º ponto à frente do tubo de queda
            foreach (var kv in termosNo) r.NoDoTerminal[kv.Key] = map[g.No(kv.Value)];

            r.Nos[r.Raiz].Dist = 0;
            var fila = new Queue<int>(); fila.Enqueue(r.Raiz);
            while (fila.Count > 0)
            {
                int a = fila.Dequeue();
                foreach (int b in r.Nos[a].Vizinhos.OrderBy(x => x))
                {
                    double d = r.Nos[a].Dist + Math.Sqrt(Math.Pow(r.Nos[a].P.U - r.Nos[b].P.U, 2) + Math.Pow(r.Nos[a].P.V - r.Nos[b].P.V, 2));
                    if (d < r.Nos[b].Dist - 1e-9) { r.Nos[b].Dist = d; r.Nos[b].Pai = a; fila.Enqueue(b); }
                }
            }

            bool Especial(int i) => r.Nos[i].Vizinhos.Count != 2 || r.Nos[i].Terminal || i == r.Raiz || i == r.NoSaida;
            var vistas = new HashSet<(int, int)>();
            for (int i = 0; i < r.Nos.Count; i++)
            {
                if (!Especial(i)) continue;
                foreach (int viz in r.Nos[i].Vizinhos.OrderBy(x => x))
                {
                    if (vistas.Contains((i, viz))) continue;
                    var corr = new List<int> { i }; int ant = i, cur = viz;
                    while (true)
                    {
                        corr.Add(cur);
                        if (Especial(cur)) break;
                        int prox = r.Nos[cur].Vizinhos.First(x => x != ant);
                        ant = cur; cur = prox;
                    }
                    vistas.Add((corr[0], corr[1])); vistas.Add((corr[^1], corr[^2]));
                    r.Corridas.Add(corr);
                }
            }
            // tê = 3 tubos num ponto (3 horizontais, ou 2 horizontais + a descida do aparelho)
            for (int i = 0; i < r.Nos.Count; i++)
                if (r.Nos[i].Vizinhos.Count + (r.Nos[i].Terminal ? 1 : 0) >= 3 && r.Nos[i].Vizinhos.Count >= 2) r.PontosDeTe.Add(r.Nos[i].P);
            return r;
        }

        // ------------------------------------------------------------------ cotas
        /// <summary>
        /// UHC a jusante, DN e cotas da saída (cota zRaiz) para as pontas: z_filho = z_pai + i(DN)·L. A declividade é a mínima da norma para o DN
        /// (2 % até DN 75; 1 % a partir de DN 100), logo a cota nunca desce no sentido contrário ao fluxo.
        /// </summary>
        private static void ResolverCotas(ArvoreResolvida a, List<Terminal> terms, double zRaiz)
        {
            foreach (var n in a.Nos) { n.Uhc = 0; n.DnMin = 0; }
            var ordem = Enumerable.Range(0, a.Nos.Count).Where(i => a.Nos[i].Dist < double.MaxValue).OrderBy(i => a.Nos[i].Dist).ToList();
            foreach (var t in terms)
                if (a.NoDoTerminal.TryGetValue(t.Id, out int id)) { a.Nos[id].Uhc += t.Uhc; a.Nos[id].DnMin = Math.Max(a.Nos[id].DnMin, t.DnMin); }
            for (int k = ordem.Count - 1; k >= 0; k--)
            {
                var n = a.Nos[ordem[k]];
                if (n.Pai >= 0) { a.Nos[n.Pai].Uhc += n.Uhc; a.Nos[n.Pai].DnMin = Math.Max(a.Nos[n.Pai].DnMin, n.DnMin); }
            }
            a.Nos[a.Raiz].Z = zRaiz;
            foreach (int i in ordem)
            {
                var n = a.Nos[i];
                if (n.Pai < 0) continue;
                var pai = a.Nos[n.Pai];
                double len = Math.Sqrt(Math.Pow(n.P.U - pai.P.U, 2) + Math.Pow(n.P.V - pai.P.V, 2));
                int dn = DnPorUhc(n.Uhc, Math.Max(n.DnMin, 40));
                // a ligação ao tubo de queda é horizontal (a cota da origem é a do tubo de queda); o caimento começa depois dela
                n.Z = (i == a.NoSaida && n.Pai == a.Raiz) ? pai.Z : pai.Z + Nbr8160Tabelas.DeclividadeMinimaPercent(dn) / 100.0 * len;
            }
        }

        // ================================================================= saída
        private static void EmitirArvore(ArvoreResolvida arv, List<Terminal> terms, OpcoesTracadoEsgoto op, double piso, List<SegmentoTracado> segmentos, List<Ponto3> tes, List<string> alertas, string rotulo)
        {
            int n = 0;
            foreach (var corrida in arv.Corridas)
            {
                var pts = corrida.Select(i => new Ponto3(arv.Nos[i].P.U, arv.Nos[i].P.V, arv.Nos[i].Z)).ToList();
                // a corrida corre do nó mais perto da saída para o mais longe; o DN é o do trecho (soma de UHC do nó de montante... a jusante do trecho)
                bool invertida = arv.Nos[corrida[0]].Dist > arv.Nos[corrida[^1]].Dist;
                var noMontante = invertida ? arv.Nos[corrida[0]] : arv.Nos[corrida[^1]];
                int dn = DnPorUhc(noMontante.Uhc, Math.Max(noMontante.DnMin, 40));
                bool ligacao = arv.NoSaida >= 0 && corrida.Count == 2 && (corrida.Contains(arv.Raiz) && corrida.Contains(arv.NoSaida));
                n++;
                string rot = ligacao ? $"{op.Sistema} - ligação ao tubo de queda" : $"{rotulo} ({n})";
                segmentos.Add(new SegmentoTracado(rot, op.Sistema, dn, ligacao ? 0 : Nbr8160Tabelas.DeclividadeMinimaPercent(dn), pts));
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
                double limite = a.CotaPisoM - op.DescidaMinimaAparelhoM;
                if (zFim > a.CotaPisoM - 1e-6)
                {
                    alertas.Add($"'{a.Nome}': o caimento exige a cota {(zFim - piso).ToString("F2", PtBr)} m no início do ramal, acima do piso. Reduza o comprimento do ramal ou rebaixe o coletor.");
                    continue;
                }
                if (zFim > limite + 1e-6)
                    alertas.Add($"'{a.Nome}': o caimento exige a cota {(zFim - piso).ToString("F2", PtBr)} m no início do ramal, acima do limite de {(limite - piso).ToString("F2", PtBr)} m (descida mínima de {op.DescidaMinimaAparelhoM.ToString("F2", PtBr)} m). Reduza o comprimento do ramal ou rebaixe o coletor.");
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
