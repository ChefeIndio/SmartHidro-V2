using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Água fria em Light Steel Framing: a distribuição horizontal corre no entreforro (cota do forro − 0,30 m), FORA da faixa das paredes
    /// (entre os montantes não há como correr tubo na horizontal); dentro da parede só descidas verticais retas, no eixo da parede, até a
    /// cota do conector, mais uma perna horizontal curta e perpendicular até o aparelho. Só Core: sem Revit.
    /// </summary>
    internal static class GeradorTracadoLsf
    {
        /// <summary>Folga entre o forro e o plano de distribuição (m).</summary>
        public const double FolgaForroM = 0.30;
        private const double SaidaOrigemM = 0.25;
        private const double AfastamentoDaFaceM = 0.10;
        private static readonly CultureInfo PtBr = new("pt-BR");

        private sealed class Tomada
        {
            public AparelhoCena A = null!;
            public ParedeCena W = null!;
            public double Fx, Fy;          // pé da descida (eixo da parede)
            public double Nx, Ny;          // normal: do eixo para o lado do aparelho
            public double Cx, Cy;          // conector (lado do aparelho)
            public double Tx, Ty;          // início da distribuição no plano do entreforro
            public double S;               // posição ao longo da parede
        }

        public static PlanoDeTracado Gerar(CenaHidraulica cena, OpcoesTracadoAF op)
        {
            var alertas = new List<string>();
            var segmentos = new List<SegmentoTracado>();
            var tes = new List<Ponto3>();

            double topoParedes = cena.Paredes.Count > 0 ? cena.Paredes.Max(w => w.ZMaxM) : cena.CotaPisoM + 2.80;
            double forro = cena.CotaForroM ?? topoParedes;
            double zp = forro - FolgaForroM;
            double maisAlto = cena.Aparelhos.Max(a => a.CotaPontoM);
            if (zp < maisAlto + ComprimentoMinimoTrecho.MinimoM)
            {
                alertas.Add($"LSF: o plano do entreforro ({(zp - cena.CotaPisoM).ToString("F2", PtBr)} m) ficou a menos de 0,15 m do ponto mais alto; confira a cota do forro.");
                zp = maisAlto + ComprimentoMinimoTrecho.MinimoM;
            }

            var tomadas = new List<Tomada>();
            foreach (var a in cena.Aparelhos)
            {
                var pr = ProjetorParede.Projetar(a.X, a.Y, a.CotaPontoM, cena.Paredes, op.AlcanceParedeM, direcaoPreferida: (a.DirX, a.DirY), ambientes: cena.Ambientes);
                var w = pr == null ? null : cena.Paredes.FirstOrDefault(p => p.Id == pr.ParedeId);
                if (pr == null || w == null)
                {
                    alertas.Add($"LSF: '{a.Nome}' sem parede ao alcance ({op.AlcanceParedeM.ToString("F2", PtBr)} m): sem descida dentro da parede; ligue-o manualmente.");
                    continue;
                }
                double nx = pr.NormalX, ny = pr.NormalY, nl = Math.Sqrt(nx * nx + ny * ny);
                if (nl < 1e-9) { nx = a.DirX; ny = a.DirY; nl = Math.Sqrt(nx * nx + ny * ny); }
                if (nl < 1e-9) { nx = 0; ny = 1; nl = 1; }
                nx /= nl; ny /= nl;
                double meia = w.EspessuraM / 2;
                // conector no aparelho; se ele está longe da parede (ponto de inserção no meio da peça) fica na face, com a perna mínima de ponta
                double dist = pr.DistanciaM <= 0.30 ? Math.Max(pr.DistanciaM, ComprimentoMinimoTrecho.MinimoPontaAparelhoM) : meia + 0.02;
                dist = Math.Max(dist, meia + 0.01);
                double ux = (w.X2 - w.X1) / w.Comprimento, uy = (w.Y2 - w.Y1) / w.Comprimento;
                tomadas.Add(new Tomada
                {
                    A = a, W = w, Fx = pr.X, Fy = pr.Y, Nx = nx, Ny = ny,
                    Cx = pr.X + nx * dist, Cy = pr.Y + ny * dist,
                    Tx = pr.X + nx * (meia + AfastamentoDaFaceM), Ty = pr.Y + ny * (meia + AfastamentoDaFaceM),
                    S = (pr.X - w.X1) * ux + (pr.Y - w.Y1) * uy
                });
            }
            if (tomadas.Count == 0)
            {
                alertas.Add("LSF: nenhum aparelho com parede ao alcance; nada foi traçado.");
                return new PlanoDeTracado(segmentos, alertas, tes);
            }

            // descida de cada aparelho: conector → pé (horizontal curta, perpendicular à parede) → entreforro (vertical reta no eixo) → início da distribuição
            foreach (var t in tomadas)
            {
                var pts = new List<Ponto3>
                {
                    new(t.Cx, t.Cy, t.A.CotaPontoM), new(t.Fx, t.Fy, t.A.CotaPontoM), new(t.Fx, t.Fy, zp), new(t.Tx, t.Ty, zp)
                };
                segmentos.Add(new SegmentoTracado($"{op.Sistema} - {t.A.Nome}", op.Sistema, op.DiametroMm, 0, pts, t.A.Id));
            }

            // distribuição: um tronco por parede/lado, no entreforro, paralelo à parede e afastado da sua face
            var grupos = tomadas.GroupBy(t => (t.W.Id, Lado: Math.Sign(Math.Round(t.Nx * 1000) + Math.Round(t.Ny * 1000) * 1e-3))).ToList();
            double ex = 0, ey = 0;
            bool temOrigem = cena.Origem is OrigemCena;
            if (cena.Origem is OrigemCena o)
            {
                double l = Math.Sqrt(o.DirX * o.DirX + o.DirY * o.DirY);
                double dx = l < 0.05 ? 1 : o.DirX / l, dy = l < 0.05 ? 0 : o.DirY / l;
                ex = o.X + dx * SaidaOrigemM; ey = o.Y + dy * SaidaOrigemM;
                var topo = new Ponto3(ex, ey, zp);
                var alim = new List<Ponto3> { new(o.X, o.Y, o.Z), new(ex, ey, o.Z), topo };
                var ligacoes = new List<List<Ponto3>>();
                int k = 0;
                foreach (var g in grupos)
                {
                    var lista = g.OrderBy(t => t.S).ToList();
                    var w = lista[0].W;
                    double ux = (w.X2 - w.X1) / w.Comprimento, uy = (w.Y2 - w.Y1) / w.Comprimento;
                    double nx = lista[0].Nx, ny = lista[0].Ny;
                    double meia = w.EspessuraM / 2;
                    double vT = meia + AfastamentoDaFaceM;
                    double sE = (ex - w.X1) * ux + (ey - w.Y1) * uy;
                    // a ligação com a alimentação não pode cair sobre uma saída de aparelho (tê junto de tê)
                    foreach (var t in lista)
                        if (Math.Abs(sE - t.S) < ComprimentoMinimoTrecho.MinimoM)
                            sE = t.S + (sE >= t.S ? 1 : -1) * ComprimentoMinimoTrecho.MinimoM;
                    // ponto de ligação sobre a reta do tronco (posição sE ao longo da parede, afastado da face pela normal)
                    var pE = new Ponto3(w.X1 + ux * sE + nx * vT, w.Y1 + uy * sE + ny * vT, zp);

                    var tronco = lista.Select(t => (S: t.S, P: new Ponto3(t.Tx, t.Ty, zp), Tap: true)).ToList();
                    tronco.Add((sE, pE, false));
                    tronco = tronco.OrderBy(q => q.S).ToList();
                    if (tronco.Count >= 2)
                    {
                        string rot = grupos.Count > 1 ? $"{op.Sistema} - distribuição no entreforro {++k}" : $"{op.Sistema} - distribuição no entreforro";
                        segmentos.Add(new SegmentoTracado(rot, op.Sistema, op.DiametroMm, 0, tronco.Select(q => q.P).ToList()));
                        for (int i = 1; i < tronco.Count - 1; i++) tes.Add(tronco[i].P);   // derivações (aparelho ou alimentação) no meio do tronco
                    }
                    // perna da alimentação até a reta do tronco, no sentido da normal da parede (ortogonal ao tronco)
                    ligacoes.Add(new List<Ponto3> { topo, pE });
                }
                // a primeira ligação continua a alimentação; as demais saem do mesmo ponto alto
                alim.AddRange(ligacoes[0].Skip(1));
                segmentos.Insert(0, new SegmentoTracado($"{op.Sistema} - alimentação", op.Sistema, op.DiametroMm, 0, alim));
                for (int i = 1; i < ligacoes.Count; i++)
                    segmentos.Insert(i, new SegmentoTracado($"{op.Sistema} - ligação ao entreforro {i + 1}", op.Sistema, op.DiametroMm, 0, ligacoes[i]));
                if (ligacoes.Count > 1) tes.Add(topo);
            }
            else
            {
                alertas.Add("LSF: sem origem do suprimento na cena; foram traçadas só as descidas e a distribuição no entreforro.");
                foreach (var g in grupos)
                {
                    var lista = g.OrderBy(t => t.S).ToList();
                    if (lista.Count < 2) continue;
                    segmentos.Add(new SegmentoTracado($"{op.Sistema} - distribuição no entreforro", op.Sistema, op.DiametroMm, 0, lista.Select(t => new Ponto3(t.Tx, t.Ty, zp)).ToList()));
                    for (int i = 1; i < lista.Count - 1; i++) tes.Add(new Ponto3(lista[i].Tx, lista[i].Ty, zp));
                }
            }

            alertas.Add($"Light Steel Framing: distribuição horizontal no entreforro a {(zp - cena.CotaPisoM).ToString("F2", PtBr)} m do piso (forro {(forro - cena.CotaPisoM).ToString("F2", PtBr)} m − 0,30 m), fora da faixa das paredes; " +
                        "dentro da parede só descidas verticais retas até a cota de cada aparelho.");
            if (!temOrigem) alertas.Add("LSF: informe a origem do suprimento para ligar a alimentação.");
            return new PlanoDeTracado(segmentos, alertas, tes);
        }
    }
}
