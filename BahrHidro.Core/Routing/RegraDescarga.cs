using System;
using BahrHidro.Core.Hydraulic.Network;

namespace BahrHidro.Core.Routing
{
    public enum TipoDescarga { Nenhum, ValvulaDescarga, CaixaAcoplada }

    /// <summary>
    /// ABNT NBR 5626: diferencia a bacia/mictório com VÁLVULA DE DESCARGA (vazão alta, coluna própria) da bacia com CAIXA ACOPLADA
    /// (vazão baixa, pode dividir ramal com outros aparelhos).
    /// </summary>
    public static class RegraDescarga
    {
        /// <summary>DN mínimo da coluna exclusiva de válvula de descarga (mm).</summary>
        public const double DnMinimoValvulaMm = 40.0;
        /// <summary>DN mínimo do sub-ramal de bacia com caixa acoplada (mm).</summary>
        public const double DnMinimoCaixaMm = 25.0;

        public static TipoDescarga Classificar(AparelhoCena a)
        {
            ArgumentNullException.ThrowIfNull(a);
            return Classificar(a.Categoria, a.Nome);
        }

        public static TipoDescarga Classificar(string? categoria, string? nome)
        {
            var c = CatalogoAparelhosAguaFria.Classificar((categoria ?? "") + " " + (nome ?? ""))
                    ?? CatalogoAparelhosAguaFria.Classificar(nome) ?? CatalogoAparelhosAguaFria.Classificar(categoria);
            if (c == null) return TipoDescarga.Nenhum;
            if (ReferenceEquals(c, CatalogoAparelhosAguaFria.BaciaValvula) || ReferenceEquals(c, CatalogoAparelhosAguaFria.MictorioValvula))
                return TipoDescarga.ValvulaDescarga;
            if (ReferenceEquals(c, CatalogoAparelhosAguaFria.BaciaCaixa))
                return TipoDescarga.CaixaAcoplada;
            return TipoDescarga.Nenhum;
        }
    }
}
