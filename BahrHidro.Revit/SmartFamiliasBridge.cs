#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace BahrHidro.Revit;

public sealed class SmartFamiliaItemDisponivel
{
    public string Nome { get; set; } = "";
    public string Origem { get; set; } = "";
    public string Categoria { get; set; } = "";
    public string CaminhoArquivo { get; set; } = "";
}

public static class SmartFamiliasBridge
{
    private static readonly string PastaSync = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SmartFamilias");

    private static string CatalogoPath => Path.Combine(PastaSync, "catalog.json");
    private static string RvtIndexPath => Path.Combine(PastaSync, "rvt_index.json");

    private sealed class CatalogoDto
    {
        public List<ItemRfaDto> Familias { get; set; } = new();
    }

    private sealed class ItemRfaDto
    {
        public string Nome { get; set; } = "";
        public string Caminho { get; set; } = "";
        public string CategoriaPasta { get; set; } = "";
    }

    private sealed class RvtCacheDto
    {
        public Dictionary<string, RvtEntradaDto> Arquivos { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class RvtEntradaDto
    {
        public string Caminho { get; set; } = "";
        public List<RvtSubItemDto> Itens { get; set; } = new();
    }

    private sealed class RvtSubItemDto
    {
        public string Nome { get; set; } = "";
        public string Categoria { get; set; } = "";
        public string Kind { get; set; } = "";
    }

    private sealed class OverwriteLoadOpts : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool inUse, out bool overwrite)
        {
            overwrite = true;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool inUse, out FamilySource source, out bool overwrite)
        {
            source = FamilySource.Family;
            overwrite = true;
            return true;
        }
    }

    private sealed class UseDestDuplicateHandler : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
            => DuplicateTypeAction.UseDestinationTypes;
    }

    public static List<SmartFamiliaItemDisponivel> ListarDisponiveis()
    {
        var lista = new List<SmartFamiliaItemDisponivel>();

        try
        {
            if (File.Exists(CatalogoPath))
            {
                var cat = JsonSerializer.Deserialize<CatalogoDto>(File.ReadAllText(CatalogoPath, Encoding.UTF8));
                if (cat != null)
                {
                    foreach (var f in cat.Familias)
                    {
                        if (!File.Exists(f.Caminho)) continue;
                        lista.Add(new SmartFamiliaItemDisponivel
                        {
                            Nome = f.Nome,
                            Origem = "RFA",
                            Categoria = f.CategoriaPasta,
                            CaminhoArquivo = f.Caminho
                        });
                    }
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists(RvtIndexPath))
            {
                var cache = JsonSerializer.Deserialize<RvtCacheDto>(File.ReadAllText(RvtIndexPath, Encoding.UTF8));
                if (cache != null)
                {
                    foreach (var ent in cache.Arquivos.Values)
                    {
                        if (!File.Exists(ent.Caminho)) continue;
                        foreach (var sub in ent.Itens)
                        {
                            lista.Add(new SmartFamiliaItemDisponivel
                            {
                                Nome = sub.Nome,
                                Origem = sub.Kind.Equals("PipeType", StringComparison.OrdinalIgnoreCase) ? "RVT_PipeType" : "RVT_Family",
                                Categoria = sub.Categoria,
                                CaminhoArquivo = ent.Caminho
                            });
                        }
                    }
                }
            }
        }
        catch { }

        return lista;
    }

    public static Family? ObterOuCarregarFamilia(Document doc, string termoBusca)
    {
        var existente = new FilteredElementCollector(doc)
            .OfClass(typeof(Family))
            .Cast<Family>()
            .FirstOrDefault(f => f.Name.Contains(termoBusca, StringComparison.OrdinalIgnoreCase));
        if (existente != null) return existente;

        try
        {
            if (File.Exists(CatalogoPath))
            {
                var cat = JsonSerializer.Deserialize<CatalogoDto>(File.ReadAllText(CatalogoPath, Encoding.UTF8));
                var rfa = cat?.Familias.FirstOrDefault(f =>
                    f.Nome.Contains(termoBusca, StringComparison.OrdinalIgnoreCase) && File.Exists(f.Caminho));

                if (rfa != null)
                {
                    Family? carregada = null;
                    ExecutarComTransacao(doc, $"SmartHidro: Carregar {rfa.Nome}", () =>
                    {
                        doc.LoadFamily(rfa.Caminho, new OverwriteLoadOpts(), out carregada);
                    });
                    if (carregada != null) return carregada;

                    var rec = new FilteredElementCollector(doc)
                        .OfClass(typeof(Family))
                        .Cast<Family>()
                        .FirstOrDefault(f => f.Name.Equals(rfa.Nome, StringComparison.OrdinalIgnoreCase));
                    if (rec != null) return rec;
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists(RvtIndexPath))
            {
                var cache = JsonSerializer.Deserialize<RvtCacheDto>(File.ReadAllText(RvtIndexPath, Encoding.UTF8));
                if (cache != null)
                {
                    foreach (var ent in cache.Arquivos.Values)
                    {
                        var match = ent.Itens.FirstOrDefault(i =>
                            i.Kind.Equals("Family", StringComparison.OrdinalIgnoreCase) &&
                            i.Nome.Contains(termoBusca, StringComparison.OrdinalIgnoreCase));

                        if (match == null || !File.Exists(ent.Caminho)) continue;
                        if (!string.IsNullOrWhiteSpace(doc.PathName) &&
                            doc.PathName.Equals(ent.Caminho, StringComparison.OrdinalIgnoreCase)) continue;

                        var (srcDoc, abertoPorNos) = AbrirDocumentoSeguro(doc, ent.Caminho);
                        if (srcDoc == null) continue;
                        try
                        {
                            var famSrc = new FilteredElementCollector(srcDoc)
                                .OfClass(typeof(Family))
                                .Cast<Family>()
                                .FirstOrDefault(f => f.Name.Equals(match.Nome, StringComparison.OrdinalIgnoreCase));

                            var symIds = famSrc?.GetFamilySymbolIds();
                            if (symIds != null && symIds.Count > 0)
                            {
                                var opts = new CopyPasteOptions();
                                opts.SetDuplicateTypeNamesHandler(new UseDestDuplicateHandler());
                                ExecutarComTransacao(doc, $"SmartHidro: Importar {match.Nome}", () =>
                                {
                                    ElementTransformUtils.CopyElements(srcDoc, symIds, doc, Transform.Identity, opts);
                                });

                                return new FilteredElementCollector(doc)
                                    .OfClass(typeof(Family))
                                    .Cast<Family>()
                                    .FirstOrDefault(f => f.Name.Equals(match.Nome, StringComparison.OrdinalIgnoreCase));
                            }
                        }
                        finally
                        {
                            if (abertoPorNos) { try { srcDoc.Close(false); } catch { } }
                        }
                    }
                }
            }
        }
        catch { }

        return null;
    }

    public static FamilySymbol? ObterSimboloOuCarregar(Document doc, string termoFamilia, string? termoTipo = null)
    {
        var fam = ObterOuCarregarFamilia(doc, termoFamilia);
        if (fam == null) return null;

        var simbolos = fam.GetFamilySymbolIds()
            .Select(id => doc.GetElement(id) as FamilySymbol)
            .Where(s => s != null)
            .Cast<FamilySymbol>()
            .ToList();

        var escolhido = string.IsNullOrWhiteSpace(termoTipo)
            ? simbolos.FirstOrDefault()
            : (simbolos.FirstOrDefault(s => s.Name.Contains(termoTipo, StringComparison.OrdinalIgnoreCase)) ?? simbolos.FirstOrDefault());

        if (escolhido != null && !escolhido.IsActive)
        {
            ExecutarComTransacao(doc, $"SmartHidro: Ativar {escolhido.Name}", () => escolhido.Activate());
        }

        return escolhido;
    }

    public static PipeType? ObterOuCarregarPipeType(Document doc, string termoBusca)
    {
        var existente = new FilteredElementCollector(doc)
            .OfClass(typeof(PipeType))
            .Cast<PipeType>()
            .FirstOrDefault(p => p.Name.Contains(termoBusca, StringComparison.OrdinalIgnoreCase));
        if (existente != null) return existente;

        try
        {
            if (!File.Exists(RvtIndexPath)) return null;
            var cache = JsonSerializer.Deserialize<RvtCacheDto>(File.ReadAllText(RvtIndexPath, Encoding.UTF8));
            if (cache == null) return null;

            foreach (var ent in cache.Arquivos.Values)
            {
                var match = ent.Itens.FirstOrDefault(i =>
                    i.Kind.Equals("PipeType", StringComparison.OrdinalIgnoreCase) &&
                    i.Nome.Contains(termoBusca, StringComparison.OrdinalIgnoreCase));

                if (match == null || !File.Exists(ent.Caminho)) continue;
                if (!string.IsNullOrWhiteSpace(doc.PathName) &&
                    doc.PathName.Equals(ent.Caminho, StringComparison.OrdinalIgnoreCase)) continue;

                var (srcDoc, abertoPorNos) = AbrirDocumentoSeguro(doc, ent.Caminho);
                if (srcDoc == null) continue;
                try
                {
                    var ptSrc = new FilteredElementCollector(srcDoc)
                        .OfClass(typeof(PipeType))
                        .Cast<PipeType>()
                        .FirstOrDefault(p => p.Name.Equals(match.Nome, StringComparison.OrdinalIgnoreCase));

                    if (ptSrc != null)
                    {
                        var opts = new CopyPasteOptions();
                        opts.SetDuplicateTypeNamesHandler(new UseDestDuplicateHandler());
                        ExecutarComTransacao(doc, $"SmartHidro: Importar Tubo {match.Nome}", () =>
                        {
                            ElementTransformUtils.CopyElements(srcDoc, new[] { ptSrc.Id }, doc, Transform.Identity, opts);
                        });

                        return new FilteredElementCollector(doc)
                            .OfClass(typeof(PipeType))
                            .Cast<PipeType>()
                            .FirstOrDefault(p => p.Name.Equals(match.Nome, StringComparison.OrdinalIgnoreCase));
                    }
                }
                finally
                {
                    if (abertoPorNos) { try { srcDoc.Close(false); } catch { } }
                }
            }
        }
        catch { }

        return null;
    }

    private static (Document? Doc, bool AbertoPorNos) AbrirDocumentoSeguro(Document activeDoc, string rvtPath)
    {
        foreach (Document d in activeDoc.Application.Documents)
        {
            if (!string.IsNullOrWhiteSpace(d.PathName) &&
                d.PathName.Equals(rvtPath, StringComparison.OrdinalIgnoreCase))
                return (d, false);
        }
        try { return (activeDoc.Application.OpenDocumentFile(rvtPath), true); }
        catch { return (null, false); }
    }

    private static void ExecutarComTransacao(Document doc, string nomeTx, Action acao)
    {
        if (doc.IsModifiable)
        {
            acao();
            return;
        }
        using var tx = new Transaction(doc, nomeTx);
        tx.Start();
        acao();
        tx.Commit();
    }
}