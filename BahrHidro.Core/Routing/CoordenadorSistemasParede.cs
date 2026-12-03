using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Escalonamento de cotas e afastamentos entre sistemas que dividem a mesma parede (água fria × água quente × esgoto).
    /// Condição física: para dois tubos de raios r₁ e r₂, a folga livre entre as superfícies é d − r₁ − r₂ ≥ f (f = 2 cm).
    /// Nos planos horizontais isso vira |z₁ − z₂| ≥ r₁ + r₂ + f; nas prumadas, a distância em planta entre os eixos precisa ser a mesma.
    /// O coordenador procura, em ordem crescente de custo (afastamento lateral + desnível), a menor combinação (lateral, Δz, lado) para a qual
    /// a rede nova não tem NENHUM par de trechos de sistemas diferentes com folga menor que f.
    /// Regra de lado (místuradores): visto do ambiente, de frente para a parede, a água quente fica à ESQUERDA e a fria à DIREITA.
    /// </summary>
    public static class CoordenadorSistemasParede
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
        public const double FolgaPadraoM = 0.02;

        public static double SeparacaoMinimaM(double dnAMm, double dnBMm, double folgaM = FolgaPadraoM)
            => dnAMm / 2000.0 + dnBMm / 2000.0 + folgaM;

        /// <summary>Cotas (m) dos trechos horizontais da rede existente, sem repetição.</summary>
        public static IReadOnlyList<double> PlanosHorizontais(IEnumerable<SegmentoTracado>? redes)
        {
            var z = new SortedSet<double>();
            if (redes == null) return Array.Empty<double>();
            foreach (var s in redes)
                for (int i = 1; i < s.Pontos.Count; i++)
                {
                    var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                    if (Math.Abs(a.Z - b.Z) < 1e-6 && Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > 1e-6) z.Add(Math.Round(a.Z, 4));
                }
            return z.ToList();
        }

        public static double MaiorRaioM(IEnumerable<SegmentoTracado>? redes)
            => redes == null || !redes.Any() ? 0.0 : redes.Max(s => s.DiametroMm) / 2000.0;

        /// <summary>
        /// Visto do ambiente, de frente para a parede (normal n aponta da parede para o ambiente), a esquerda do observador é (n_y, −n_x).
        /// true quando <paramref name="quente"/> está à esquerda de <paramref name="fria"/> (distância ao longo da parede &gt; 1 mm).
        /// </summary>
        public static bool QuenteAEsquerda((double X, double Y) quente, (double X, double Y) fria, double nx, double ny)
            => (quente.X - fria.X) * ny + (quente.Y - fria.Y) * -nx > 1e-3;

        /// <summary>
        /// Confere, para cada aparelho de água quente, o aparelho de água fria vizinho (≤ <paramref name="alcanceM"/>, mesma parede): a quente
        /// precisa estar à esquerda. Devolve um alerta por misturador invertido (lista vazia = tudo certo).
        /// </summary>
        public static IReadOnlyList<string> VerificarMisturadores(IReadOnlyList<AparelhoCena> quentes, IReadOnlyList<AparelhoCena> frias,
            IReadOnlyList<ParedeCena> paredes, double alcanceM = 0.60)
        {
            var alertas = new List<string>();
            foreach (var q in quentes)
            {
                var f = frias.Where(x => Math.Sqrt((x.X - q.X) * (x.X - q.X) + (x.Y - q.Y) * (x.Y - q.Y)) <= alcanceM)
                    .OrderBy(x => Math.Sqrt((x.X - q.X) * (x.X - q.X) + (x.Y - q.Y) * (x.Y - q.Y))).FirstOrDefault();
                if (f == null) continue;
                var pj = ProjetorParede.Projetar(q.X, q.Y, q.CotaPontoM, paredes, direcaoPreferida: (q.DirX, q.DirY));
                if (pj == null) continue;
                if (!QuenteAEsquerda((q.X, q.Y), (f.X, f.Y), pj.NormalX, pj.NormalY))
                    alertas.Add($"Misturador '{q.Nome}': a água quente deveria ficar à esquerda e a fria à direita (vista do ambiente); o conector da família está invertido.");
            }
            return alertas;
        }

        /// <summary>Menor folga livre (m) entre a rede nova e as existentes de OUTROS sistemas; +∞ quando não há par.</summary>
        public static double MenorFolgaM(IReadOnlyList<SegmentoTracado> existentes, IReadOnlyList<SegmentoTracado> novos)
        {
            double pior = double.PositiveInfinity;
            var todos = existentes.Concat(novos).ToList();
            foreach (var c in VerificadorColisoes.Verificar(todos, folgaMinimaM: double.PositiveInfinity)
                         .Where(c => c.Tipo == TipoConflito.SistemasDiferentes))
            {
                bool umDeCada = (existentes.Any(e => e.Rotulo == c.RotuloA) && novos.Any(n => n.Rotulo == c.RotuloB))
                                || (existentes.Any(e => e.Rotulo == c.RotuloB) && novos.Any(n => n.Rotulo == c.RotuloA));
                if (umDeCada) pior = Math.Min(pior, c.DistanciaLivreM);
            }
            return pior;
        }

        /// <summary>
        /// Gera a rede coordenada com as <see cref="CenaHidraulica.RedesExistentes"/>. Sem redes existentes, é a geração normal.
        /// Escalonamento: ordem crescente de (afastamento lateral + desnível); a primeira combinação sem conflito vence. Se nenhuma resolver,
        /// devolve a de maior folga e um alerta explícito com a folga residual — nunca aceita interseção em silêncio.
        /// </summary>
        public static PlanoDeTracado Gerar(CenaHidraulica cena, OpcoesTracadoAF? op = null)
        {
            ArgumentNullException.ThrowIfNull(cena);
            op ??= new OpcoesTracadoAF();
            var existentes = cena.RedesExistentes?.Where(s => !string.Equals(s.Sistema, op.Sistema, StringComparison.OrdinalIgnoreCase)).ToList()
                             ?? new List<SegmentoTracado>();
            if (existentes.Count == 0) return GeradorTracadoAguaFria.Gerar(cena, op);

            double folga = Math.Max(op.FolgaEntreSistemasM, 0.0);
            double sep = SeparacaoMinimaM(op.DiametroMm, existentes.Max(s => s.DiametroMm), folga);
            // lateral: o do pedido; passos de 1 cm até o limite de embutimento (meia espessura + 3 cm de argamassa)
            double espMax = cena.Paredes.Count == 0 ? 0.12 : cena.Paredes.Max(w => w.EspessuraM);
            double latBase = Math.Abs(op.OffsetLateralM);
            double latMax = Math.Max(latBase, espMax / 2.0 + 0.03);
            var laterais = new SortedSet<double> { latBase };
            if (latBase > 0 || op.Sistema != "Água Fria")
                for (double l = Math.Max(latBase, 0.05); l <= latMax + 1e-9; l += 0.01) laterais.Add(Math.Round(l, 3));
            int ladoPref = op.LadoCotaPreferido != 0 ? op.LadoCotaPreferido : Math.Sign(op.OffsetCotaM);
            var lados = ladoPref != 0 ? new[] { ladoPref } : new[] { 1, -1 };
            double dzBase = Math.Max(Math.Abs(op.OffsetCotaM), 0.0);
            var dzs = new SortedSet<double> { dzBase };
            for (int k = 0; k <= 14; k++) dzs.Add(Math.Round(Math.Max(dzBase, sep) + k * 0.05, 3));

            var cands = new List<(double Lat, double Dz, int Lado)>();
            foreach (var l in laterais) foreach (var d in dzs) foreach (var ld in lados) cands.Add((l, d, ld));
            cands = cands.OrderBy(c => c.Lat * 0.5 + c.Dz).ThenBy(c => c.Lado == ladoPref ? 0 : 1).ToList();

            PlanoDeTracado? melhor = null; double melhorFolga = double.NegativeInfinity;
            (double Lat, double Dz, int Lado) melhorCand = default;
            var cenaComRedes = cena;
            foreach (var c in cands)
            {
                var o = Variante(op, c.Lat, c.Dz * c.Lado, c.Lado);
                PlanoDeTracado p;
                try { p = GeradorTracadoAguaFria.Gerar(cenaComRedes, o); }
                catch (InvalidOperationException) { continue; }
                double f = MenorFolgaM(existentes, p.Segmentos);
                if (f > melhorFolga) { melhorFolga = f; melhor = p; melhorCand = c; }
                if (f >= folga - 1e-9) break;
            }
            if (melhor == null) return GeradorTracadoAguaFria.Gerar(cena, op);

            var alertas = melhor.Alertas.ToList();
            if (melhorFolga >= folga - 1e-9)
                alertas.Add($"Coordenação entre sistemas: '{op.Sistema}' escalonada (afastamento lateral {melhorCand.Lat.ToString("F2", PtBr)} m, desnível {(melhorCand.Dz * melhorCand.Lado).ToString("+0.00;-0.00", PtBr)} m): folga mínima de {(double.IsPositiveInfinity(melhorFolga) ? "—" : (melhorFolga * 100).ToString("F1", PtBr) + " cm")} em relação às redes existentes.");
            else
                alertas.Add($"Coordenação entre sistemas: NÃO foi possível garantir a folga de {(folga * 100).ToString("F0", PtBr)} cm; folga residual de {(melhorFolga * 100).ToString("F1", PtBr)} cm (negativa = interseção). Confira o trecho no modelo.");
            return new PlanoDeTracado(melhor.Segmentos, alertas, melhor.Tes, melhor.Caixas, melhor.RegistrosAuto);
        }

        private static OpcoesTracadoAF Variante(OpcoesTracadoAF o, double lateral, double offsetCota, int lado) => new()
        {
            Cotas = o.Cotas, Roteamento = o.Roteamento, Sistema = o.Sistema, DiametroMm = o.DiametroMm,
            OffsetLateralM = lateral, OffsetCotaM = offsetCota, DistanciaSaidaOrigemM = o.DistanciaSaidaOrigemM,
            EspacamentoMinimoPrumadasM = o.EspacamentoMinimoPrumadasM, ToleranciaMesmaParedeM = o.ToleranciaMesmaParedeM, AlinhamentoM = o.AlinhamentoM,
            LarguraMaximaUM = o.LarguraMaximaUM, FolgaObstaculoM = o.FolgaObstaculoM, AlcanceParedeM = o.AlcanceParedeM, ParedePorAparelho = o.ParedePorAparelho,
            DiametroValvulaDescargaMm = o.DiametroValvulaDescargaMm, AfastamentoColunasM = o.AfastamentoColunasM, DegrauCotaColunaM = o.DegrauCotaColunaM,
            CotaPlanoFixaM = o.CotaPlanoFixaM, PernaMinimaPontaM = o.PernaMinimaPontaM, PernaMinimaInternaM = o.PernaMinimaInternaM, FolgaVergaM = o.FolgaVergaM,
            LadoCotaPreferido = lado, FolgaEntreSistemasM = o.FolgaEntreSistemasM, PontosReservados = o.PontosReservados
        };
    }
}
