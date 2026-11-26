using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.HotWater
{
    public sealed record SolarNbr15569Entrada(
        double VolumeConsumoLitrosDia,      // volume de água quente consumido por dia, na temperatura de consumo
        double TemperaturaConsumoC,         // ex.: 40 °C
        double TemperaturaArmazenamentoC,   // ex.: 50 a 60 °C
        double TemperaturaAmbienteC,        // média anual / água fria
        double IrradiacaoGlobalKwhM2Dia,    // IG média anual do local
        double FrTauAlfa,                   // coeficiente de ganho do coletor (etiqueta INMETRO/PBE)
        double FrUL,                        // coeficiente de perdas do coletor (etiqueta INMETRO/PBE)
        double LatitudeGraus,
        double? InclinacaoGraus = null,     // β; null = inclinação ótima (|latitude| + 10°)
        double DesvioNorteGraus = 0.0,      // γ: desvio azimutal em relação ao norte geográfico
        double? PerdasKwhDia = null,        // perdas dos circuitos; null = 15% da energia útil
        double AreaPorColetorM2 = 2.0);

    public sealed record SolarNbr15569Resultado(
        double VolumeArmazenamentoLitros,
        double EnergiaUtilKwhDia,
        double EnergiaPerdasKwhDia,
        double FatorCorrecaoInstalacao,
        double PmdeeKwhM2,
        double AreaColetoraM2,
        int NumeroColetores,
        IReadOnlyList<string> Alertas);

    /// <summary>
    /// Dimensionamento de aquecimento solar pelo método da ABNT NBR 15569:
    ///   Varmaz = Vconsumo·(Tconsumo − Tamb)/(Tarmaz − Tamb), com Varmaz ≥ 0,75·Vconsumo;
    ///   Eútil = Varmaz·ρ·cp·(Tarmaz − Tamb)/3600; Eperdas = 0,15·Eútil (na falta do cálculo detalhado);
    ///   PMDEE = 4,901·(Frτα − 0,0249·FrUL);
    ///   FCinstal = 1 / (1 − [1,2·10⁻⁴·(β − βótimo)² + 3,5·10⁻⁵·γ²]), βótimo = |latitude| + 10°;
    ///   Acoletora = (Eútil + Eperdas)·FCinstal·4,901 / (PMDEE·IG).
    ///
    /// Auditoria E1: a versão anterior usava "η × irradiação média da macrorregião", sem o coletor real
    /// (etiqueta INMETRO) nem a correção de inclinação/orientação.
    /// </summary>
    public static class SolarNbr15569
    {
        private const double RhoKgPorLitro = 1.0;
        private const double CpKjPorKgC = 4.18;

        public static double Pmdee(double frTauAlfa, double frUL) => 4.901 * (frTauAlfa - 0.0249 * frUL);

        public static double FatorCorrecaoInstalacao(double inclinacaoGraus, double inclinacaoOtimaGraus, double desvioNorteGraus)
        {
            double termo = 1.2e-4 * Math.Pow(inclinacaoGraus - inclinacaoOtimaGraus, 2) + 3.5e-5 * Math.Pow(desvioNorteGraus, 2);
            if (termo >= 0.95)
                throw new ArgumentException("Inclinação/orientação fora da faixa de validade do fator de correção (perdas excessivas).");
            return 1.0 / (1.0 - termo);
        }

        public static SolarNbr15569Resultado Dimensionar(SolarNbr15569Entrada e)
        {
            if (e.VolumeConsumoLitrosDia <= 0) throw new ArgumentException("Volume de consumo deve ser positivo.");
            if (e.TemperaturaArmazenamentoC <= e.TemperaturaAmbienteC + 1)
                throw new ArgumentException("A temperatura de armazenamento deve ser maior que a ambiente.");
            if (e.IrradiacaoGlobalKwhM2Dia <= 0) throw new ArgumentException("Informe a irradiação global média do local.");

            var alertas = new List<string>();

            double vArmaz = e.VolumeConsumoLitrosDia * (e.TemperaturaConsumoC - e.TemperaturaAmbienteC) /
                            (e.TemperaturaArmazenamentoC - e.TemperaturaAmbienteC);
            double minimo = 0.75 * e.VolumeConsumoLitrosDia;
            if (vArmaz < minimo)
            {
                vArmaz = minimo;
                alertas.Add("NBR 15569: volume de armazenamento elevado a 75% do volume de consumo (valor mínimo sugerido).");
            }

            double eUtil = vArmaz * RhoKgPorLitro * CpKjPorKgC * (e.TemperaturaArmazenamentoC - e.TemperaturaAmbienteC) / 3600.0;
            double ePerdas = e.PerdasKwhDia ?? 0.15 * eUtil;

            double betaOtimo = Math.Abs(e.LatitudeGraus) + 10.0;
            double beta = e.InclinacaoGraus ?? betaOtimo;
            double fc = FatorCorrecaoInstalacao(beta, betaOtimo, e.DesvioNorteGraus);
            if (beta < 15.0)
                alertas.Add("Inclinação abaixo de 15°: confira a validade do fator de correção na NBR 15569 e a autolimpeza do coletor.");

            double pmdee = Pmdee(e.FrTauAlfa, e.FrUL);
            if (pmdee <= 0) throw new ArgumentException("Coeficientes Frτα/FrUL resultam em PMDEE não positivo: confira a etiqueta INMETRO do coletor.");

            double area = (eUtil + ePerdas) * fc * 4.901 / (pmdee * e.IrradiacaoGlobalKwhM2Dia);
            int n = Math.Max(1, (int)Math.Ceiling(area / Math.Max(0.5, e.AreaPorColetorM2) - 1e-9));

            return new SolarNbr15569Resultado(
                Math.Round(vArmaz, 1), Math.Round(eUtil, 3), Math.Round(ePerdas, 3), Math.Round(fc, 4),
                Math.Round(pmdee, 3), Math.Round(area, 2), n, alertas);
        }
    }

    public sealed record ConsumoAguaQuente(string Tipologia, double LitrosPorUnidadeDia60C, string Unidade, string Observacao = "");

    /// <summary>
    /// Consumo diário de água quente a 60 °C — valores clássicos de referência da literatura técnica
    /// brasileira (antigo anexo da NBR 7198; reproduzidos em Macintyre e Creder). A NBR 5626:2020 não
    /// fixa consumo per capita: estes valores são referência e devem ser confirmados com o contratante.
    ///
    /// Auditoria E1: BoilerCalculator e HotWaterThermalSizingCalculator tinham tabelas divergentes
    /// (hotel 60 × 80 L, hospital 125 × 110 L). Esta é a fonte única para as duas.
    /// </summary>
    public static class ConsumoAguaQuenteReferencia
    {
        public static readonly IReadOnlyList<ConsumoAguaQuente> Tabela = new List<ConsumoAguaQuente>
        {
            new("Alojamento provisório", 24, "pessoa"),
            new("Casa popular ou rural", 36, "pessoa"),
            new("Residência", 45, "pessoa"),
            new("Apartamento", 60, "pessoa"),
            new("Quartel", 45, "pessoa"),
            new("Escola (internato)", 45, "pessoa"),
            new("Hotel (sem cozinha e lavanderia)", 36, "hóspede"),
            new("Hospital", 125, "leito"),
            new("Restaurante e similares", 12, "refeição"),
            new("Lavanderia", 15, "kg de roupa seca")
        }.AsReadOnly();

        public static double Obter(string tipologia)
            => Tabela.FirstOrDefault(c => c.Tipologia == tipologia)?.LitrosPorUnidadeDia60C
               ?? throw new ArgumentException($"Tipologia de água quente '{tipologia}' não cadastrada.");
    }

    /// <summary>Propriedades físicas da água.</summary>
    public static class PropriedadesAgua
    {
        // Viscosidade cinemática da água (×10⁻⁶ m²/s) a pressão atmosférica — valores físicos tabelados.
        private static readonly (double T, double Nu)[] Tabela =
        {
            (0, 1.787), (5, 1.519), (10, 1.306), (15, 1.139), (20, 1.004), (25, 0.893),
            (30, 0.801), (40, 0.658), (50, 0.553), (60, 0.474), (70, 0.413), (80, 0.364), (90, 0.326), (100, 0.294)
        };

        /// <summary>
        /// Viscosidade cinemática (m²/s) por interpolação linear. Auditoria E1: a rede de água quente usava o
        /// valor de 20 °C (1,004·10⁻⁶); a 60 °C a viscosidade é menos da metade, o que muda Reynolds e o atrito.
        /// </summary>
        public static double ViscosidadeCinematica(double temperaturaC)
        {
            double t = Math.Clamp(temperaturaC, 0, 100);
            for (int i = 1; i < Tabela.Length; i++)
            {
                if (t <= Tabela[i].T)
                {
                    var (t0, n0) = Tabela[i - 1];
                    var (t1, n1) = Tabela[i];
                    return (n0 + (n1 - n0) * (t - t0) / (t1 - t0)) * 1e-6;
                }
            }
            return Tabela[^1].Nu * 1e-6;
        }
    }
}
