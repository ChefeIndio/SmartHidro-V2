using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Detailing
{
    public enum EstiloVisualVista { Aramado, LinhasOcultas, Sombreado, SombreadoComArestas }
    public enum NivelDetalheVista { Grosso, Medio, Fino }

    /// <summary>
    /// Como a vista 3D isométrica da rede deve ser configurada, sem tipos do Revit (testável). O Revit traduz cada valor em
    /// <c>DisplayStyle</c>/<c>ViewDetailLevel</c> e aplica a cor com preenchimento sólido (<c>IsometricoExecutivoVisual</c>).
    /// Aramado/linhas ocultas com cor só nas linhas deixa o tubo fino e sem volume: o padrão é sombreado com arestas, nível fino e
    /// a rede preenchida na cor do sistema.
    /// </summary>
    public sealed record PerfilVistaIsometrica(
        EstiloVisualVista Estilo,
        NivelDetalheVista Detalhe,
        bool PreencherRedeComCorSolida,
        int TransparenciaContextoPercent)
    {
        public static PerfilVistaIsometrica Padrao { get; } = new(EstiloVisualVista.SombreadoComArestas, NivelDetalheVista.Fino, true, 65);

        /// <summary>true quando o tubo aparece só como traço: estilo aramado, ou linhas ocultas sem preenchimento da rede.</summary>
        public bool ParecerAramado => Estilo == EstiloVisualVista.Aramado || (Estilo == EstiloVisualVista.LinhasOcultas && !PreencherRedeComCorSolida);
    }

    /// <summary>Cor da rede na vista 3D: azul para água fria, vermelho para água quente (demais sistemas pela tabela ABNT).</summary>
    public static class CoresRedeVista
    {
        public static SistemaCorABNT Resolver(DisciplinaHidraulica disciplina) => DetalhamentoFinoPlanner.ObterCorSistemaABNT(disciplina);

        /// <summary>Pelo nome do tipo de sistema (ex.: "Domestic Hot Water", "Água Quente"), por palavras inteiras.</summary>
        public static SistemaCorABNT Resolver(string? nomeSistema) => DetalhamentoFinoPlanner.ObterCorSistemaABNT(nomeSistema);

        public static bool PredominaAzul(SistemaCorABNT c) => c.B > c.R + 40 && c.B > c.G;
        public static bool PredominaVermelho(SistemaCorABNT c) => c.R > c.G + 100 && c.R > c.B + 100;
    }
}
