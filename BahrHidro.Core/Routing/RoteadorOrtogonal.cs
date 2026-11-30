using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    public readonly record struct Retangulo2(double MinU, double MaxU, double MinV, double MaxV)
    {
        public bool Contem(double u, double v) => u > MinU && u < MaxU && v > MinV && v < MaxV;
        public Retangulo2 Expandir(double m) => new(MinU - m, MaxU + m, MinV - m, MaxV + m);
    }

    public sealed record ParedePlano(Ponto2 A, Ponto2 B);

    public sealed class OpcoesRoteamento
    {
        /// <summary>Espaçamento do preenchimento uniforme da grade, além das coordenadas-chave (m).</summary>
        public double PassoPreenchimentoM { get; init; } = 0.30;
        /// <summary>Coordenadas-chave mais próximas que isto contam como uma só (m).</summary>
        public double ToleranciaChaveM { get; init; } = 0.01;
        /// <summary>Penalidade de cada curva de 90°, em metros equivalentes de tubo (evita zigue-zague).</summary>
        public double CustoCurvaM { get; init; } = 1.5;
        /// <summary>Multiplicador de custo de trecho dentro da faixa de uma parede (paralelo a ela). Menor que 1 = desconto.</summary>
        public double DescontoParede { get; init; } = 0.6;
        /// <summary>Largura da faixa (a partir do eixo) em que vale o desconto da parede (m).</summary>
        public double BandaParedeM { get; init; } = 0.20;
        /// <summary>Penalidade por atravessar uma parede perpendicularmente (m equivalentes).</summary>
        public double CustoAtravessarParedeM { get; init; } = 4.0;
        /// <summary>Limite de nós da grade; acima disso o passo de preenchimento cresce.</summary>
        public int MaxNos { get; init; } = 40000;
    }

    /// <summary>
    /// Grade de Hanan: as linhas passam por todas as coordenadas relevantes (aparelhos, origem, eixos de parede, bordas de
    /// obstáculo), mais um preenchimento uniforme. Em roteamento retilíneo, uma árvore ótima existe sobre essa grade;
    /// e os pontos de interesse caem EXATAMENTE em nós (sem "jogos" de arredondamento).
    /// </summary>
    public sealed class GradeHanan
    {
        public double[] Us { get; }
        public double[] Vs { get; }
        private readonly bool[] _bloqueado;
        private readonly byte[] _paredeNo;          // 1 = parede ao longo de U, 2 = ao longo de V, 3 = ambas
        private readonly double[] _multU;           // multiplicador da aresta (iu,iv)->(iu+1,iv)
        private readonly double[] _multV;           // idem (iu,iv)->(iu,iv+1)
        private readonly double _tol;

        public int NU => Us.Length;
        public int NV => Vs.Length;
        public int NumNos => NU * NV;

        private GradeHanan(double[] us, double[] vs, bool[] bloq, byte[] pn, double[] mu, double[] mv, double tol)
        { Us = us; Vs = vs; _bloqueado = bloq; _paredeNo = pn; _multU = mu; _multV = mv; _tol = tol; }

        public int No(int iu, int iv) => iu * NV + iv;
        public (int IU, int IV) Indices(int no) => (no / NV, no % NV);
        public Ponto2 Pos(int no) { var (iu, iv) = Indices(no); return new Ponto2(Us[iu], Vs[iv]); }
        public bool Bloqueado(int no) => _bloqueado[no];
        /// <summary>Libera um nó (aparelho/origem sempre são alcançáveis, mesmo dentro da folga de um obstáculo).</summary>
        public void Liberar(int no) => _bloqueado[no] = false;
        public byte ParedeNo(int no) => _paredeNo[no];

        /// <summary>Nó exatamente sobre o ponto (dentro da tolerância) ou -1.</summary>
        public int NoExato(Ponto2 p)
        {
            int iu = Indice(Us, p.U), iv = Indice(Vs, p.V);
            return iu < 0 || iv < 0 ? -1 : No(iu, iv);
        }

        private int Indice(double[] a, double x)
        {
            int i = Array.BinarySearch(a, x);
            if (i < 0) i = ~i;
            int melhor = -1; double d = double.MaxValue;
            for (int k = Math.Max(0, i - 1); k <= Math.Min(a.Length - 1, i); k++)
                if (Math.Abs(a[k] - x) < d) { d = Math.Abs(a[k] - x); melhor = k; }
            return d <= _tol * 1.5 ? melhor : -1;
        }

        /// <summary>Multiplicador de custo do vizinho em <paramref name="dir"/> (0=+U, 1=-U, 2=+V, 3=-V).</summary>
        public double Mult(int iu, int iv, int dir) => dir switch
        {
            0 => _multU[No(iu, iv)],
            1 => _multU[No(iu - 1, iv)],
            2 => _multV[No(iu, iv)],
            _ => _multV[No(iu, iv - 1)]
        };

        public static GradeHanan Criar(IEnumerable<Ponto2> chaves, IEnumerable<Retangulo2> obstaculos, IEnumerable<ParedePlano> paredes, OpcoesRoteamento? op = null, double margemM = 0.60)
        {
            op ??= new OpcoesRoteamento();
            var pts = chaves.ToList();
            var obs = obstaculos.ToList();
            var par = paredes.ToList();
            if (pts.Count == 0) throw new ArgumentException("Nenhum ponto-chave.", nameof(chaves));

            double cMinU = pts.Min(p => p.U), cMaxU = pts.Max(p => p.U), cMinV = pts.Min(p => p.V), cMaxV = pts.Max(p => p.V);
            double minU = cMinU - margemM, maxU = cMaxU + margemM;
            double minV = cMinV - margemM, maxV = cMaxV + margemM;

            // a grade cobre também as pontas de paredes e as bordas de obstáculos próximos (até 3 m), para o caminho
            // poder contornar uma parede ou um vão que termina fora do retângulo dos pontos
            const double AlcanceExtraM = 3.0;
            double eMinU = cMinU - AlcanceExtraM, eMaxU = cMaxU + AlcanceExtraM, eMinV = cMinV - AlcanceExtraM, eMaxV = cMaxV + AlcanceExtraM;
            void Estender(double u, double v)
            {
                if (u < eMinU || u > eMaxU || v < eMinV || v > eMaxV) return;
                minU = Math.Min(minU, u - margemM); maxU = Math.Max(maxU, u + margemM);
                minV = Math.Min(minV, v - margemM); maxV = Math.Max(maxV, v + margemM);
            }
            foreach (var w in par) { Estender(w.A.U, w.A.V); Estender(w.B.U, w.B.V); }
            foreach (var o in obs)
                if (!(o.MaxU < eMinU || o.MinU > eMaxU || o.MaxV < eMinV || o.MinV > eMaxV))
                { Estender(Math.Clamp(o.MinU, eMinU, eMaxU), Math.Clamp(o.MinV, eMinV, eMaxV)); Estender(Math.Clamp(o.MaxU, eMinU, eMaxU), Math.Clamp(o.MaxV, eMinV, eMaxV)); }

            var ku = new List<double>(); var kv = new List<double>();
            foreach (var p in pts) { ku.Add(p.U); kv.Add(p.V); }
            foreach (var w in par)
            {
                bool aoLongoU = Math.Abs(w.B.U - w.A.U) >= Math.Abs(w.B.V - w.A.V);
                if (aoLongoU) { if (w.A.V >= minV && w.A.V <= maxV) kv.Add(w.A.V); }
                else if (w.A.U >= minU && w.A.U <= maxU) ku.Add(w.A.U);
            }
            foreach (var o in obs)
            {
                if (o.MaxU < minU || o.MinU > maxU || o.MaxV < minV || o.MinV > maxV) continue;
                ku.Add(o.MinU); ku.Add(o.MaxU); kv.Add(o.MinV); kv.Add(o.MaxV);
            }
            ku.Add(minU); ku.Add(maxU); kv.Add(minV); kv.Add(maxV);

            double passo = op.PassoPreenchimentoM;
            double[] us, vs;
            for (int tent = 0; ; tent++)
            {
                us = Preencher(ku, minU, maxU, passo, op.ToleranciaChaveM);
                vs = Preencher(kv, minV, maxV, passo, op.ToleranciaChaveM);
                if ((long)us.Length * vs.Length <= op.MaxNos || tent > 12) break;
                passo *= 1.5;
            }

            int nv = vs.Length, n = us.Length * nv;
            var bloq = new bool[n];
            foreach (var o in obs)
                for (int iu = 0; iu < us.Length; iu++)
                    for (int iv = 0; iv < nv; iv++)
                        if (o.Contem(us[iu], vs[iv])) bloq[iu * nv + iv] = true;

            // arestas cujo ponto médio está dentro de um obstáculo também ficam bloqueadas (ambas as pontas costumam estar nas bordas)
            var multU = new double[n]; var multV = new double[n];
            for (int i = 0; i < n; i++) { multU[i] = 1.0; multV[i] = 1.0; }

            for (int iu = 0; iu < us.Length; iu++)
                for (int iv = 0; iv < nv; iv++)
                {
                    int no = iu * nv + iv;
                    if (iu + 1 < us.Length)
                    {
                        double mu = (us[iu] + us[iu + 1]) / 2.0;
                        multU[no] = obs.Any(o => o.Contem(mu, vs[iv])) ? double.PositiveInfinity : MultiplicadorParede(par, mu, vs[iv], true, op);
                    }
                    if (iv + 1 < nv)
                    {
                        double mv = (vs[iv] + vs[iv + 1]) / 2.0;
                        multV[no] = obs.Any(o => o.Contem(us[iu], mv)) ? double.PositiveInfinity : MultiplicadorParede(par, us[iu], mv, false, op);
                    }
                }

            var pn = new byte[n];
            foreach (var w in par)
            {
                bool aoLongoU = Math.Abs(w.B.U - w.A.U) >= Math.Abs(w.B.V - w.A.V);
                for (int iu = 0; iu < us.Length; iu++)
                    for (int iv = 0; iv < nv; iv++)
                        if (DistanciaAoSegmento(w, us[iu], vs[iv]) <= 0.01)
                            pn[iu * nv + iv] |= (byte)(aoLongoU ? 1 : 2);
            }

            return new GradeHanan(us, vs, bloq, pn, multU, multV, op.ToleranciaChaveM);
        }

        private static double[] Preencher(List<double> chaves, double min, double max, double passo, double tol)
        {
            var k = chaves.Where(x => x >= min - 1e-9 && x <= max + 1e-9).OrderBy(x => x).ToList();
            var r = new List<double>();
            foreach (var x in k) if (r.Count == 0 || x - r[^1] > tol) r.Add(x);
            // preenchimento uniforme só onde não há chave próxima (evita linhas quase duplicadas)
            var extra = new List<double>();
            for (double x = min + passo; x < max; x += passo)
                if (!r.Any(c => Math.Abs(c - x) < passo * 0.35)) extra.Add(x);
            r.AddRange(extra);
            r.Sort();
            return r.ToArray();
        }

        private static double MultiplicadorParede(List<ParedePlano> paredes, double u, double v, bool arestaAoLongoU, OpcoesRoteamento op)
        {
            foreach (var w in paredes)
            {
                bool paredeAoLongoU = Math.Abs(w.B.U - w.A.U) >= Math.Abs(w.B.V - w.A.V);
                if (paredeAoLongoU != arestaAoLongoU) continue;
                if (DistanciaAoSegmento(w, u, v) <= op.BandaParedeM) return op.DescontoParede;
            }
            return 1.0;
        }

        private static double DistanciaAoSegmento(ParedePlano w, double u, double v)
        {
            double dx = w.B.U - w.A.U, dy = w.B.V - w.A.V;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) return Math.Sqrt((u - w.A.U) * (u - w.A.U) + (v - w.A.V) * (v - w.A.V));
            double t = Math.Clamp(((u - w.A.U) * dx + (v - w.A.V) * dy) / l2, 0, 1);
            double px = w.A.U + t * dx, py = w.A.V + t * dy;
            return Math.Sqrt((u - px) * (u - px) + (v - py) * (v - py));
        }
    }

    public sealed record RamoRoteado(string TerminalId, IReadOnlyList<Ponto2> Pontos, bool Roteado);

    public sealed record ArvoreRoteada(IReadOnlyList<RamoRoteado> Ramos, IReadOnlyList<string> NaoRoteados);

    /// <summary>
    /// Árvore de Steiner retilínea por inserção: o terminal MAIS DISTANTE da raiz é roteado primeiro (caminho crítico);
    /// cada terminal seguinte é roteado (Dijkstra com custo de curva) até o nó MAIS PRÓXIMO da árvore já existente, que
    /// vale custo zero como origem. Resultado: tês limpos sobre trechos já traçados, nunca tubos paralelos independentes.
    /// Regras de limpeza: a junção só ocorre em nós com no máximo 2 trechos (vira tê, nunca cruzeta) e nunca no topo de
    /// uma prumada que já tem ramal.
    /// </summary>
    public static class ArvoreSteiner
    {
        private static readonly int[] DIu = { 1, -1, 0, 0 };
        private static readonly int[] DIv = { 0, 0, 1, -1 };

        public static ArvoreRoteada Construir(GradeHanan g, Ponto2 raiz, IReadOnlyList<(string Id, Ponto2 P)> terminais, OpcoesRoteamento? op = null)
        {
            op ??= new OpcoesRoteamento();
            int noRaiz = g.NoExato(raiz);
            if (noRaiz < 0) throw new InvalidOperationException("A raiz não coincide com um nó da grade.");

            var ordem = terminais
                .Select(t => (t.Id, t.P, No: g.NoExato(t.P)))
                .OrderByDescending(t => Math.Abs(t.P.U - raiz.U) + Math.Abs(t.P.V - raiz.V))
                .ThenBy(t => t.Id, StringComparer.Ordinal)
                .ToList();

            var grau = new int[g.NumNos];
            var mascara = new byte[g.NumNos];     // direções (bit 0=+U,1=-U,2=+V,3=-V) dos trechos que chegam ao nó
            var naArvore = new bool[g.NumNos];
            var temPrumada = new bool[g.NumNos];
            naArvore[noRaiz] = true;
            temPrumada[noRaiz] = true;
            foreach (var t in ordem) if (t.No >= 0) temPrumada[t.No] = true;

            var ramos = new List<RamoRoteado>();
            var falhas = new List<string>();

            foreach (var t in ordem)
            {
                if (t.No < 0) { falhas.Add(t.Id); ramos.Add(new RamoRoteado(t.Id, Array.Empty<Ponto2>(), false)); continue; }
                if (t.No == noRaiz) { ramos.Add(new RamoRoteado(t.Id, new[] { t.P }, true)); continue; }

                // o tronco já passa em linha reta pelo nó deste aparelho: a prumada sai direto dele (tê), sem ramal extra
                if (naArvore[t.No] && grau[t.No] == 2 && (mascara[t.No] == 0b0011 || mascara[t.No] == 0b1100))
                {
                    grau[t.No] = 3;
                    ramos.Add(new RamoRoteado(t.Id, new[] { t.P }, true));
                    continue;
                }

                var caminho = Buscar(g, t.No, naArvore, grau, temPrumada, op);
                if (caminho == null) { falhas.Add(t.Id); ramos.Add(new RamoRoteado(t.Id, Array.Empty<Ponto2>(), false)); continue; }

                for (int i = 0; i < caminho.Count; i++)
                {
                    naArvore[caminho[i]] = true;
                    if (i > 0)
                    {
                        grau[caminho[i]]++; grau[caminho[i - 1]]++;
                        var (au, av) = g.Indices(caminho[i - 1]); var (bu, bv) = g.Indices(caminho[i]);
                        int dir = bu > au ? 0 : bu < au ? 1 : bv > av ? 2 : 3;
                        mascara[caminho[i - 1]] |= (byte)(1 << dir);
                        mascara[caminho[i]] |= (byte)(1 << (dir ^ 1));
                    }
                }
                ramos.Add(new RamoRoteado(t.Id, Comprimir(caminho.Select(g.Pos).ToList()), true));
            }
            return new ArvoreRoteada(ramos, falhas);
        }

        private static bool PodeReceberJuncao(int no, int[] grau, bool[] temPrumada)
            => temPrumada[no] ? grau[no] == 0 : grau[no] >= 1 && grau[no] <= 2;

        private static List<int>? Buscar(GradeHanan g, int origem, bool[] naArvore, int[] grau, bool[] temPrumada, OpcoesRoteamento op)
        {
            int nEst = g.NumNos * 5;
            var dist = new double[nEst];
            var pai = new int[nEst];
            Array.Fill(dist, double.PositiveInfinity);
            Array.Fill(pai, -1);

            var fila = new PriorityQueue<int, double>();
            int s0 = origem * 5 + 4;
            dist[s0] = 0;
            fila.Enqueue(s0, 0);

            while (fila.TryDequeue(out int est, out double d))
            {
                if (d > dist[est]) continue;
                int no = est / 5, dirIn = est % 5;

                if (no != origem && naArvore[no] && PodeReceberJuncao(no, grau, temPrumada))
                {
                    var caminho = new List<int>();
                    for (int e = est; e != -1; e = pai[e]) caminho.Add(e / 5);
                    caminho.Reverse();
                    return caminho; // do terminal até a junção
                }

                var (iu, iv) = g.Indices(no);
                for (int dir = 0; dir < 4; dir++)
                {
                    int ju = iu + DIu[dir], jv = iv + DIv[dir];
                    if (ju < 0 || jv < 0 || ju >= g.NU || jv >= g.NV) continue;
                    int viz = g.No(ju, jv);
                    if (g.Bloqueado(viz)) continue;
                    if (naArvore[viz] && !PodeReceberJuncao(viz, grau, temPrumada)) continue;

                    if (dirIn != 4 && dir == (dirIn ^ 1)) continue; // meia-volta nunca ajuda

                    // nós de prumada não admitem curva (tê de prumada precisa de trecho reto)
                    if (temPrumada[no] && no != origem && dirIn != 4 && dirIn != dir) continue;

                    double mult = g.Mult(iu, iv, dir);
                    if (double.IsPositiveInfinity(mult)) continue;
                    double comp = dir < 2 ? Math.Abs(g.Us[ju] - g.Us[iu]) : Math.Abs(g.Vs[jv] - g.Vs[iv]);
                    double custo = comp * mult;
                    if (dirIn != 4 && dirIn != dir) custo += op.CustoCurvaM;

                    // atravessar parede: toda aresta perpendicular a uma parede que toca um nó da parede paga meia penalidade
                    // (entrar + sair = penalidade inteira, qualquer que seja o zigue-zague usado para contornar a regra).
                    // O nó de partida (aparelho, sempre sobre a parede) é isento.
                    byte bitPerp = (byte)(dir < 2 ? 2 : 1);
                    double meia = op.CustoAtravessarParedeM / 2.0;
                    if (no != origem && (g.ParedeNo(no) & bitPerp) != 0) custo += meia;
                    if ((g.ParedeNo(viz) & bitPerp) != 0) custo += meia;

                    int novo = viz * 5 + dir;
                    double nd = d + custo;
                    if (nd < dist[novo] - 1e-12) { dist[novo] = nd; pai[novo] = est; fila.Enqueue(novo, nd); }
                }
            }
            return null;
        }

        /// <summary>Remove nós intermediários colineares, mantendo só os vértices das curvas.</summary>
        public static List<Ponto2> Comprimir(IReadOnlyList<Ponto2> pts)
        {
            var r = new List<Ponto2>();
            foreach (var p in pts)
            {
                if (r.Count > 0 && Math.Abs(r[^1].U - p.U) < 1e-9 && Math.Abs(r[^1].V - p.V) < 1e-9) continue;
                r.Add(p);
                while (r.Count >= 3)
                {
                    var a = r[^3]; var b = r[^2]; var c = r[^1];
                    bool colU = Math.Abs(a.U - b.U) < 1e-9 && Math.Abs(b.U - c.U) < 1e-9;
                    bool colV = Math.Abs(a.V - b.V) < 1e-9 && Math.Abs(b.V - c.V) < 1e-9;
                    if (colU || colV) r.RemoveAt(r.Count - 2); else break;
                }
            }
            return r;
        }
    }
}
