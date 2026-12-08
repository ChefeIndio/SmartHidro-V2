using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    /// <summary>Resultado do barrilete: trechos em ordem de fluxo (da saída da caixa para as colunas) e os tês.</summary>
    public sealed record BarrileteRoteado(IReadOnlyList<IReadOnlyList<Ponto3>> Trechos, IReadOnlyList<Ponto3> Tes, IReadOnlyList<string> NaoLigadas);

    /// <summary>
    /// Barrilete como ÁRVORE de Steiner retilínea no plano da cota do barrilete (mesmo motor dos ramais), em vez da cadeia
    /// "de coluna em coluna" usada antes. A cadeia ligava as colunas por proximidade e, para sair de cada tê no mesmo sentido em que
    /// chegou, fazia voltas em "U" que cruzavam e sobrepunham o próprio barrilete (simulação de 300 casas: 39% dos planos com defeito).
    /// Na árvore: cada topo de coluna é um terminal que não admite curva (o tê do topo tem corrida reta e a coluna como derivação),
    /// junções só viram tê com corrida reta, e nenhum tubo passa sobre outro.
    /// </summary>
    public static class RoteadorBarrilete
    {
        /// <summary>Distância mínima entre o eixo do barrilete e o eixo de uma coluna pela qual ele não passa (raios DN40 + DN32 + 2 cm).</summary>
        public const double FolgaColunaM = 0.06;
        /// <summary>
        /// Roteia no quadro do prédio: gira entradas por -θ, roteia nos eixos (paralelos/perpendiculares às paredes) e gira o resultado de volta.
        /// Com θ = 0 é exatamente <see cref="Rotear"/>.
        /// </summary>
        public static BarrileteRoteado RotearNoQuadro(Ponto3 raiz, IReadOnlyList<(string Id, double X, double Y)> colunas, (double X, double Y)? saidaDe, double anguloRad, OpcoesRoteamento? op = null)
        {
            if (anguloRad == 0) return Rotear(raiz, colunas, saidaDe, op);
            double c = Math.Cos(anguloRad), s = Math.Sin(anguloRad);
            (double X, double Y) Ent(double x, double y) => (x * c + y * s, -x * s + y * c);
            Ponto3 Sai(Ponto3 p) => new(p.X * c - p.Y * s, p.X * s + p.Y * c, p.Z);
            var r0 = Ent(raiz.X, raiz.Y);
            var cols = colunas.Select(q => { var e = Ent(q.X, q.Y); return (q.Id, e.X, e.Y); }).ToList();
            (double X, double Y)? sd = saidaDe is { } sdv ? Ent(sdv.X, sdv.Y) : null;
            var r = Rotear(new Ponto3(r0.X, r0.Y, raiz.Z), cols, sd, op);
            return new BarrileteRoteado(r.Trechos.Select(t => (IReadOnlyList<Ponto3>)t.Select(Sai).ToList()).ToList(), r.Tes.Select(Sai).ToList(), r.NaoLigadas);
        }


        /// <param name="saidaDe">Ponto de onde vem a saída da caixa (o barrilete não pode voltar sobre ela).</param>
        public static BarrileteRoteado Rotear(Ponto3 raiz, IReadOnlyList<(string Id, double X, double Y)> colunas, (double X, double Y)? saidaDe = null, OpcoesRoteamento? op = null)
        {
            ArgumentNullException.ThrowIfNull(raiz);
            ArgumentNullException.ThrowIfNull(colunas);
            // tolerância de chave mínima: raiz e topos de coluna ficam EXATAMENTE onde estão (com 1 cm, pontos vizinhos se fundiam e a ponta do barrilete parava a 1 cm da coluna)
            op ??= new OpcoesRoteamento { CustoCurvaM = 0.6, TrechoMinimoEntreConexoesM = ComprimentoMinimoTrecho.MinimoM, PassoPreenchimentoM = 0.30, ToleranciaChaveM = 0.0005 };
            double z = raiz.Z;
            var r2 = new Ponto2(raiz.X, raiz.Y);
            var terminais = colunas.Select(c => (c.Id, P: new Ponto2(c.X, c.Y))).ToList();
            var grade = GradeHanan.Criar(terminais.Select(t => t.P).Append(r2), Array.Empty<Retangulo2>(), Array.Empty<ParedePlano>(), op);
            foreach (var t in terminais) grade.BloquearArestasPerto(t.P, FolgaColunaM);
            grade.BloquearArestasPerto(r2, FolgaColunaM);
            // nenhum trecho cruza a saída da caixa (do conector da caixa até a raiz)
            if (saidaDe is { } sdo)
            {
                double l = Math.Sqrt((raiz.X - sdo.X) * (raiz.X - sdo.X) + (raiz.Y - sdo.Y) * (raiz.Y - sdo.Y));
                int n = Math.Max(1, (int)Math.Ceiling(l / 0.02));
                for (int i = 0; i <= n; i++)
                {
                    var q = new Ponto2(sdo.X + (raiz.X - sdo.X) * i / n, sdo.Y + (raiz.Y - sdo.Y) * i / n);
                    if (Math.Abs(q.U - r2.U) + Math.Abs(q.V - r2.V) < FolgaColunaM) continue;
                    grade.BloquearArestasPerto(q, FolgaColunaM);
                }
            }
            // o barrilete não pode sair da raiz voltando sobre a saída da caixa
            int proibida = -1;
            if (saidaDe is { } sd)
            {
                double ddx = sd.X - raiz.X, ddy = sd.Y - raiz.Y;
                if (Math.Abs(ddx) > 1e-6 || Math.Abs(ddy) > 1e-6)
                    proibida = Math.Abs(ddx) >= Math.Abs(ddy) ? (ddx > 0 ? 0 : 1) : (ddy > 0 ? 2 : 3);
            }
            var arvore = ArvoreSteiner.Construir(grade, r2, terminais, op, proibida);

            var ramos = arvore.Ramos.Where(r => r.Roteado && r.Pontos.Count >= 1).ToList();
            var polis = ramos.Select(r => r.Pontos.ToList()).ToList();
            var cortes = polis.Select(_ => new SortedSet<int>()).ToList();
            var tes = new List<Ponto2>();

            static bool Igual(Ponto2 a, Ponto2 b) => Math.Abs(a.U - b.U) < 1e-6 && Math.Abs(a.V - b.V) < 1e-6;
            static bool Sobre(Ponto2 a, Ponto2 b, Ponto2 p)
            {
                if (Math.Abs(a.U - b.U) < 1e-6) return Math.Abs(p.U - a.U) < 1e-6 && p.V > Math.Min(a.V, b.V) + 1e-6 && p.V < Math.Max(a.V, b.V) - 1e-6;
                if (Math.Abs(a.V - b.V) < 1e-6) return Math.Abs(p.V - a.V) < 1e-6 && p.U > Math.Min(a.U, b.U) + 1e-6 && p.U < Math.Max(a.U, b.U) - 1e-6;
                return false;
            }

            // junções: a ponta de cada ramo cai sobre outro ramo (meio = tê que parte o hospedeiro; vértice/ponta = tê no nó)
            for (int k = 0; k < polis.Count; k++)
            {
                var j = polis[k][^1];
                if (polis[k].Count < 2 || Igual(j, r2)) continue;
                for (int h = 0; h < polis.Count; h++)
                {
                    if (h == k) continue;
                    var host = polis[h];
                    bool achou = false;
                    for (int s = 0; s < host.Count && !achou; s++)
                    {
                        if (Igual(host[s], j))
                        {
                            if (s > 0 && s < host.Count - 1) cortes[h].Add(s);
                            achou = true;
                        }
                        else if (s + 1 < host.Count && Sobre(host[s], host[s + 1], j))
                        {
                            host.Insert(s + 1, j);
                            var novos = cortes[h].Select(c => c > s ? c + 1 : c).ToList();
                            cortes[h].Clear(); foreach (var c in novos) cortes[h].Add(c);
                            cortes[h].Add(s + 1);
                            achou = true;
                        }
                    }
                    if (achou) { if (!tes.Any(t => Igual(t, j))) tes.Add(j); break; }
                }
            }

            // topo de coluna sobre o qual o barrilete passa reto (ramo de um ponto só): o vértice foi comprimido; reinsere e parte ali
            foreach (var (id, p) in terminais)
                for (int h = 0; h < polis.Count; h++)
                {
                    var host = polis[h];
                    for (int s = 0; s + 1 < host.Count; s++)
                        if (Sobre(host[s], host[s + 1], p))
                        {
                            host.Insert(s + 1, p);
                            var novos = cortes[h].Select(c => c > s ? c + 1 : c).ToList();
                            cortes[h].Clear(); foreach (var c in novos) cortes[h].Add(c);
                            break;
                        }
                }

            // topo de coluna em que o barrilete passa reto (ramo de um ponto só) ou em que chegam dois ramos: tê no topo
            foreach (var (id, p) in terminais)
            {
                int pontas = polis.Count(pl => pl.Count >= 2 && (Igual(pl[0], p) || Igual(pl[^1], p)));
                int meios = polis.Count(pl => pl.Count >= 3 && pl.Skip(1).Take(pl.Count - 2).Any(q => Igual(q, p)));
                // + a própria coluna que desce
                if (pontas + 2 * meios + 1 >= 3 && !tes.Any(t => Igual(t, p))) tes.Add(p);
                if (meios > 0)
                    for (int h = 0; h < polis.Count; h++)
                        for (int s = 1; s < polis[h].Count - 1; s++)
                            if (Igual(polis[h][s], p)) cortes[h].Add(s);
            }
            // raiz com dois ramos: tê (a saída da caixa chega nela)
            if (polis.Count(pl => pl.Count >= 2 && Igual(pl[^1], r2)) >= 2 && !tes.Any(t => Igual(t, r2))) tes.Add(r2);

            // fatia cada ramo nos cortes e orienta no sentido do fluxo (da junção para o terminal)
            var pecas = new List<List<Ponto2>>();
            for (int k = 0; k < polis.Count; k++)
            {
                var pl = polis[k];
                if (pl.Count < 2) continue;
                var lim = new List<int> { 0 }; lim.AddRange(cortes[k]); lim.Add(pl.Count - 1);
                for (int i = 0; i < lim.Count - 1; i++)
                {
                    var f = pl.Skip(lim[i]).Take(lim[i + 1] - lim[i] + 1).ToList();
                    f.Reverse();
                    if (f.Count >= 2) pecas.Add(f);
                }
            }
            // ordem de fluxo: busca em largura a partir da raiz
            var ordenadas = new List<List<Ponto2>>();
            var fronteira = new List<Ponto2> { r2 };
            var restantes = new List<List<Ponto2>>(pecas);
            while (restantes.Count > 0)
            {
                var prox = restantes.Where(pc => fronteira.Any(f => Igual(f, pc[0]))).ToList();
                if (prox.Count == 0) { ordenadas.AddRange(restantes); break; }
                foreach (var pc in prox) { ordenadas.Add(pc); restantes.Remove(pc); fronteira.Add(pc[^1]); }
            }

            var trechos = ordenadas.Select(pc => (IReadOnlyList<Ponto3>)ArvoreSteiner.Comprimir(pc).Select(q => new Ponto3(q.U, q.V, z)).ToList()).ToList();
            return new BarrileteRoteado(trechos, tes.Select(t => new Ponto3(t.U, t.V, z)).ToList(), arvore.NaoRoteados);
        }
    }
}
