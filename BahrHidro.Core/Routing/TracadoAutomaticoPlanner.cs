using System;
using System.Collections.Generic;

namespace BahrHidro.Core.Routing
{
    public sealed class PontoTracadoItem
    {
        public long ElementIdValue { get; set; }
        public string TipoAparelho { get; set; } = "Lavatório";
        public double AlturaPontoMetros { get; set; } = 0.60;
        public double DiametroMm { get; set; } = 25.0;
    }

    public static class TracadoAutomaticoPlanner
    {
        public static Func<IList<PontoTracadoItem>, string>? GerarTracado3DCallback { get; set; }
        public static Func<string>? DetectarAguaFriaCallback { get; set; }

        public static double ObterAlturaNormativaMetros(string? tipoOuNome)
        {
            // Auditoria E4: catálogo único. Antes "vaso/bacia" era testado antes de "válvula", e a bacia com
            // válvula de descarga recebia 0,20 m em vez de 1,10 m; pia de cozinha divergia do outro módulo.
            return BahrHidro.Core.Hydraulic.Network.CatalogoAparelhosAguaFria.Classificar(tipoOuNome)?.AlturaPontoM ?? 0.60;
        }
    }
}
