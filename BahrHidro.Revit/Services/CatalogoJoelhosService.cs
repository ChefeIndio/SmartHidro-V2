using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BahrHidro.UI;

namespace BahrHidro.Revit
{
    /// <summary>Catálogo de joelhos do projeto: lista as famílias de joelho carregadas e define qual o tipo de tubo usa nas curvas.</summary>
    public static class CatalogoJoelhosService
    {
        public static List<RevitJoelhoInfo> Listar(Document doc)
        {
            var usados = new Dictionary<long, List<string>>();
            foreach (PipeType pt in new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>())
            {
                var rpm = pt.RoutingPreferenceManager;
                if (rpm == null) continue;
                int n = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Elbows);
                for (int i = 0; i < n; i++)
                {
                    long id = rpm.GetRule(RoutingPreferenceRuleGroupType.Elbows, i)?.MEPPartId?.Value ?? -1;
                    if (id < 0) continue;
                    if (!usados.TryGetValue(id, out var l)) usados[id] = l = new List<string>();
                    l.Add(pt.Name);
                }
            }

            return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PipeFitting).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(s => PipeRoutingProfileService.EhCompativelComGrupo(s, RoutingPreferenceRuleGroupType.Elbows) && !BahrHidro.Core.Routing.PlanejadorTipoTubo.Bloqueada(s.FamilyName, s.Name))
                .Select(s => new RevitJoelhoInfo(s.Id.Value, s.FamilyName, s.Name, AnguloDoNome($"{s.FamilyName} {s.Name}"),
                    usados.TryGetValue(s.Id.Value, out var u) ? u.Distinct().ToList() : new List<string>()))
                .OrderBy(j => j.Familia, StringComparer.CurrentCultureIgnoreCase).ThenBy(j => j.Tipo, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>Põe o joelho como primeira regra de joelho do tipo de tubo (vale para todos os diâmetros). Retorna mensagem para o usuário.</summary>
        public static string Aplicar(Document doc, long pipeTypeId, long symbolId)
        {
            if (doc.GetElement(new ElementId(pipeTypeId)) is not PipeType pt) throw new InvalidOperationException("Selecione um tipo de tubo válido.");
            if (doc.GetElement(new ElementId(symbolId)) is not FamilySymbol fs || !PipeRoutingProfileService.EhCompativelComGrupo(fs, RoutingPreferenceRuleGroupType.Elbows))
                throw new InvalidOperationException("Selecione um joelho válido da lista.");
            if (BahrHidro.Core.Routing.PlanejadorTipoTubo.Bloqueada(fs.FamilyName, fs.Name)) throw new InvalidOperationException($"A família '{fs.FamilyName}' está marcada como \"não usar\" e não entra nas Preferências de Roteamento.");
            if (!BahrHidro.Core.Routing.PlanejadorTipoTubo.LinhasCompativeis(pt.Name, fs.FamilyName + " " + fs.Name)) throw new InvalidOperationException($"O joelho '{fs.FamilyName} : {fs.Name}' é de outra linha (Soldável/Roscável) que o tipo de tubo '{pt.Name}'; não é possível misturar.");
            var rpm = pt.RoutingPreferenceManager ?? throw new InvalidOperationException("Este tipo de tubo não tem Preferências de Roteamento.");

            using var tx = SmartHidroTransacoes.Criar(doc, "Smart Hidro - Catalogar Joelho");
            tx.Start();
            if (!fs.IsActive) { fs.Activate(); doc.Regenerate(); }

            // evita regra duplicada para o mesmo joelho
            int n = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Elbows);
            for (int i = n - 1; i >= 0; i--)
                if (rpm.GetRule(RoutingPreferenceRuleGroupType.Elbows, i)?.MEPPartId == fs.Id)
                    rpm.RemoveRule(RoutingPreferenceRuleGroupType.Elbows, i);

            var regra = new RoutingPreferenceRule(fs.Id, $"SmartHidro - {fs.FamilyName}");
            regra.AddCriterion(PrimarySizeCriterion.All());
            rpm.AddRule(RoutingPreferenceRuleGroupType.Elbows, regra, 0);
            tx.ConfirmarOuFalhar();
            return $"'{fs.FamilyName} : {fs.Name}' é agora o joelho preferencial do tipo de tubo '{pt.Name}'.";
        }

        internal static double? AnguloDoNome(string nome)
        {
            var m = Regex.Match(nome, @"(?<!\d)(11[.,]25|22[.,]5|30|45|60|90)(?!\d)");
            return m.Success ? double.Parse(m.Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture) : null;
        }
    }
}
