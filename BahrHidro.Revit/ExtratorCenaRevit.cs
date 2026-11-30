using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BahrHidro.Core.Routing;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Camada 1 (Extrator): lê o modelo e devolve DTOs puros de BahrHidro.Core.Routing. Não decide nada de traçado.
    /// Hoje reaproveita o contexto arquitetônico do RevitAutoRouter (paredes, vãos, perfis de aço, com vínculos);
    /// a unificação com o RevitSpatialCache fica para a etapa de faxina.
    /// </summary>
    internal static class ExtratorCenaRevit
    {
        private const double PesParaMetros = 0.3048;

        /// <param name="idParaPonto">saída: Id do aparelho na cena → ponto original (para ligar ao conector real).</param>
        public static CenaHidraulica Extrair(
            RevitAutoRouter.RoutingSpatialContext contexto,
            IReadOnlyList<DetectedRoutingPoint> pontos,
            double cotaPisoM,
            double diametroMm,
            (string Nome, double XFt, double YFt, double ZFt, double DirX, double DirY)? origem,
            bool incluirObstaculos,
            out Dictionary<string, DetectedRoutingPoint> idParaPonto)
        {
            idParaPonto = new Dictionary<string, DetectedRoutingPoint>();
            var aparelhos = new List<AparelhoCena>();
            for (int i = 0; i < pontos.Count; i++)
            {
                var p = pontos[i];
                string id = i.ToString(CultureInfo.InvariantCulture);
                idParaPonto[id] = p;
                aparelhos.Add(new AparelhoCena(id, p.Name, p.FixtureCategory, p.X, p.Y, p.BaseZ, p.PointHeightMeters,
                    p.OutwardDirX, p.OutwardDirY, p.Weight, diametroMm));
            }

            var paredes = contexto.Walls.Select((w, i) => new ParedeCena(
                "P" + i.ToString(CultureInfo.InvariantCulture),
                w.X1 * PesParaMetros, w.Y1 * PesParaMetros, w.X2 * PesParaMetros, w.Y2 * PesParaMetros,
                w.Width * PesParaMetros, w.MinZ * PesParaMetros, w.MaxZ * PesParaMetros)).ToList();

            // portas e janelas SEMPRE entram (nenhum tubo pode cortar um vão); perfis de steel frame só quando pedido
            var obstaculos = new List<ObstaculoCena>();
            obstaculos.AddRange(contexto.OpeningObstacles.Select(b => Caixa("Porta/Janela", b)));
            if (incluirObstaculos) obstaculos.AddRange(contexto.SteelObstacles.Select(b => Caixa("Steel Frame", b)));

            OrigemCena? o = origem is { } s
                ? new OrigemCena(s.Nome, s.XFt * PesParaMetros, s.YFt * PesParaMetros, s.ZFt * PesParaMetros, s.DirX, s.DirY)
                : null;

            return new CenaHidraulica(aparelhos, paredes, obstaculos, cotaPisoM, null, o);
        }

        private static ObstaculoCena Caixa(string categoria, RevitAutoRouter.WorldBox b) => new(categoria,
            b.MinX * PesParaMetros, b.MaxX * PesParaMetros, b.MinY * PesParaMetros, b.MaxY * PesParaMetros,
            b.MinZ * PesParaMetros, b.MaxZ * PesParaMetros);
    }
}
