using System;
using System.Collections.Generic;
using System.Globalization;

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

        /// <summary>Descida/subida vertical reta (X,Y constantes). Vazia quando já está na cota.</summary>
        public static IReadOnlyList<Ponto3> PrumadaReta(double x, double y, double zAparelho, double zRamal)
            => Math.Abs(zAparelho - zRamal) < 1e-3
                ? Array.Empty<Ponto3>()
                : new[] { new Ponto3(x, y, zAparelho), new Ponto3(x, y, zRamal) };
    }
}
