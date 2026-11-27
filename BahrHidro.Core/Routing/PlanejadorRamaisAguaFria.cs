using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Detailing;

namespace BahrHidro.Core.Routing
{
    /// <summary>Ponto no plano local do prédio (U, V), em metros.</summary>
    public readonly record struct Ponto2(double U, double V);

    /// <summary>
    /// Quadro ortogonal do prédio. O traçado é planejado nos eixos das PAREDES, não nos eixos globais X/Y
    /// do projeto: em prédio girado, tubos orientados em X/Y ficam oblíquos às paredes.
    /// </summary>
    public static class QuadroOrtogonal
    {
        /// <summary>
        /// Ângulo (rad, em (−45°, 45°]) do quadro ortogonal que melhor se alinha às direções dadas
        /// (média circular de 4φ, que trata φ, φ+90°, φ+180° e φ+270° como a mesma direção de parede).
        /// Ângulos menores que 0,5° viram 0 (prédio alinhado: nenhuma rotação).
        /// </summary>
        public static double EstimarAngulo(IEnumerable<(double X, double Y, double Peso)> direcoes)
        {
            double s = 0, c = 0;
            foreach (var (x, y, peso) in direcoes)
            {
                double len = Math.Sqrt(x * x + y * y);
                if (len < 1e-9 || peso <= 0) continue;
                double phi = Math.Atan2(y, x);
                s += peso * Math.Sin(4.0 * phi);
                c += peso * Math.Cos(4.0 * phi);
            }
            if (Math.Sqrt(s * s + c * c) < 1e-9) return 0.0;
            double theta = Math.Atan2(s, c) / 4.0;
            return Math.Abs(theta) < 0.5 * Math.PI / 180.0 ? 0.0 : theta;
        }

        public static Ponto2 ParaLocal(double x, double y, double theta)
            => new(x * Math.Cos(theta) + y * Math.Sin(theta), -x * Math.Sin(theta) + y * Math.Cos(theta));

        public static (double X, double Y) ParaMundo(double u, double v, double theta)
            => (u * Math.Cos(theta) - v * Math.Sin(theta), u * Math.Sin(theta) + v * Math.Cos(theta));
    }

    public static class GeometriaPolilinha
    {
        /// <summary>
        /// Remove pontos duplicados e pontos intermediários colineares (mesmo sentido). Antes, cada ponto
        /// colinear virava um tubo separado ligado por um "joelho" de 180°, que o Revit não consegue criar.
        /// Com <paramref name="removerRetornos"/>, o trajeto que volta sobre si mesmo (A→B→C colineares com
        /// retorno em B) vira o deslocamento líquido A→C: tubos sobrepostos deixam de existir.
        /// </summary>
        public static List<Vetor3> RemoverColineares(IReadOnlyList<Vetor3> pontos, double toleranciaSeno = 1e-3, bool removerRetornos = false)
        {
            var r = new List<Vetor3>();
            foreach (var p in pontos)
            {
                if (r.Count > 0 && Distancia(r[^1], p) < 1e-9) continue;
                r.Add(p);

                while (r.Count >= 3)
                {
                    var a = r[^3];
                    var b = r[^2];
                    var c = r[^1];
                    var ab = new Vetor3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
                    var bc = new Vetor3(c.X - b.X, c.Y - b.Y, c.Z - b.Z);
                    double lab = ab.Comprimento, lbc = bc.Comprimento;
                    if (lab < 1e-9 || lbc < 1e-9) { r.RemoveAt(r.Count - 2); continue; }

                    double seno = ab.Vetorial(bc).Comprimento / (lab * lbc);
                    if (seno >= toleranciaSeno) break;

                    bool mesmoSentido = ab.Produto(bc) > 0;
                    if (!mesmoSentido && !removerRetornos) break;

                    r.RemoveAt(r.Count - 2);
                    if (r.Count >= 2 && Distancia(r[^2], r[^1]) < 1e-9) r.RemoveAt(r.Count - 1);
                }
            }
            return r;
        }

        private static double Distancia(Vetor3 a, Vetor3 b)
            => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
    }

    public sealed class OpcoesPlanejamentoAF
    {
        /// <summary>Distância máxima entre aparelhos vizinhos da mesma parede para dividirem um ramal (m).</summary>
        public double LimiteSaltoEntreAparelhosM { get; init; } = 3.5;
        /// <summary>Distância mínima entre prumadas vizinhas, para caberem as conexões (m).</summary>
        public double EspacamentoMinimoPrumadasM { get; init; } = 0.12;
        /// <summary>Prolongamento do ramal além da última prumada, para o joelho de saída (m).</summary>
        public double ExtensaoLigacaoM { get; init; } = 0.15;
        /// <summary>Paredes com coordenadas até esta distância contam como a mesma linha (m).</summary>
        public double ToleranciaMesmaParedeM { get; init; } = 0.12;
        /// <summary>Ramal a até esta distância do tronco já está sobre o tronco (m).</summary>
        public double ToleranciaTroncoNaParedeM { get; init; } = 0.10;
        /// <summary>Afastamento mínimo entre duas ligações no tronco (m).</summary>
        public double AfastamentoUnicoNoTroncoM { get; init; } = 0.15;
        /// <summary>Afastamento do ramal em relação à parede, para o lado do ambiente (água quente: 0,15 m).</summary>
        public double OffsetLateralM { get; init; } = 0.0;
        /// <summary>Quanto o tronco alinhado a uma parede pode custar a mais que o tronco pela mediana (m).</summary>
        public double FolgaMedianaM { get; init; } = 1.0;
    }

    public enum LigacaoRamal
    {
        /// <summary>A linha do ramal coincide com o tronco: as prumadas se ligam direto nele.</summary>
        NoTronco,
        /// <summary>Ramal paralelo ao tronco: sai pelo prolongamento e vai até o tronco, perpendicular.</summary>
        DerivacaoPerpendicular,
        /// <summary>Ramal perpendicular ao tronco: a própria linha segue até o tronco.</summary>
        ProlongamentoAteTronco,
        /// <summary>Um único ramal e sem origem: não há tronco.</summary>
        SemTronco
    }

    /// <summary>Aparelho já alinhado à parede (plano local). Dir = sentido da parede para dentro do ambiente.</summary>
    public sealed record AlvoRamalAF(string Id, double U, double V, double DirU, double DirV);

    public sealed record PrumadaPlanejada(string AlvoId, double AlongOriginalM, double AlongM);

    public sealed record RamalPlanejado(
        bool ParedeAoLongoDeU,
        double CoordParedeM,
        double CoordLinhaM,
        IReadOnlyList<PrumadaPlanejada> Prumadas,
        LigacaoRamal Ligacao,
        double AlongLigacaoM,
        int LadoLigacao);

    public sealed record TroncoPlanejado(bool AoLongoDeU, double CoordM);

    public sealed record PlanoRamaisAguaFria(TroncoPlanejado? Tronco, IReadOnlyList<RamalPlanejado> Ramais, IReadOnlyList<string> Alertas);

    /// <summary>
    /// Planejador do traçado de água fria/quente. Substitui o desenho antigo, que criava um caminho
    /// independente por aparelho até um tronco reto na coordenada MÉDIA (pente de tubos paralelos, jogos de
    /// 10 cm no tronco, ramais cruzando o ambiente):
    ///   1) aparelhos da mesma parede formam UM ramal, com uma prumada e uma derivação (tê) por aparelho;
    ///   2) o tronco acompanha uma PAREDE (candidata de menor comprimento), não a média das coordenadas;
    ///   3) as ligações no tronco não coincidem (a linha do ramal é prolongada, sem "jogos");
    ///   4) o tronco nunca atravessa a linha de um ramal que chega perpendicular a ele (evita cruzamento).
    /// Tudo em metros, no plano local (U, V) do prédio.
    /// </summary>
    public static class PlanejadorRamaisAguaFria
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        private sealed record Item(AlvoRamalAF Alvo, bool AlongU, double Coord, double Along, int Sinal);

        private sealed class Grupo
        {
            public bool AlongU;
            public double CoordParede;
            public double CoordLinha;
            public List<Item> Itens = new();
            public double[] AlongFinal = Array.Empty<double>();
            public double MediaAlong => AlongFinal.Average();
            public double MinAlong => AlongFinal.Min();
            public double MaxAlong => AlongFinal.Max();
        }

        /// <summary>
        /// Garante a distância mínima entre posições ordenadas, deslocando o mínimo possível e mantendo o
        /// conjunto centrado (a média das posições não muda).
        /// </summary>
        public static double[] ResolverEspacamento(IReadOnlyList<double> posicoesOrdenadas, double minimo)
        {
            int n = posicoesOrdenadas.Count;
            var x = new double[n];
            if (n == 0) return x;

            x[0] = posicoesOrdenadas[0];
            for (int i = 1; i < n; i++) x[i] = Math.Max(posicoesOrdenadas[i], x[i - 1] + minimo);

            double media = 0;
            for (int i = 0; i < n; i++) media += x[i] - posicoesOrdenadas[i];
            media /= n;
            for (int i = 0; i < n; i++) x[i] -= media;
            return x;
        }

        public static PlanoRamaisAguaFria Planejar(IReadOnlyList<AlvoRamalAF> alvos, Ponto2? suprimento = null, OpcoesPlanejamentoAF? opcoes = null)
        {
            ArgumentNullException.ThrowIfNull(alvos);
            if (alvos.Count == 0) throw new ArgumentException("Nenhum aparelho para planejar.", nameof(alvos));
            opcoes ??= new OpcoesPlanejamentoAF();
            var alertas = new List<string>();

            var itens = alvos.Select(a =>
            {
                bool alongU = Math.Abs(a.DirV) >= Math.Abs(a.DirU);   // normal ao longo de V => parede ao longo de U
                double normal = alongU ? a.DirV : a.DirU;
                return new Item(a, alongU, alongU ? a.V : a.U, alongU ? a.U : a.V, normal < 0 ? -1 : 1);
            }).ToList();

            var grupos = Agrupar(itens, opcoes);
            foreach (var g in grupos)
            {
                g.Itens.Sort((a, b) => a.Along.CompareTo(b.Along));
                g.CoordParede = Mediana(g.Itens.Select(i => i.Coord).ToList());
                int sinal = g.Itens.Sum(i => i.Sinal) < 0 ? -1 : 1;
                g.CoordLinha = g.CoordParede + sinal * opcoes.OffsetLateralM;
                g.AlongFinal = ResolverEspacamento(g.Itens.Select(i => i.Along).ToList(), opcoes.EspacamentoMinimoPrumadasM);
            }

            // Um único ramal e sem origem: não há tronco a desenhar
            if (grupos.Count == 1 && suprimento is null)
                return new PlanoRamaisAguaFria(null, new[] { Montar(grupos[0], LigacaoRamal.SemTronco, 0, 0) }, alertas);

            // ---- eixo do tronco: o de maior extensão entre ramais e origem ----
            var refs = grupos.Select(g => g.AlongU ? new Ponto2(g.MediaAlong, g.CoordLinha) : new Ponto2(g.CoordLinha, g.MediaAlong)).ToList();
            if (suprimento is Ponto2 origem) refs.Add(origem);
            double extU = refs.Max(p => p.U) - refs.Min(p => p.U);
            double extV = refs.Max(p => p.V) - refs.Min(p => p.V);
            bool aoLongoDeU = extU >= extV;

            // ---- coordenada do tronco (eixo perpendicular): paredes candidatas x mediana ----
            double? origemPerp = suprimento is Ponto2 o2 ? (aoLongoDeU ? o2.V : o2.U) : (double?)null;

            (double Min, double Max) Intervalo(Grupo g)
                => g.AlongU == aoLongoDeU ? (g.CoordLinha, g.CoordLinha) : (g.MinAlong, g.MaxAlong);

            var intervalos = grupos.Select(Intervalo).ToList();

            double Custo(double k)
            {
                double total = 0;
                foreach (var iv in intervalos)
                    total += k < iv.Min ? iv.Min - k : (k > iv.Max ? k - iv.Max : 0.0);
                if (origemPerp.HasValue) total += Math.Abs(k - origemPerp.Value);
                return total;
            }

            // O tronco não pode atravessar a linha de um ramal que chega perpendicular a ele
            bool Cruza(double k) => grupos.Where(g => g.AlongU != aoLongoDeU).Any(g => k > g.MinAlong + 0.05 && k < g.MaxAlong - 0.05);

            double AfastarDeCruzamentos(double k)
            {
                for (int i = 0; i < 6 && Cruza(k); i++)
                {
                    var g = grupos.Where(x => x.AlongU != aoLongoDeU).First(x => k > x.MinAlong + 0.05 && k < x.MaxAlong - 0.05);
                    double baixo = g.MinAlong - opcoes.ExtensaoLigacaoM;
                    double alto = g.MaxAlong + opcoes.ExtensaoLigacaoM;
                    k = Math.Abs(k - baixo) <= Math.Abs(alto - k) ? baixo : alto;
                }
                return k;
            }

            var pontosMedios = intervalos.Select(iv => (iv.Min + iv.Max) / 2.0).ToList();
            if (origemPerp.HasValue) pontosMedios.Add(origemPerp.Value);
            double kMediana = AfastarDeCruzamentos(Mediana(pontosMedios));

            var candidatas = grupos.Where(g => g.AlongU == aoLongoDeU).Select(g => g.CoordLinha)
                .Where(k => !Cruza(k)).OrderBy(Custo).ToList();

            double kTronco;
            if (candidatas.Count > 0 && Custo(candidatas[0]) <= Custo(kMediana) + opcoes.FolgaMedianaM)
            {
                kTronco = candidatas[0];
                alertas.Add($"Tronco ao longo de {(aoLongoDeU ? "U" : "V")} em {kTronco.ToString("F2", PtBr)} m, alinhado a uma parede hidráulica.");
            }
            else
            {
                kTronco = kMediana;
                alertas.Add($"Tronco ao longo de {(aoLongoDeU ? "U" : "V")} em {kTronco.ToString("F2", PtBr)} m (nenhuma parede candidata vantajosa: adotada a mediana).");
            }

            // ---- ligações dos ramais ao tronco ----
            var usados = new List<double>();
            if (suprimento is Ponto2 origem2) usados.Add(aoLongoDeU ? origem2.U : origem2.V);
            double centroTronco = refs.Average(p => aoLongoDeU ? p.U : p.V);

            var ramais = new List<RamalPlanejado>();
            var derivacoes = new List<Grupo>();
            foreach (var g in grupos)
            {
                bool paralelo = g.AlongU == aoLongoDeU;
                if (paralelo && Math.Abs(g.CoordLinha - kTronco) <= opcoes.ToleranciaTroncoNaParedeM)
                {
                    ramais.Add(Montar(g, LigacaoRamal.NoTronco, 0, 0));
                    usados.AddRange(g.AlongFinal);
                }
                else if (!paralelo)
                {
                    ramais.Add(Montar(g, LigacaoRamal.ProlongamentoAteTronco, kTronco, 0));
                    usados.Add(g.CoordLinha);
                }
                else
                {
                    derivacoes.Add(g);
                }
            }

            foreach (var g in derivacoes.OrderBy(x => x.MediaAlong))
            {
                int lado;
                double att;
                if (g.AlongFinal.Length == 1)
                {
                    lado = 0;
                    att = g.AlongFinal[0];
                }
                else
                {
                    double centro = (g.MinAlong + g.MaxAlong) / 2.0;
                    lado = centroTronco >= centro ? 1 : -1;
                    att = lado > 0 ? g.MaxAlong + opcoes.ExtensaoLigacaoM : g.MinAlong - opcoes.ExtensaoLigacaoM;
                }

                // Ligação única no tronco: prolonga a linha em vez de criar "jogos" laterais
                double passo = opcoes.AfastamentoUnicoNoTroncoM;
                for (int t = 0; t < 10 && usados.Any(u => Math.Abs(u - att) < passo * 0.8); t++)
                    att += (lado == 0 ? 1 : lado) * passo;

                usados.Add(att);
                ramais.Add(Montar(g, LigacaoRamal.DerivacaoPerpendicular, att, lado));
            }

            return new PlanoRamaisAguaFria(new TroncoPlanejado(aoLongoDeU, kTronco), ramais, alertas);
        }

        private static RamalPlanejado Montar(Grupo g, LigacaoRamal ligacao, double alongLigacao, int lado)
        {
            var prumadas = g.Itens.Select((it, i) => new PrumadaPlanejada(it.Alvo.Id, it.Along, g.AlongFinal[i])).ToList();
            return new RamalPlanejado(g.AlongU, g.CoordParede, g.CoordLinha, prumadas, ligacao, alongLigacao, lado);
        }

        private static List<Grupo> Agrupar(List<Item> itens, OpcoesPlanejamentoAF opcoes)
        {
            var grupos = new List<Grupo>();
            foreach (var porOrientacao in itens.GroupBy(i => (i.AlongU, Sinal: opcoes.OffsetLateralM > 0 ? i.Sinal : 0)))
            {
                var faixas = new List<List<Item>>();
                foreach (var it in porOrientacao.OrderBy(i => i.Coord))
                {
                    if (faixas.Count > 0 && it.Coord - faixas[^1][^1].Coord <= opcoes.ToleranciaMesmaParedeM) faixas[^1].Add(it);
                    else faixas.Add(new List<Item> { it });
                }

                foreach (var faixa in faixas)
                {
                    var atual = new List<Item>();
                    foreach (var it in faixa.OrderBy(i => i.Along))
                    {
                        if (atual.Count > 0 && it.Along - atual[^1].Along > opcoes.LimiteSaltoEntreAparelhosM)
                        {
                            grupos.Add(NovoGrupo(atual));
                            atual = new List<Item>();
                        }
                        atual.Add(it);
                    }
                    if (atual.Count > 0) grupos.Add(NovoGrupo(atual));
                }
            }
            return grupos;
        }

        private static Grupo NovoGrupo(List<Item> itens) => new() { AlongU = itens[0].AlongU, Itens = itens };

        private static double Mediana(List<double> valores)
        {
            var v = valores.OrderBy(x => x).ToList();
            int n = v.Count;
            return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2.0;
        }
    }
}
