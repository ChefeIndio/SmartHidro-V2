namespace BahrHidro.Core.Catalog
{
    /// <summary>Nome de exibição de cada material do catálogo (usado nas listas da interface).</summary>
    public static class PipeMaterialNomes
    {
        public static string Descricao(PipeMaterial material) => material switch
        {
            PipeMaterial.PvcSoldavel => "PVC Soldável",
            PipeMaterial.PvcRoscavel => "PVC Roscável",
            PipeMaterial.Ppr => "PPR",
            _ => material.ToString()
        };
    }
}
