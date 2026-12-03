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

    /// <param name="EspessuraM">Espessura da alvenaria (m). Zero = usa <see cref="OpcoesRoteamento.BandaParedeM"/> como faixa "dentro da parede".</param>
    public sealed record ParedePlano(Ponto2 A, Ponto2 B, double EspessuraM = 0.0);

    /// <summary>
    /// Vão (porta/janela) que corta o plano do ramal mas pode ser TRANSPOSTO por cima da verga (ou por baixo do peitoril):
    /// o tubo sobe reto dentro da parede ao lado do vão, atravessa na cota <see cref="ZPonteM"/> e desce do outro lado.
    /// <see cref="CustoTransposicaoM"/> = 2·|Δz| + 4 curvas, em metros equivalentes, cobrado uma vez por travessia.
    /// </summary>
    public sealed record VaoPlano(Retangulo2 Retangulo, double ZPonteM, double CustoTransposicaoM);

    public sealed class OpcoesRoteamento
    {
        /// <summary>Espaçamento do preenchimento uniforme da grade, além das coordenadas-chave (m).</summary>
        public double PassoPreenchimentoM { get; init; } = 50.0;
        /// <summary>Coordenadas-chave mais próximas que isto contam como uma só (m).</summary>
        public double ToleranciaChaveM { get; init; } = 0.0005;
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
        /// <summary>
        /// Menor tubo entre duas conexões (curva, tê, prumada) que a busca aceita criar (m). Zero = sem restrição.
        /// Evita os "jogos" de poucos centímetros entre joelhos que o Revit recusa ("Line is too short").
        /// </summary>
        public double TrechoMinimoEntreConexoesM { get; init; } = ComprimentoMinimoTrecho.MinimoM;
        /// <summary>
        /// γ da função de custo: trecho horizontal FORA da faixa de alvenaria custa (1 + γ)·L. Zero = neutro (esgoto sob o piso,
        /// barrilete no entreforro). Na água fria/quente embutida o padrão é 10: atravessar o ambiente só quando não existe caminho
        /// pelas paredes (ou por cima de um vão) que custe menos que 11× o trecho aéreo.
        /// </summary>
        public double PenalidadeForaParede { get; init; } = 0.0;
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
        private readonly int[] _vaoNo;             // índice+1 do vão que contém o nó (0 = nenhum)
        private readonly int[] _vaoU;              // índice+1 do vão que contém o meio da aresta (iu,iv)->(iu+1,iv)
        private readonly int[] _vaoV;
        public IReadOnlyList<VaoPlano> Vaos { get; }

        public int NU => Us.Length;
        public int NV => Vs.Length;
        public int NumNos => NU * NV;

        private GradeHanan(double[] us, double[] vs, bool[] bloq, byte[] pn, double[] mu, double[] mv, double tol,
            int[] vaoNo, int[] vaoU, int[] vaoV, IReadOnlyList<VaoPlano> vaos)
        { Us = us; Vs = vs; _bloqueado = bloq; _paredeNo = pn; _multU = mu; _multV = mv; _tol = tol; _vaoNo = vaoNo; _vaoU = vaoU; _vaoV = vaoV; Vaos = vaos; }

        /// <summary>Nó dentro de um vão transponível (o tubo ali está na cota da ponte, não no plano).</summary>
        public bool EmVao(int no) => _vaoNo[no] > 0;

        /// <summary>Índice+1 do vão atravessado pela aresta do nó (iu,iv) na direção <paramref name="dir"/> (0 = nenhum).</summary>
        public int VaoAresta(int iu, int iv, int dir) => dir switch
        {
            0 => _vaoU[No(iu, iv)],
            1 => _vaoU[No(iu - 1, iv)],
            2 => _vaoV[No(iu, iv)],
            _ => _vaoV[No(iu, iv - 1)]
        };

        public int No(int iu, int iv) => iu * NV + iv;
        public (int IU, int IV) Indices(int no) => (no / NV, no % NV);
        public Ponto2 Pos(int no) { var (iu, iv) = Indices(no); return new Ponto2(Us[iu], Vs[iv]); }
        public bool Bloqueado(int no) => _bloqueado[no];
        /// <summary>Libera um nó (aparelho/origem sempre são alcançáveis, mesmo dentro da folga de um obstáculo).</summary>
        public void Liberar(int no) => _bloqueado[no] = false;
        public byte ParedeNo(int no) => _paredeNo[no];

        /// <summary>
        /// Bloqueia toda aresta que passa a menos de <paramref name="raio"/> do ponto sem terminar nele: um tubo pode CHEGAR à prumada/coluna
        /// (ou passar reto por ela), mas não raspar nela. Antes o barrilete corria a 3 cm do topo de uma coluna e a atravessava.
        /// </summary>
        public void BloquearArestasPerto(Ponto2 p, double raio)
        {
            for (int iu = 0; iu < NU; iu++)
                for (int iv = 0; iv < NV; iv++)
                {
                    int no = No(iu, iv);
                    if (iu + 1 < NU && !Toca(Us[iu], Vs[iv], Us[iu + 1], Vs[iv], p) && DistSeg(Us[iu], Vs[iv], Us[iu + 1], Vs[iv], p) < raio) _multU[no] = double.PositiveInfinity;
                    if (iv + 1 < NV && !Toca(Us[iu], Vs[iv], Us[iu], Vs[iv + 1], p) && DistSeg(Us[iu], Vs[iv], Us[iu], Vs[iv + 1], p) < raio) _multV[no] = double.PositiveInfinity;
                }
        }

        private static bool Toca(double au, double av, double bu, double bv, Ponto2 p)
            => (Math.Abs(au - p.U) < 1e-6 && Math.Abs(av - p.V) < 1e-6) || (Math.Abs(bu - p.U) < 1e-6 && Math.Abs(bv - p.V) < 1e-6);

        private static double DistSeg(double au, double av, double bu, double bv, Ponto2 p)
        {
            double dx = bu - au, dy = bv - av, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((p.U - au) * dx + (p.V - av) * dy) / l2, 0, 1);
            double ex = au + t * dx - p.U, ey = av + t * dy - p.V;
            return Math.Sqrt(ex * ex + ey * ey);
        }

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

        public static GradeHanan Criar(IEnumerable<Ponto2> chaves, IEnumerable<Retangulo2> obstaculos, IEnumerable<ParedePlano> paredes, OpcoesRoteamento? op = null, double margemM = 0.60,
            IEnumerable<VaoPlano>? vaos = null)
        {
            op ??= new OpcoesRoteamento();
            var pts = chaves.ToList();
            var obs = obstaculos.ToList();
            var par = paredes.ToList();
            var vao = (vaos ?? Array.Empty<VaoPlano>()).ToList();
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
            foreach (var o in obs.Concat(vao.Select(x => x.Retangulo)))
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
            foreach (var o in obs.Concat(vao.Select(x => x.Retangulo)))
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
            var vaoNo = new int[n]; var vaoU = new int[n]; var vaoV = new int[n];
            int VaoEm(double u, double v) { for (int k = 0; k < vao.Count; k++) if (vao[k].Retangulo.Contem(u, v)) return k + 1; return 0; }

            for (int iu = 0; iu < us.Length; iu++)
                for (int iv = 0; iv < nv; iv++)
                {
                    int no = iu * nv + iv;
                    vaoNo[no] = VaoEm(us[iu], vs[iv]);
                    if (iu + 1 < us.Length)
                    {
                        double mu = (us[iu] + us[iu + 1]) / 2.0;
                        multU[no] = obs.Any(o => o.Contem(mu, vs[iv])) ? double.PositiveInfinity : MultiplicadorParede(par, mu, vs[iv], true, op);
                        vaoU[no] = VaoEm(mu, vs[iv]);
                    }
                    if (iv + 1 < nv)
                    {
                        double mv = (vs[iv] + vs[iv + 1]) / 2.0;
                        multV[no] = obs.Any(o => o.Contem(us[iu], mv)) ? double.PositiveInfinity : MultiplicadorParede(par, us[iu], mv, false, op);
                        vaoV[no] = VaoEm(us[iu], mv);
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

            return new GradeHanan(us, vs, bloq, pn, multU, multV, op.ToleranciaChaveM, vaoNo, vaoU, vaoV, vao);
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

        /// <summary>
        /// wₑ da função de custo. Aresta paralela a uma parede e dentro da faixa da alvenaria (meia espessura, ou
        /// <see cref="OpcoesRoteamento.BandaParedeM"/> quando a espessura não é conhecida): desconto. Fora de toda parede: 1 + γ.
        /// </summary>
        private static double MultiplicadorParede(List<ParedePlano> paredes, double u, double v, bool arestaAoLongoU, OpcoesRoteamento op)
        {
            foreach (var w in paredes)
            {
                bool paredeAoLongoU = Math.Abs(w.B.U - w.A.U) >= Math.Abs(w.B.V - w.A.V);
                if (paredeAoLongoU != arestaAoLongoU) continue;
                if (DistanciaAoSegmento(w, u, v) <= FaixaDaParede(w, op)) return op.DescontoParede;
            }
            return paredes.Count > 0 ? 1.0 + Math.Max(0.0, op.PenalidadeForaParede) : 1.0;
        }

        /// <summary>Meia-largura da faixa considerada "dentro da alvenaria" (m), medida a partir do eixo.</summary>
        public static double FaixaDaParede(ParedePlano w, OpcoesRoteamento op)
            => w.EspessuraM > 1e-6 ? Math.Min(op.BandaParedeM, w.EspessuraM / 2.0) + 0.005 : op.BandaParedeM;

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

        /// <param name="direcaoProibidaNaRaiz">Direção (0=+U, 1=−U, 2=+V, 3=−V) em que nenhum trecho pode sair da raiz (ex.: de volta sobre a saída da caixa).</param>
        /// <param name="exclusivos">Terminais cujo nó aceita um único ramal chegando e por onde nenhum ramal passa reto (ali já há 3 tubos).</param>
        public static ArvoreRoteada Construir(GradeHanan g, Ponto2 raiz, IReadOnlyList<(string Id, Ponto2 P)> terminais, OpcoesRoteamento? op = null,
            int direcaoProibidaNaRaiz = -1, ISet<string>? exclusivos = null)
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
            var exclusivo = new bool[g.NumNos];
            var pePonte = new bool[g.NumNos];   // pé da subida/descida de uma travessia de vão: é curva em 3D, não recebe tê
            if (exclusivos != null) foreach (var t in ordem) if (t.No >= 0 && exclusivos.Contains(t.Id)) exclusivo[t.No] = true;

            var ramos = new List<RamoRoteado>();
            var falhas = new List<string>();

            foreach (var t in ordem)
            {
                if (t.No < 0) { falhas.Add(t.Id); ramos.Add(new RamoRoteado(t.Id, Array.Empty<Ponto2>(), false)); continue; }
                if (t.No == noRaiz) { ramos.Add(new RamoRoteado(t.Id, new[] { t.P }, true)); continue; }

                // o tronco já passa em linha reta pelo nó deste aparelho: a prumada sai direto dele (tê), sem ramal extra
                if (!exclusivo[t.No] && !pePonte[t.No] && naArvore[t.No] && grau[t.No] == 2 && (mascara[t.No] == 0b0011 || mascara[t.No] == 0b1100))
                {
                    grau[t.No] = 3;
                    ramos.Add(new RamoRoteado(t.Id, new[] { t.P }, true));
                    continue;
                }

                var caminho = Buscar(g, t.No, naArvore, grau, mascara, temPrumada, op, noRaiz, direcaoProibidaNaRaiz, exclusivo, pePonte);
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
                        if (g.VaoAresta(au, av, dir) > 0)
                        {
                            if (!g.EmVao(caminho[i - 1])) pePonte[caminho[i - 1]] = true;
                            if (!g.EmVao(caminho[i])) pePonte[caminho[i]] = true;
                        }
                    }
                }
                ramos.Add(new RamoRoteado(t.Id, Comprimir(caminho.Select(g.Pos).ToList()), true));
            }
            return new ArvoreRoteada(ramos, falhas);
        }

        /// <summary>
        /// Nó comum: recebe junção se já tem 1 ou 2 trechos (vira tê). Nó de prumada (aparelho ou pé de coluna): o 1º trecho chega
        /// livremente (cotovelo) e um 2º só se chegar ALINHADO ao 1º, pelo lado oposto: a prumada vira a derivação de um tê de corrida
        /// reta (montável). Antes o pé da coluna aceitava um único ramal e os aparelhos do outro lado ficavam sem rede.
        /// </summary>
        private static bool PodeReceberJuncao(int no, int dirChegada, int[] grau, byte[] mascara, bool[] temPrumada)
        {
            if (!temPrumada[no]) return grau[no] >= 1 && grau[no] <= 2;
            if (grau[no] == 0) return true;
            return grau[no] == 1 && dirChegada < 4 && mascara[no] == (byte)(1 << dirChegada);
        }

        private static List<int>? Buscar(GradeHanan g, int origem, bool[] naArvore, int[] grau, byte[] mascara, bool[] temPrumada, OpcoesRoteamento op, int noRaiz = -1, int proibida = -1, bool[]? exclusivo = null, bool[]? pePonte = null)
        {
            bool Ponte(int n) => g.EmVao(n) || (pePonte?[n] ?? false);
            // estado = (nó, direção de chegada, centímetros que ainda faltam para poder criar outra conexão)
            int cheio = (int)Math.Ceiling(Math.Max(0, op.TrechoMinimoEntreConexoesM) * 100 - 1e-6);
            int B = cheio + 1;
            int nEst = g.NumNos * 5 * B;
            var dist = new double[nEst];
            var pai = new int[nEst];
            Array.Fill(dist, double.PositiveInfinity);
            Array.Fill(pai, -1);
            int Est(int no, int dir, int rem) => (no * 5 + dir) * B + rem;

            var fila = new PriorityQueue<int, double>();
            int s0 = Est(origem, 4, cheio);
            dist[s0] = 0;
            fila.Enqueue(s0, 0);

            while (fila.TryDequeue(out int est, out double d))
            {
                if (d > dist[est]) continue;
                int rem = est % B, nd5 = est / B, no = nd5 / 5, dirIn = nd5 % 5;

                if (no != origem && naArvore[no] && !Ponte(no) && PodeReceberJuncao(no, dirIn, grau, mascara, temPrumada) && !(exclusivo?[no] == true && grau[no] > 0)
                    && rem == 0 && (cheio == 0 || BracosLongos(g, no, naArvore, grau, mascara, temPrumada, noRaiz, op.TrechoMinimoEntreConexoesM, pePonte)))
                {
                    var caminho = new List<int>();
                    for (int e = est; e != -1; e = pai[e]) caminho.Add(e / B / 5);
                    caminho.Reverse();
                    return caminho; // do terminal até a junção
                }
                if (no != origem && naArvore[no]) continue;   // nó da árvore que não aceitou a junção: não atravessa

                var (iu, iv) = g.Indices(no);
                for (int dir = 0; dir < 4; dir++)
                {
                    int ju = iu + DIu[dir], jv = iv + DIv[dir];
                    if (ju < 0 || jv < 0 || ju >= g.NU || jv >= g.NV) continue;
                    int viz = g.No(ju, jv);
                    if (g.Bloqueado(viz)) continue;
                    if (naArvore[viz] && (Ponte(viz) || !PodeReceberJuncao(viz, dir, grau, mascara, temPrumada))) continue;
                    if (exclusivo?[viz] == true && (!naArvore[viz] || grau[viz] > 0)) continue;   // pé exclusivo: não se atravessa nem recebe 2º ramal
                    if (viz == noRaiz && proibida >= 0 && (dir ^ 1) == proibida) continue;   // chegaria à raiz pelo lado proibido

                    if (dirIn != 4 && dir == (dirIn ^ 1)) continue; // meia-volta nunca ajuda
                    bool curva = dirIn != 4 && dirIn != dir;
                    if (curva && rem > 0) continue;                 // curva colada na conexão anterior: tubo curto demais
                    if (curva && g.EmVao(no)) continue;              // na ponte sobre o vão o tubo corre reto

                    // travessia de vão: subir ao lado (entra) e descer do outro lado (sai) são conexões (curvas em 3D)
                    int idxVao = g.VaoAresta(iu, iv, dir);
                    bool entra = idxVao > 0 && !g.EmVao(no);
                    bool sai = idxVao > 0 && !g.EmVao(viz);
                    if (entra && rem > 0) continue;

                    // nós de prumada não admitem curva (tê de prumada precisa de trecho reto)
                    if (temPrumada[no] && no != origem && curva) continue;

                    double mult = g.Mult(iu, iv, dir);
                    if (double.IsPositiveInfinity(mult)) continue;
                    double comp = dir < 2 ? Math.Abs(g.Us[ju] - g.Us[iu]) : Math.Abs(g.Vs[jv] - g.Vs[iv]);
                    double custo = comp * mult;
                    if (curva) custo += op.CustoCurvaM;
                    if (entra) custo += g.Vaos[idxVao - 1].CustoTransposicaoM;

                    // atravessar parede: toda aresta perpendicular a uma parede que toca um nó da parede paga meia penalidade
                    // (entrar + sair = penalidade inteira, qualquer que seja o zigue-zague usado para contornar a regra).
                    // O nó de partida (aparelho, sempre sobre a parede) é isento.
                    byte bitPerp = (byte)(dir < 2 ? 2 : 1);
                    double meia = op.CustoAtravessarParedeM / 2.0;
                    if (no != origem && (g.ParedeNo(no) & bitPerp) != 0) custo += meia;
                    if ((g.ParedeNo(viz) & bitPerp) != 0) custo += meia;

                    int cm = (int)Math.Round(comp * 100);
                    int remNovo = (curva || entra) ? Math.Max(0, cheio - cm) : Math.Max(0, rem - cm);
                    if (sai)
                    {
                        if (remNovo > 0) continue;                   // ponte mais curta que o mínimo entre as duas subidas
                        remNovo = cheio;
                    }
                    // passar reto por uma prumada ainda não ligada: ela vira tê depois, então conta como conexão
                    if (temPrumada[viz] && !naArvore[viz]) remNovo = cheio;

                    int novo = Est(viz, dir, remNovo);
                    double ndist = d + custo;
                    if (ndist < dist[novo] - 1e-12) { dist[novo] = ndist; pai[novo] = est; fila.Enqueue(novo, ndist); }
                }
            }
            return null;
        }

        /// <summary>Junção no nó: cada braço já existente até a próxima conexão (curva, tê, prumada) precisa ter o comprimento mínimo.</summary>
        private static bool BracosLongos(GradeHanan g, int no, bool[] naArvore, int[] grau, byte[] mascara, bool[] temPrumada, int noRaiz, double minM, bool[]? pePonte = null)
        {
            for (int dir = 0; dir < 4; dir++)
            {
                if ((mascara[no] & (1 << dir)) == 0) continue;
                double len = 0; int cur = no;
                for (int guarda = 0; guarda < 100000; guarda++)
                {
                    var (iu, iv) = g.Indices(cur);
                    int ju = iu + DIu[dir], jv = iv + DIv[dir];
                    if (ju < 0 || jv < 0 || ju >= g.NU || jv >= g.NV) break;
                    int viz = g.No(ju, jv);
                    len += dir < 2 ? Math.Abs(g.Us[ju] - g.Us[iu]) : Math.Abs(g.Vs[jv] - g.Vs[iv]);
                    bool reto = grau[viz] == 2 && (mascara[viz] == 0b0011 || mascara[viz] == 0b1100);
                    if (temPrumada[viz] || viz == noRaiz || !reto || (pePonte?[viz] ?? false)) break;
                    cur = viz;
                }
                if (len < minM - 1e-6) return false;
            }
            return true;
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
