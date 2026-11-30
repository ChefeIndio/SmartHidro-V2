using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BahrHidro.Core.Routing
{
    public enum ModoPlanoRamal
    {
        /// <summary>Ramal horizontal a uma altura fixa acima do piso (ex.: 0,30 m ou 0,60 m).</summary>
        AlturaFixa,
        /// <summary>Ramal horizontal abaixo do forro, com folga (entreforro).</summary>
        Forro
    }

    public sealed class OpcoesCotas
    {
        public ModoPlanoRamal Modo { get; init; } = ModoPlanoRamal.AlturaFixa;
        /// <summary>Altura do plano do ramal acima do piso (AlturaFixa). Padrão de projeto: 0,60 m (0,30 m para ramais baixos).</summary>
        public double AlturaRamalM { get; init; } = 0.60;
        /// <summary>Distância do eixo do ramal ao forro (Forro).</summary>
        public double FolgaForroM { get; init; } = 0.30;
        /// <summary>Distância mínima do eixo ao piso/forro para o plano ser considerado válido.</summary>
        public double MargemMinimaM { get; init; } = 0.10;
    }

    /// <summary>Cotas padronizadas: os ramais horizontais correm num plano fixo e só há descidas/subidas verticais retas.</summary>
    public static class PlanoCotas
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        public static double CotaRamal(double cotaPisoM, double? cotaForroM, OpcoesCotas? opcoes, out string? aviso)
        {
            opcoes ??= new OpcoesCotas();
            aviso = null;
            double z;
            if (opcoes.Modo == ModoPlanoRamal.Forro)
            {
                if (cotaForroM is double forro)
                    z = forro - opcoes.FolgaForroM;
                else
                {
                    z = cotaPisoM + opcoes.AlturaRamalM;
                    aviso = "Forro não informado: o ramal foi traçado na altura fixa de " + opcoes.AlturaRamalM.ToString("F2", PtBr) + " m.";
                }
            }
            else z = cotaPisoM + opcoes.AlturaRamalM;

            if (z < cotaPisoM + opcoes.MargemMinimaM)
            {
                z = cotaPisoM + opcoes.MargemMinimaM;
                aviso = "Cota do ramal abaixo da margem mínima do piso: ajustada para " + (z - cotaPisoM).ToString("F2", PtBr) + " m.";
            }
            if (cotaForroM is double f && z > f - opcoes.MargemMinimaM)
            {
                z = f - opcoes.MargemMinimaM;
                aviso = "Cota do ramal acima da margem mínima do forro: ajustada para " + (z - cotaPisoM).ToString("F2", PtBr) + " m acima do piso.";
            }
            return z;
        }

        /// <summary>
        /// Evita descida/subida curta: a prumada de cada aparelho só pode ter 0 (já está no plano) ou pelo menos <paramref name="minimoM"/>.
        /// Procura, de 1 em 1 cm, a cota livre mais próxima da pedida (dentro do piso+margem e forro−margem). Sem solução, mantém a cota.
        /// </summary>
        public static double AjustarParaPrumadas(double zM, IEnumerable<double> cotasPontosM, double cotaPisoM, double? cotaForroM, out string? aviso,
            double minimoM = 0.15, double margemM = 0.10, IEnumerable<double>? planosOcupadosM = null, double espacoPlanosM = 0.08, int lado = 0)
        {
            aviso = null;
            var pts = cotasPontosM.ToList();
            var ocupados = planosOcupadosM?.ToList() ?? new List<double>();
            bool Livre(double z) => pts.All(h => Math.Abs(h - z) < 1e-6 || Math.Abs(h - z) >= minimoM - 1e-9)
                                    && ocupados.All(o => Math.Abs(o - z) >= espacoPlanosM - 1e-9);
            if (Livre(zM)) return zM;
            double lo = cotaPisoM + margemM, hi = (cotaForroM ?? cotaPisoM + 2.60) - margemM;
            // candidatas: a cota exata de cada ponto (esse aparelho fica sem prumada) e uma varredura de 1 em 1 cm
            var candidatas = pts.Where(h => h >= lo - 1e-9 && h <= hi + 1e-9).Select(h => h)
                .Concat(Enumerable.Range(1, 300).SelectMany(k => new[] { zM + k * 0.01, zM - k * 0.01 }).Where(z => z >= lo - 1e-9 && z <= hi + 1e-9))
                .Where(z => lado == 0 || (lado > 0 ? z >= zM - 1e-9 : z <= zM + 1e-9))
                .OrderBy(z => Math.Abs(z - zM)).ToList();
            foreach (double z in candidatas)
                if (Livre(z))
                {
                    aviso = "Cota do ramal ajustada de " + (zM - cotaPisoM).ToString("F2", PtBr) + " m para " + (z - cotaPisoM).ToString("F2", PtBr) +
                            " m acima do piso: evita descida/subida menor que " + minimoM.ToString("F2", PtBr) + " m (o Revit não monta joelhos nesse vão).";
                    return z;
                }
            aviso = "Não foi possível afastar o plano do ramal ≥ " + minimoM.ToString("F2", PtBr) + " m de todos os pontos; confira as descidas curtas.";
            return zM;
        }

        /// <summary>Descida/subida vertical reta (X,Y constantes). Vazia quando já está na cota.</summary>
        public static IReadOnlyList<Ponto3> PrumadaReta(double x, double y, double zAparelho, double zRamal)
            => Math.Abs(zAparelho - zRamal) < 1e-3
                ? Array.Empty<Ponto3>()
                : new[] { new Ponto3(x, y, zAparelho), new Ponto3(x, y, zRamal) };
    }
}
