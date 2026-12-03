using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    public enum TipoPernaTorta { ForaDoEixo, Inclinada3D, Degenerada }

    public sealed record PernaTorta(string Rotulo, int Indice, TipoPernaTorta Tipo, double DxM, double DyM, double DzM);

    public sealed record ResultadoNormalizacao(PlanoDeTracado Plano, int PontosAjustados, int PontosRepetidosRemovidos, IReadOnlyList<PernaTorta> Tortas);

    /// <summary>
    /// Última barreira antes do Revit: o Pipe.Create liga exatamente os dois pontos dados, então 3 mm de erro de ponto flutuante numa
    /// perna "reta" viram um tubo torto (e um joelho de 89,7° que o Revit recusa). Aqui os valores quase iguais de cada eixo são
    /// fundidos em um só (XY ≤ 5 mm, Z ≤ 0,5 mm para não achatar caimento de esgoto), em TODO o plano, de modo que os pontos
    /// compartilhados (tês, caixas, registros) continuam coincidentes. Pernas que seguem torcidas depois disso são devolvidas em Tortas.
    /// </summary>
    public static class OrtogonalizadorPlano
    {
        public const double ToleranciaXYM = 0.005;
        public const double ToleranciaZM = 0.0005;
        /// <summary>Inclinação máxima (dz/horizontal) aceita numa perna horizontal: caimento de esgoto (até 10 %).</summary>
        public const double InclinacaoMaximaHorizontal = 0.10;

        public static ResultadoNormalizacao Normalizar(PlanoDeTracado plano, double tolXY = ToleranciaXYM, double tolZ = ToleranciaZM)
        {
            var todos = new List<Ponto3>();
            foreach (var s in plano.Segmentos) todos.AddRange(s.Pontos);
            if (plano.Tes != null) todos.AddRange(plano.Tes);
            if (plano.Caixas != null) foreach (var c in plano.Caixas) { todos.Add(c.Topo); todos.Add(c.Entrada); todos.Add(c.Saida); }
            if (plano.RegistrosAuto != null) todos.AddRange(plano.RegistrosAuto.Select(r => r.Ponto));

            var mx = Agrupar(todos.Select(p => p.X), tolXY);
            var my = Agrupar(todos.Select(p => p.Y), tolXY);
            var mz = Agrupar(todos.Select(p => p.Z), tolZ);
            Ponto3 F(Ponto3 p) => new(mx(p.X), my(p.Y), mz(p.Z));

            int ajustados = 0, removidos = 0;
            var segs = new List<SegmentoTracado>();
            foreach (var s in plano.Segmentos)
            {
                var novos = new List<Ponto3>();
                foreach (var p in s.Pontos)
                {
                    var q = F(p);
                    if (q != p) ajustados++;
                    if (novos.Count > 0 && Igual(novos[^1], q)) { removidos++; continue; }
                    novos.Add(q);
                }
                segs.Add(s with { Pontos = novos });
            }
            var novoPlano = plano with
            {
                Segmentos = segs,
                Tes = plano.Tes?.Select(F).ToList(),
                Caixas = plano.Caixas?.Select(c => c with { Topo = F(c.Topo), Entrada = F(c.Entrada), Saida = F(c.Saida) }).ToList(),
                RegistrosAuto = plano.RegistrosAuto?.Select(r => r with { Ponto = F(r.Ponto) }).ToList()
            };
            return new ResultadoNormalizacao(novoPlano, ajustados, removidos, Auditar(novoPlano));
        }

        /// <summary>Pernas que não são horizontais/verticais retas: 2+ eixos com deslocamento real, ou subida com componente horizontal.</summary>
        public static List<PernaTorta> Auditar(PlanoDeTracado plano, double tolM = ToleranciaXYM)
        {
            var r = new List<PernaTorta>();
            foreach (var s in plano.Segmentos)
                for (int i = 1; i < s.Pontos.Count; i++)
                {
                    var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                    double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y), dz = Math.Abs(b.Z - a.Z);
                    double h = Math.Sqrt(dx * dx + dy * dy);
                    if (h < 1e-9 && dz < 1e-9) { r.Add(new PernaTorta(s.Rotulo, i - 1, TipoPernaTorta.Degenerada, dx, dy, dz)); continue; }
                    if (h > tolM && dz > InclinacaoMaximaHorizontal * h) { r.Add(new PernaTorta(s.Rotulo, i - 1, TipoPernaTorta.Inclinada3D, dx, dy, dz)); continue; }
                    // desvio lateral pequeno mas real numa perna axial (> tolerância e < 1 cm): o tubo sairia torto
                    if (h > tolM && dx > 1e-9 && dy > 1e-9 && Math.Min(dx, dy) < 0.02 * Math.Max(dx, dy) + tolM && Math.Min(dx, dy) > 1e-6)
                        r.Add(new PernaTorta(s.Rotulo, i - 1, TipoPernaTorta.ForaDoEixo, dx, dy, dz));
                }
            return r;
        }

        private static bool Igual(Ponto3 a, Ponto3 b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Z - b.Z) < 1e-9;

        /// <summary>Funde valores a ≤ tol do primeiro do grupo no valor mais frequente (empate: o menor). Não encadeia (sem deriva).</summary>
        private static Func<double, double> Agrupar(IEnumerable<double> valores, double tol)
        {
            var ord = valores.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).Distinct().OrderBy(v => v).ToList();
            var mapa = new Dictionary<double, double>();
            int i = 0;
            while (i < ord.Count)
            {
                int j = i; while (j + 1 < ord.Count && ord[j + 1] - ord[i] <= tol) j++;
                double rep = ord[i];
                if (j > i)
                {
                    // representante: o valor "redondo" do grupo (menos casas decimais), senão o primeiro
                    rep = ord.Skip(i).Take(j - i + 1).OrderBy(v => Math.Abs(v - Math.Round(v, 3)) < 1e-12 ? 0 : 1).ThenBy(v => v).First();
                }
                for (int k = i; k <= j; k++) mapa[ord[k]] = rep;
                i = j + 1;
            }
            return v => mapa.TryGetValue(v, out var r) ? r : v;
        }
    }
}
