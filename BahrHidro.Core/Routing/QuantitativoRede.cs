using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Routing
{
    public sealed record LinhaQuantitativoTubo(string Sistema, double DiametroMm, int Trechos, double ComprimentoM);

    public sealed record LinhaQuantitativoConexao(string Descricao, int Quantidade);

    public sealed record QuantitativoDoPlano(IReadOnlyList<LinhaQuantitativoTubo> Tubos, IReadOnlyList<LinhaQuantitativoConexao> Conexoes)
    {
        public double ComprimentoTotalM => Tubos.Sum(t => t.ComprimentoM);

        /// <summary>CSV (separador ';', decimal vírgula) para abrir direto no Excel brasileiro.</summary>
        public string ParaCsv()
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            var sb = new StringBuilder();
            sb.AppendLine("Tipo;Sistema/Descrição;DN (mm);Trechos;Quantidade (m ou un)");
            foreach (var t in Tubos) sb.AppendLine($"Tubo;{t.Sistema};{t.DiametroMm.ToString("F0", pt)};{t.Trechos};{t.ComprimentoM.ToString("F2", pt)}");
            foreach (var c in Conexoes) sb.AppendLine($"Conexão;{c.Descricao};;;{c.Quantidade}");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Lista de materiais do plano (metros por sistema/DN e conexões): joelhos 90°/45° pelos vértices de cada polilinha, tês pelos pontos
    /// de derivação, registros pelo plano, reduções onde dois trechos de DN diferentes se encontram.
    /// É a previsão feita ANTES de criar no Revit; a contagem do modelo final pode diferir por peças que o Revit insere nas Preferências de Roteamento.
    /// </summary>
    public static class QuantitativoRede
    {
        public static QuantitativoDoPlano Calcular(PlanoDeTracado plano)
        {
            ArgumentNullException.ThrowIfNull(plano);
            var tubos = new Dictionary<(string, double), (int N, double L)>();
            int j90 = 0, j45 = 0;
            var pontasPorDn = new Dictionary<(long, long, long), HashSet<double>>();

            foreach (var s in plano.Segmentos)
            {
                double len = 0;
                for (int i = 1; i < s.Pontos.Count; i++)
                {
                    var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                    len += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));
                    if (i >= 2)
                    {
                        var o = s.Pontos[i - 2];
                        double ux = a.X - o.X, uy = a.Y - o.Y, uz = a.Z - o.Z, vx = b.X - a.X, vy = b.Y - a.Y, vz = b.Z - a.Z;
                        double lu = Math.Sqrt(ux * ux + uy * uy + uz * uz), lv = Math.Sqrt(vx * vx + vy * vy + vz * vz);
                        if (lu > 1e-9 && lv > 1e-9)
                        {
                            double ang = Math.Acos(Math.Clamp((ux * vx + uy * vy + uz * vz) / (lu * lv), -1, 1)) * 180.0 / Math.PI;
                            if (ang > 67.5) j90++; else if (ang > 10) j45++;
                        }
                    }
                }
                var chave = (s.Sistema, s.DiametroMm);
                tubos.TryGetValue(chave, out var atual);
                tubos[chave] = (atual.N + 1, atual.L + len);

                foreach (var p in new[] { s.Pontos[0], s.Pontos[^1] })
                {
                    var k = (Q(p.X), Q(p.Y), Q(p.Z));
                    if (!pontasPorDn.TryGetValue(k, out var set)) pontasPorDn[k] = set = new HashSet<double>();
                    set.Add(s.DiametroMm);
                }
            }

            int reducoes = pontasPorDn.Values.Count(set => set.Count > 1);
            var conexoes = new List<LinhaQuantitativoConexao>();
            if (j90 > 0) conexoes.Add(new("Joelho 90°", j90));
            if (j45 > 0) conexoes.Add(new("Joelho 45°", j45));
            if (plano.PontosDeTe.Count > 0) conexoes.Add(new("Tê", plano.PontosDeTe.Count));
            if (reducoes > 0) conexoes.Add(new("Redução/luva de redução", reducoes));
            foreach (var g in plano.Registros.GroupBy(r => r.Tipo == "pressao" ? "Registro de pressão" : "Registro de gaveta"))
                conexoes.Add(new(g.Key, g.Count()));
            if (plano.CaixasSifonadas.Count > 0) conexoes.Add(new("Caixa sifonada", plano.CaixasSifonadas.Count));

            var linhas = tubos.OrderBy(k => k.Key.Item1, StringComparer.Ordinal).ThenBy(k => k.Key.Item2)
                .Select(k => new LinhaQuantitativoTubo(k.Key.Item1, k.Key.Item2, k.Value.N, Math.Round(k.Value.L, 3))).ToList();
            return new QuantitativoDoPlano(linhas, conexoes);
        }

        private static long Q(double v) => (long)Math.Round(v * 100.0); // 1 cm
    }
}
