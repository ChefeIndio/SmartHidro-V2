using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BahrHidro.Core.Hydraulic.Network
{
    /// <summary>Resultado da nomeação: um nome "Tubo NN" por tubo e um rótulo por trecho (o mesmo exibido na aba de Dimensionamento).</summary>
    public sealed record AtribuicaoNomesTubo(
        IReadOnlyDictionary<Guid, IReadOnlyList<string>> PorSegmento,
        IReadOnlyDictionary<Guid, string> RotuloDoSegmento,
        int Total);

    /// <summary>
    /// Identificação única "Tubo 01, Tubo 02, ..." (Revit Marca ↔ Core ↔ UI).
    /// Ordem topológica: do reservatório/prumada até os pontos de consumo (largura em largura, na ordem da rede).
    /// Marcas já no padrão e sem repetição são preservadas; vazias, genéricas ou duplicadas recebem o menor número livre.
    /// </summary>
    public static class NomesTubo
    {
        private static readonly Regex Padrao = new(@"^\s*Tubo\s+(\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static int Largura(int total) => Math.Max(2, Math.Max(1, total).ToString(CultureInfo.InvariantCulture).Length);

        public static string Formatar(int numero, int total)
            => $"Tubo {numero.ToString(CultureInfo.InvariantCulture).PadLeft(Largura(total), '0')}";

        public static bool EhPadrao(string? texto, out int numero)
        {
            numero = 0;
            if (string.IsNullOrWhiteSpace(texto)) return false;
            var m = Padrao.Match(texto);
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out numero) && numero > 0;
        }

        /// <summary>Trechos da rede em ordem topológica (montante → jusante). Trechos inalcançáveis vão ao final, na ordem original.</summary>
        public static IReadOnlyList<HydraulicPipeSegment> OrdemTopologica(HydraulicNetwork rede)
        {
            ArgumentNullException.ThrowIfNull(rede);
            var saindo = rede.Segments.GroupBy(s => s.StartNodeId).ToDictionary(g => g.Key, g => g.ToList());
            var entrando = new HashSet<Guid>(rede.Segments.Select(s => s.EndNodeId));

            var origens = rede.Nodes.Where(n => n.Type == HydraulicNodeType.Reservoir).Select(n => n.Id).ToList();
            if (origens.Count == 0)
                origens = rede.Nodes.Where(n => !entrando.Contains(n.Id)).Select(n => n.Id).ToList();

            var resultado = new List<HydraulicPipeSegment>();
            var vistos = new HashSet<Guid>();
            var fila = new Queue<Guid>(origens);
            var nosVisitados = new HashSet<Guid>(origens);
            while (fila.Count > 0)
            {
                var no = fila.Dequeue();
                if (!saindo.TryGetValue(no, out var lista)) continue;
                foreach (var s in lista)
                {
                    if (!vistos.Add(s.Id)) continue;
                    resultado.Add(s);
                    if (nosVisitados.Add(s.EndNodeId)) fila.Enqueue(s.EndNodeId);
                }
            }
            foreach (var s in rede.Segments)
                if (vistos.Add(s.Id)) resultado.Add(s);
            return resultado;
        }

        /// <param name="marcasAtuais">Marcas atuais dos tubos de cada trecho, na ordem do fluxo (null/vazio = sem marca).</param>
        public static AtribuicaoNomesTubo Atribuir(HydraulicNetwork rede, IReadOnlyDictionary<Guid, IReadOnlyList<string?>> marcasAtuais)
        {
            ArgumentNullException.ThrowIfNull(rede);
            ArgumentNullException.ThrowIfNull(marcasAtuais);

            var ordem = OrdemTopologica(rede);
            int total = ordem.Sum(s => marcasAtuais.TryGetValue(s.Id, out var m) ? m.Count : 0);

            // 1) preserva marcas já no padrão (primeira ocorrência de cada número)
            var usados = new HashSet<int>();
            var mantidos = new Dictionary<(Guid, int), int>();
            foreach (var s in ordem)
            {
                if (!marcasAtuais.TryGetValue(s.Id, out var marcas)) continue;
                for (int i = 0; i < marcas.Count; i++)
                    if (EhPadrao(marcas[i], out int n) && usados.Add(n))
                        mantidos[(s.Id, i)] = n;
            }

            // 2) o restante recebe o menor número livre, na ordem topológica
            int proximo = 1;
            var porSegmento = new Dictionary<Guid, IReadOnlyList<string>>();
            var rotulos = new Dictionary<Guid, string>();
            foreach (var s in ordem)
            {
                var nomes = new List<string>();
                int qtd = marcasAtuais.TryGetValue(s.Id, out var marcas) ? marcas.Count : 0;
                for (int i = 0; i < qtd; i++)
                {
                    int numero;
                    if (!mantidos.TryGetValue((s.Id, i), out numero))
                    {
                        while (usados.Contains(proximo)) proximo++;
                        numero = proximo;
                        usados.Add(numero);
                    }
                    nomes.Add(Formatar(numero, total));
                }
                porSegmento[s.Id] = nomes;
                rotulos[s.Id] = nomes.Count == 0 ? s.Name
                    : nomes.Count == 1 ? nomes[0]
                    : $"{nomes[0]} a {nomes[^1].Substring(5)}";
            }
            return new AtribuicaoNomesTubo(porSegmento, rotulos, total);
        }

        /// <summary>Cópia da rede com os trechos renomeados pelo rótulo "Tubo NN" (os nós e os demais dados não mudam).</summary>
        public static void AplicarRotulos(HydraulicNetwork rede, IReadOnlyDictionary<Guid, string> rotulos)
        {
            foreach (var s in rede.Segments.ToList())
            {
                if (!rotulos.TryGetValue(s.Id, out var nome) || nome == s.Name) continue;
                rede.UpdateSegment(new HydraulicPipeSegment
                {
                    Id = s.Id, Name = nome, StartNodeId = s.StartNodeId, EndNodeId = s.EndNodeId, LengthMeters = s.LengthMeters,
                    InternalDiameterMm = s.InternalDiameterMm, AbsoluteRoughnessMm = s.AbsoluteRoughnessMm,
                    TotalLossCoefficientK = s.TotalLossCoefficientK, FlowLitersPerSecond = s.FlowLitersPerSecond
                });
            }
        }
    }
}
