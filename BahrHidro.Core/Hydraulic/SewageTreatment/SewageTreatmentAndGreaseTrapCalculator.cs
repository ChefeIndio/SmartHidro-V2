using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BahrHidro.Core.Hydraulic.SewageTreatment
{
    public enum SewageBuildingTypology
    {
        ResidenciaPadraoAlto,
        ResidenciaPadraoMedio,
        ResidenciaPadraoBaixo,
        HotelPousada,
        ComercialEscritorio,
        EscolaExternato,
        FabricaIndustria
    }

    public enum ColdMonthTemperatureBand
    {
        MenorOuIgual10C,
        Entre10e20C,
        MaiorQue20C
    }

    /// <summary>
    /// Norma de referência do tratamento individual.
    /// A ABNT NBR 17076:2024 substituiu a NBR 7229:1993 e a NBR 13969:1997; o modo legado continua
    /// disponível porque parte dos órgãos licenciadores ainda o exige.
    /// </summary>
    public enum NormaTratamentoIndividual
    {
        Nbr7229e13969Legado = 0,
        Nbr17076de2024 = 1
    }

    public enum SoilPercolationProfile
    {
        AreiaGrossaPedregulho,
        AreiaFinaSilteArenoso,
        SilteArgiloso,
        ArgilaArenosa,
        ArgilaCompactaImpermeavel
    }

    public sealed record SewageTreatmentInput(
        SewageBuildingTypology Typology,
        int OccupantsCount,
        int KitchenSinksCount,
        ColdMonthTemperatureBand TemperatureBand,
        int CleaningIntervalYears,
        SoilPercolationProfile SoilProfile,
        double WaterTableDepthMeters,
        double PreferredSumidouroDiameterMeters,
        double InletDepthMeters = 0.60,                 // Geratriz inferior do tubo de entrada no sumidouro (m)
        double? ColdMonthTemperatureC = null,           // Temperatura média do mês mais frio (°C) — define K (NBR 7229) e T do filtro (NBR 13969)
        double? PercolationRateMinPerMeter = null,      // Ensaio de percolação (NBR 13969, Anexo A), em min/m
        int? KitchenServedPeople = null,                // N da caixa de gordura especial: pessoas servidas no turno de maior afluxo
        bool CommercialKitchen = false,                 // Restaurante, escola, hospital, quartel... → CGE obrigatória (NBR 8160 5.1.5.1.1 d)
        NormaTratamentoIndividual Norma = NormaTratamentoIndividual.Nbr7229e13969Legado,
        // ---- Somente NBR 17076:2024 ----
        string? TipologiaNbr17076 = null,                    // linha da Tabela 1 (null = equivalência da tipologia legada)
        double? ConsumoMedidoLitrosPorUnidadeDia = null,     // 5.11.3 b): q = 80% do consumo médio histórico (≥ 1 ano)
        int NumeroTanquesSepticos = 1,                       // +1.000 L por tanque adicional
        double IndiceVaziosIv = 1.6,                         // Iv do meio suporte do filtro (1,6 na falta de dado do material)
        ConfiguracaoAlternancia Alternancia = ConfiguracaoAlternancia.DuasUnidadesDe100Porcento,
        double EspessuraParedeSumidouroM = 0.05);            // a área de infiltração usa o diâmetro EXTERNO

    public sealed record SewageTreatmentResult(
        string GreaseTrapModelCode,
        string GreaseTrapDescription,
        double GreaseTrapVolumeLiters,
        int GreaseTrapOutletDnMm,
        double DailySewageFlowLiters,
        double DetentionTimeDays,
        int SludgeAccumulationFactorK,
        double SepticTankUsefulVolumeLiters,
        double SepticTankDiameterMeters,
        double SepticTankUsefulDepthMeters,
        double AnaerobicFilterUsefulVolumeLiters,
        double AnaerobicFilterDiameterMeters,
        double AnaerobicFilterTotalHeightMeters,
        double SoilInfiltrationCoeffLpm2Day,
        double RequiredInfiltrationAreaM2,
        int SumidouroUnitsCount,
        double SumidouroDiameterMeters,
        double SumidouroUsefulDepthMeters,
        List<string> NormativeAlerts,
        string TechnicalMemorialText,
        bool SumidouroViavel = true,
        NormaTratamentoIndividual NormaAplicada = NormaTratamentoIndividual.Nbr7229e13969Legado,
        int NumeroTanquesSepticos = 1);

    public static class SewageTreatmentAndGreaseTrapCalculator
    {
        /// <summary>Distância vertical mínima entre o fundo do sumidouro e o nível máximo do lençol (m).</summary>
        public const double FolgaMinimaLencolMetros = 1.50;
        /// <summary>Camada de brita no fundo do sumidouro (m).</summary>
        public const double CamadaBritaFundoMetros = 0.30;
        /// <summary>Profundidade útil mínima construtiva adotada para um sumidouro (m).</summary>
        public const double ProfundidadeUtilMinimaSumidouroMetros = 1.00;
        /// <summary>Profundidade útil máxima construtiva adotada para um sumidouro (m).</summary>
        public const double ProfundidadeUtilMaximaSumidouroMetros = 3.20;

        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        public static SewageTreatmentResult Calculate(SewageTreatmentInput input)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!double.IsFinite(input.WaterTableDepthMeters) || input.WaterTableDepthMeters <= 0)
                throw new ArgumentException(
                    "Informe a profundidade do nível MÁXIMO do lençol freático (m), medida a partir do terreno. " +
                    "Sem esse dado não é possível verificar a folga mínima de 1,50 m do sumidouro.");

            bool n17076 = input.Norma == NormaTratamentoIndividual.Nbr17076de2024;
            int nTanques = n17076 ? Math.Clamp(input.NumeroTanquesSepticos, 1, 10) : 1;

            int occupants = Math.Max(1, input.OccupantsCount);
            int sinks = Math.Max(0, input.KitchenSinksCount);
            var alertsPre = new List<string>();
            int cleaningYears = Math.Clamp(input.CleaningIntervalYears, 1, 5);

            // =========================================================================
            // 1. CAIXA DE GORDURA (ABNT NBR 8160:1999 - Item 5.1.5 / Tabela 8)
            // =========================================================================
            string gtCode;
            string gtDesc;
            double gtVolumeL;
            int gtOutletDn;

            if (sinks <= 0)
            {
                gtCode = "N/A";
                gtDesc = "Sem pias de cozinha conectadas ao ramal de gordura";
                gtVolumeL = 0;
                gtOutletDn = 75;
            }
            else if (sinks == 1 && !input.CommercialKitchen)
            {
                gtCode = "CGP (Pequena)";
                gtDesc = "Caixa de Gordura Pequena — Cilíndrica Ø int. 300 mm | Septo submerso 200 mm (até 1 pia)";
                gtVolumeL = 18.0;
                gtOutletDn = 75;
            }
            else if (sinks == 2 && !input.CommercialKitchen)
            {
                gtCode = "CGS (Simples)";
                gtDesc = "Caixa de Gordura Simples — Cilíndrica Ø int. 400 mm | Septo submerso 200 mm (até 2 pias)";
                gtVolumeL = 31.0;
                gtOutletDn = 75;
            }
            else if (sinks <= 12 && !input.CommercialKitchen)
            {
                gtCode = "CGD (Dupla)";
                gtDesc = $"Caixa de Gordura Dupla — Cilíndrica Ø int. 600 mm | Septo submerso 350 mm ({sinks} pias)";
                gtVolumeL = 120.0;
                gtOutletDn = 100;
            }
            else
            {
                // NBR 8160 5.1.5.1.3 d): prismática, V = 2N + 20 (N = pessoas servidas pelas cozinhas no turno
                // de maior afluxo), altura molhada 0,60 m, parte submersa do septo 0,40 m, distância mínima
                // septo-saída 0,20 m, saída DN 100. Auditoria C3: antes 0,65 m / 0,35 m e N = ocupantes.
                gtCode = "CGE (Especial)";
                int pessoasServidas = Math.Max(1, input.KitchenServedPeople ?? occupants);
                if (input.KitchenServedPeople is null)
                    alertsPre.Add("NBR 8160: N da caixa de gordura especial não informado — adotado o número de contribuintes. Informe as pessoas servidas pela cozinha no turno de maior afluxo.");
                gtVolumeL = Math.Round(2.0 * pessoasServidas + 20.0, 0);
                double volM3 = gtVolumeL / 1000.0;
                const double hMolhada = 0.60;
                double largura = Math.Max(0.60, Math.Ceiling(Math.Sqrt(volM3 / (2.0 * hMolhada)) * 20.0) / 20.0);
                double comprimento = Math.Max(Math.Round(2.0 * largura, 2), Math.Ceiling(volM3 / (hMolhada * largura) * 20.0) / 20.0);
                gtDesc = $"Caixa de Gordura Especial Prismática ({largura:F2} m × {comprimento:F2} m × altura molhada {hMolhada:F2} m) | " +
                         $"Septo submerso 400 mm | Septo-saída ≥ 0,20 m | V = 2×{pessoasServidas} + 20 = {gtVolumeL:F0} L";
                gtOutletDn = 100;
            }

            // =========================================================================
            // 2. TANQUE SÉPTICO / FOSSA SÉPTICA (ABNT NBR 7229:1993)
            // =========================================================================
            string tipologiaUsada;
            double contribC, freshSludgeLf;
            if (n17076)
            {
                var linha = input.TipologiaNbr17076 is { Length: > 0 } tip
                    ? Nbr17076Parametros.ObterContribuicao(tip)
                    : Nbr17076Parametros.DeTipologiaLegada(input.Typology);
                tipologiaUsada = linha.Tipo;
                contribC = linha.QLitrosPorUnidadeDia;
                freshSludgeLf = linha.LfLitrosPorUnidadeDia;
                if (input.ConsumoMedidoLitrosPorUnidadeDia is double consumo && consumo > 0)
                {
                    contribC = Nbr17076Parametros.ContribuicaoPorConsumoMedido(consumo);
                    tipologiaUsada += $" — q por consumo medido (80% de {consumo:F0} L/unidade.dia, item 5.11.3 b)";
                }
            }
            else
            {
                tipologiaUsada = input.Typology.ToString();
                (contribC, freshSludgeLf) = input.Typology switch
                {
                SewageBuildingTypology.ResidenciaPadraoAlto => (160.0, 1.0),
                SewageBuildingTypology.ResidenciaPadraoMedio => (130.0, 1.0),
                SewageBuildingTypology.ResidenciaPadraoBaixo => (100.0, 1.0),
                SewageBuildingTypology.HotelPousada => (100.0, 1.0),
                SewageBuildingTypology.ComercialEscritorio => (50.0, 0.20),
                SewageBuildingTypology.EscolaExternato => (50.0, 0.20),
                SewageBuildingTypology.FabricaIndustria => (70.0, 0.30),
                _ => (130.0, 1.0)
                };
            }

            double dailyFlowL = Math.Round(occupants * contribC, 1);

            // Período de detenção hidráulica T (dias) - Tabela 2 NBR 7229
            double detentionT = n17076 ? Nbr17076Parametros.PeriodoDetencaoTanque(dailyFlowL) : dailyFlowL switch
            {
                <= 1500.0 => 1.00,
                <= 3000.0 => 0.92,
                <= 4500.0 => 0.83,
                <= 6000.0 => 0.75,
                <= 7500.0 => 0.67,
                <= 9000.0 => 0.58,
                _ => 0.50
            };

            // Faixa de temperatura: com a temperatura informada, cada norma usa sua própria faixa
            // (NBR 7229: ≤10 / 10–20 / >20 °C; NBR 13969: <15 / 15–25 / >25 °C).
            ColdMonthTemperatureBand bandaK = input.ColdMonthTemperatureC is double tK
                ? (tK <= 10.0 ? ColdMonthTemperatureBand.MenorOuIgual10C : tK <= 20.0 ? ColdMonthTemperatureBand.Entre10e20C : ColdMonthTemperatureBand.MaiorQue20C)
                : input.TemperatureBand;

            // Taxa de acumulação de lodo digerido K (dias) - Tabela 3 NBR 7229
            int kFactor = bandaK switch
            {
                ColdMonthTemperatureBand.MenorOuIgual10C => cleaningYears switch { 1 => 94, 2 => 134, 3 => 174, 4 => 214, _ => 254 },
                ColdMonthTemperatureBand.Entre10e20C => cleaningYears switch { 1 => 65, 2 => 105, 3 => 145, 4 => 185, _ => 225 },
                _ => cleaningYears switch { 1 => 57, 2 => 97, 3 => 137, 4 => 177, _ => 217 }
            };

            // Volume útil do Tanque Séptico (Item 5.7 NBR 7229 — mínimo normativo 1.250 L)
            // NBR 17076 (Anexo A): mesma equação, + 1.000 L por tanque adicional; geometria calculada por tanque.
            double septicVolL = n17076
                ? Math.Round(Nbr17076Parametros.VolumeTanqueSeptico(occupants, contribC, detentionT, kFactor, freshSludgeLf, nTanques), 0)
                : Math.Max(1250.0, Math.Round(1000.0 + occupants * (contribC * detentionT + kFactor * freshSludgeLf), 0));
            double volumePorTanqueL = septicVolL / nTanques;
            double septicVolM3 = volumePorTanqueL / 1000.0;

            // Profundidade útil (NBR 7229 Tabela 4 = NBR 17076 Tabela A.3), pelo volume de cada tanque
            double minDepth = volumePorTanqueL <= 6000.0 ? 1.20 : (volumePorTanqueL <= 10000.0 ? 1.50 : 1.80);
            double maxDepth = volumePorTanqueL <= 6000.0 ? 2.20 : (volumePorTanqueL <= 10000.0 ? 2.50 : 2.80);

            double septicDiaM = Math.Max(1.10, Math.Round(Math.Sqrt((4.0 * septicVolM3) / (Math.PI * minDepth)), 2));
            double septicDepthM = Math.Round(septicVolM3 / (Math.PI * septicDiaM * septicDiaM * 0.25), 2);
            if (septicDepthM < minDepth) septicDepthM = minDepth;
            if (septicDepthM > maxDepth)
            {
                septicDepthM = maxDepth;
                septicDiaM = Math.Max(1.10, Math.Round(Math.Sqrt((4.0 * septicVolM3) / (Math.PI * septicDepthM)), 2));
            }

            // =========================================================================
            // 3. FILTRO ANAERÓBIO DE FLUXO ASCENDENTE (ABNT NBR 13969:1997 - Item 5.1)
            // =========================================================================
            // Vu = 1,6 · N · C · T, com T da TABELA 4 DA NBR 13969 (vazão × temperatura).
            // Auditoria C3: antes era usado o Td da NBR 7229 (só vazão), que subestima o filtro em clima frio.
            double filterT = TempoDetencaoFiltroAnaerobio(dailyFlowL, input.ColdMonthTemperatureC, input.TemperatureBand, alertsPre);
            // NBR 17076 (Anexo D): Vu = Iv·N·q·T, com Iv do meio suporte (1,6 na falta de dado); mesma tabela de T.
            double ivFiltro = n17076 ? Math.Clamp(input.IndiceVaziosIv, 1.0, 3.0) : 1.6;
            double filterVolL = Math.Max(1000.0, Math.Round(ivFiltro * occupants * contribC * filterT, 0));
            double filterVolM3 = filterVolL / 1000.0;

            // NBR 13969 4.1.1.1: altura do leito filtrante JÁ INCLUINDO o fundo falso ≤ 1,20 m (fundo falso ≤ 0,60 m);
            // altura total H = h + h1 (calha coletora) + h2 (sobressalente). h1 e h2 adotados.
            const double filterBedHeightM = 1.20;
            const double alturaCalhaColetoraM = 0.10;
            const double alturaSobressalenteM = 0.30;
            double filterTotalHeightM = filterBedHeightM + alturaCalhaColetoraM + alturaSobressalenteM;
            double filterDiaM = Math.Max(0.95, Math.Ceiling(Math.Sqrt((4.0 * filterVolM3) / (Math.PI * filterBedHeightM)) * 20.0) / 20.0);

            // =========================================================================
            // 4. SUMIDOURO / POÇO ABSORVENTE (ABNT NBR 13969:1997 - Item 5.2 / Anexo A)
            // =========================================================================
            double ci;
            if (input.PercolationRateMinPerMeter is double taxaPercolacao && taxaPercolacao > 0)
            {
                // NBR 13969, Anexo A, Tabela A.1: taxa de percolação (min/m) → taxa máxima de aplicação (m³/m².d)
                ci = TaxaAplicacaoPorPercolacao(taxaPercolacao, alertsPre) * 1000.0;
                if (taxaPercolacao < 500.0)
                    alertsPre.Add($"NBR 13969 5.3.2: taxa de percolação de {taxaPercolacao:F0} min/m (< 500 min/m, solo arenoso) — prever camada protetora ≥ 0,30 m de solo com K > 500 min/m envolvendo o sumidouro.");
            }
            else
            {
                ci = input.SoilProfile switch
                {
                    SoilPercolationProfile.AreiaGrossaPedregulho => 100.0,
                    SoilPercolationProfile.AreiaFinaSilteArenoso => 65.0,
                    SoilPercolationProfile.SilteArgiloso => 40.0,
                    SoilPercolationProfile.ArgilaArenosa => 25.0,
                    SoilPercolationProfile.ArgilaCompactaImpermeavel => 10.0,
                    _ => 40.0
                };
                alertsPre.Add("Coeficiente de infiltração ESTIMADO pelo tipo de solo. A NBR 13969 exige ensaio de percolação (Anexo A) para o dimensionamento definitivo.");
            }

            double reqInfiltrationArea = Math.Round(dailyFlowL / ci, 2);
            double sumDiaM = n17076
                ? Math.Clamp(input.PreferredSumidouroDiameterMeters, Nbr17076Parametros.DiametroInternoMinimoSumidouroM, 3.00)
                : Math.Clamp(input.PreferredSumidouroDiameterMeters, 1.10, 3.00);

            // Folga mínima de 1,50 m entre o FUNDO do sumidouro (incluindo a camada de brita)
            // e o nível máximo do lençol freático.
            //
            // CORREÇÃO (auditoria C2): o código anterior fazia Math.Max(2.0, lençol) — um lençol
            // a 1,20 m virava 2,00 m — e forçava profundidade útil mínima de 1,00 m com Clamp,
            // gerando sumidouros com o fundo DENTRO do aquífero. Agora a profundidade real é
            // respeitada e, se não houver altura útil suficiente, o sumidouro é declarado inviável.
            double waterTableDepth = input.WaterTableDepthMeters;
            double inletDepth = Math.Clamp(input.InletDepthMeters, 0.30, 1.50);
            // Arredondado ao milímetro: evita que 3,40 − 1,50 − 0,60 − 0,30 = 0,9999… reprove um caso no limite exato.
            double alturaDisponivel = Math.Round(waterTableDepth - FolgaMinimaLencolMetros - inletDepth - CamadaBritaFundoMetros, 3);
            double maxPermittedUsefulDepth = Math.Min(ProfundidadeUtilMaximaSumidouroMetros, alturaDisponivel);
            bool sumidouroViavel = maxPermittedUsefulDepth >= ProfundidadeUtilMinimaSumidouroMetros;

            int sumUnits = 0;
            double sumUsefulDepthM = 0.0;

            if (n17076)
            {
                // NBR 17076 (Anexo K): A = Q / Tx; área = lateral + fundo pelo diâmetro EXTERNO; fundo do poço
                // (entrada + altura útil + brita) a no máximo 3,50 m e a ≥ 1,50 m do nível máximo do aquífero.
                // INTERPRETAÇÃO: a profundidade máxima de 3,50 m é aplicada ao fundo do poço, a favor da segurança.
                double profundidadeFundoMax = Math.Min(Nbr17076Parametros.ProfundidadeMaximaSumidouroM,
                                                       waterTableDepth - Nbr17076Parametros.FolgaMinimaAquiferoM);
                maxPermittedUsefulDepth = Math.Floor(Math.Round(profundidadeFundoMax - inletDepth - CamadaBritaFundoMetros, 3) * 100.0) / 100.0;
                alturaDisponivel = maxPermittedUsefulDepth;
                sumidouroViavel = maxPermittedUsefulDepth >= ProfundidadeUtilMinimaSumidouroMetros;

                if (sumidouroViavel)
                {
                    double dExt = sumDiaM + 2.0 * Math.Max(0.0, input.EspessuraParedeSumidouroM);
                    double fundoExt = Math.PI * dExt * dExt / 4.0;
                    double perimExt = Math.PI * dExt;

                    // Alternância obrigatória: 2 bancos de 100% ou 3 bancos de 50% da área necessária
                    int bancos = input.Alternancia == ConfiguracaoAlternancia.TresUnidadesDe50Porcento ? 3 : 2;
                    double areaPorBanco = input.Alternancia == ConfiguracaoAlternancia.TresUnidadesDe50Porcento
                        ? reqInfiltrationArea * 0.5
                        : reqInfiltrationArea;

                    double areaMaxUnidade = fundoExt + perimExt * maxPermittedUsefulDepth;
                    int unidadesPorBanco = Math.Max(1, (int)Math.Ceiling(areaPorBanco / areaMaxUnidade));
                    double areaUnidade = areaPorBanco / unidadesPorBanco;
                    sumUsefulDepthM = Math.Max(ProfundidadeUtilMinimaSumidouroMetros, Math.Ceiling((areaUnidade - fundoExt) / perimExt * 100.0) / 100.0);
                    sumUsefulDepthM = Math.Min(sumUsefulDepthM, maxPermittedUsefulDepth);
                    sumUnits = bancos * unidadesPorBanco;

                    alertsPre.Add($"NBR 17076 (Anexo K): alternância obrigatória — {bancos} conjunto(s) de {(bancos == 3 ? "50" : "100")}% da área " +
                                  $"({unidadesPorBanco} sumidouro(s) por conjunto, área por conjunto {areaPorBanco.ToString("F2", PtBr)} m²), alternados em no máximo " +
                                  $"{Nbr17076Parametros.AlternanciaMaximaMeses} meses, com caixa distribuidora de vazão.");
                    alertsPre.Add($"NBR 17076 (Anexo K): área de infiltração calculada pelo diâmetro EXTERNO ({dExt.ToString("F2", PtBr)} m). Distância entre faces de sumidouros ≥ " +
                                  $"{Nbr17076Parametros.FatorEspacamentoEntreSumidouros.ToString("F0", PtBr)} × Ø = {(Nbr17076Parametros.FatorEspacamentoEntreSumidouros * dExt).ToString("F2", PtBr)} m.");
                }
            }
            else
            {
                double bottomArea = Math.PI * sumDiaM * sumDiaM * 0.25;
                double perimeter = Math.PI * sumDiaM;

                if (sumidouroViavel)
                {
                    // Profundidade necessária para 1 unidade; se exceder o limite, subdivide em N unidades
                    double singleUnitNeededDepth = Math.Max(ProfundidadeUtilMinimaSumidouroMetros, (reqInfiltrationArea - bottomArea) / perimeter);
                    sumUnits = 1;
                    sumUsefulDepthM = Math.Ceiling(singleUnitNeededDepth * 100.0) / 100.0;

                    if (sumUsefulDepthM > maxPermittedUsefulDepth)
                    {
                        // Adota a profundidade máxima arredondada para baixo (cm) ANTES de contar as unidades,
                        // para que a área total de infiltração nunca fique abaixo da exigida.
                        maxPermittedUsefulDepth = Math.Floor(maxPermittedUsefulDepth * 100.0) / 100.0;
                        double maxAreaPerUnit = bottomArea + perimeter * maxPermittedUsefulDepth;
                        sumUnits = Math.Max(2, (int)Math.Ceiling(reqInfiltrationArea / maxAreaPerUnit));
                        double areaPerUnit = reqInfiltrationArea / sumUnits;
                        sumUsefulDepthM = Math.Max(ProfundidadeUtilMinimaSumidouroMetros, Math.Ceiling((areaPerUnit - bottomArea) / perimeter * 100.0) / 100.0);
                        sumUsefulDepthM = Math.Min(sumUsefulDepthM, maxPermittedUsefulDepth);
                    }
                }
            }

            // =========================================================================
            // 5. ALERTAS NORMATIVOS (NBR 8160 / NBR 7229 / NBR 13969)
            // =========================================================================
            var alerts = new List<string>(alertsPre);
            if (n17076)
            {
                alerts.Insert(0, "Dimensionamento pela ABNT NBR 17076:2024. Parâmetros cadastrados a partir de fontes técnicas que reproduzem a norma: " +
                                 "confira com o texto oficial antes de submeter o projeto.");
                alerts.Add($"NBR 17076 (escopo): vazão de {dailyFlowL.ToString("N0", PtBr)} L/dia ≤ {Nbr17076Parametros.VazaoMaximaEscopoLitrosDia.ToString("N0", PtBr)} L/dia; verificar também carga orgânica ≤ {Nbr17076Parametros.CargaOrganicaMaximaKgDboDia.ToString("F2", PtBr)} kg DBO/dia.");
                alerts.Add("NBR 17076: o tanque séptico deve ser seguido de tratamento complementar antes da disposição final (filtro anaeróbio dimensionado acima).");
                alerts.Add($"NBR 17076 (Anexo A): tampa de inspeção Ø ≥ {Nbr17076Parametros.DiametroMinimoInspecaoM.ToString("F2", PtBr)} m sobre a entrada, tubos-guia para remoção de lodo e desnível de {(Nbr17076Parametros.DesnivelEntradaSaidaTanqueM * 100).ToString("F0", PtBr)} cm entre entrada e saída.");
                if (nTanques > 1)
                    alerts.Add($"NBR 17076 (Anexo A): {nTanques} tanques sépticos — acrescidos {(Nbr17076Parametros.AcrescimoPorTanqueAdicionalLitros * (nTanques - 1)).ToString("N0", PtBr)} L ({Nbr17076Parametros.AcrescimoPorTanqueAdicionalLitros.ToString("N0", PtBr)} L por tanque adicional); {volumePorTanqueL.ToString("N0", PtBr)} L por tanque.");
                alerts.Add($"NBR 17076 (Anexo K): afastamentos do sumidouro — {Nbr17076Parametros.AfastamentoMurosDivisasM.ToString("F2", PtBr)} m de muros e divisas, {Nbr17076Parametros.AfastamentoEdificacoesFundacoesM.ToString("F2", PtBr)} m de edificações e fundações, {Nbr17076Parametros.AfastamentoTaludesM.ToString("F2", PtBr)} m de taludes.");
            }
            else
            {
                alerts.Insert(0, "A ABNT NBR 17076:2024 substituiu a NBR 7229:1993 e a NBR 13969:1997. Este dimensionamento segue as normas " +
                                 "anteriores: confirme se o órgão licenciador ainda as aceita.");
            }
            if (input.SoilProfile == SoilPercolationProfile.ArgilaCompactaImpermeavel && input.PercolationRateMinPerMeter is null)
                alerts.Add("NBR 13969: Solo de argila compacta/impermeável (Ci ≤ 10 L/m².dia) — substituir sumidouro por Vala de Filtração + Cloração e lançamento em galeria pluvial.");
            if (!sumidouroViavel)
            {
                alerts.Add($"SUMIDOURO INVIÁVEL: lençol freático a {waterTableDepth:F2} m deixa apenas {Math.Max(0.0, alturaDisponivel):F2} m de altura útil " +
                           $"(mínimo {ProfundidadeUtilMinimaSumidouroMetros:F2} m) após a folga obrigatória de {FolgaMinimaLencolMetros:F2} m, a entrada a {inletDepth:F2} m " +
                           $"e {CamadaBritaFundoMetros:F2} m de brita. Adotar outra disposição final prevista em norma (ex.: vala de infiltração rasa, " +
                           "filtro de areia, wetland) ou outro destino licenciado. NÃO executar sumidouro neste local.");
            }
            else if (sumUsefulDepthM >= maxPermittedUsefulDepth - 0.005)
            {
                alerts.Add($"Lençol freático a {waterTableDepth:F2} m: profundidade útil do sumidouro limitada a {sumUsefulDepthM:F2} m " +
                           $"para manter folga mínima de {FolgaMinimaLencolMetros:F2} m entre o fundo e o nível máximo do aquífero.");
            }
            if (sumUnits > 1 && !n17076)
                alerts.Add($"NBR 13969 5.3.1.5 / 5.3.1.7: distância mínima de 1,50 m entre as PAREDES dos {sumUnits} sumidouros (eixos a ≥ {sumDiaM + 1.50:F2} m) e distribuição por caixa distribuidora de vazão.");
            if (septicDiaM > 2.0 * septicDepthM)
                alerts.Add("NBR 7229: Relação Diâmetro / Profundidade útil próxima do limite de 2,0 — verificar estabilidade da laje de cobertura.");
            alerts.Add("NBR 8160: Não lançar águas pluviais nem esgoto primário (bacias sanitárias) na Caixa de Gordura.");
            if (!n17076)
                alerts.Add("NBR 7229 / 13969: Manter afastamento horizontal mínimo de 1,50 m de divisas/fundações e 15,0 m de poços freáticos de captação de água.");

            string memorial = BuildMemorialText(
                input, occupants, sinks, cleaningYears,
                gtCode, gtDesc, gtVolumeL, gtOutletDn,
                contribC, freshSludgeLf, dailyFlowL, detentionT, kFactor,
                septicVolL, septicDiaM, septicDepthM,
                filterVolL, filterDiaM, filterBedHeightM, filterTotalHeightM, filterT,
                ci, reqInfiltrationArea, sumUnits, sumDiaM, sumUsefulDepthM, alerts, sumidouroViavel,
                input.Norma, tipologiaUsada, ivFiltro, nTanques);

            return new SewageTreatmentResult(
                gtCode,
                gtDesc,
                gtVolumeL,
                gtOutletDn,
                dailyFlowL,
                detentionT,
                kFactor,
                septicVolL,
                septicDiaM,
                septicDepthM,
                filterVolL,
                filterDiaM,
                filterTotalHeightM,
                ci,
                reqInfiltrationArea,
                sumUnits,
                sumDiaM,
                sumUsefulDepthM,
                alerts,
                memorial,
                sumidouroViavel,
                input.Norma,
                nTanques);
        }

        /// <summary>
        /// Tempo de detenção hidráulica do filtro anaeróbio — ABNT NBR 13969:1997, Tabela 4.
        /// Colunas: temperatura média do mês mais frio abaixo de 15 °C, entre 15 e 25 °C, acima de 25 °C.
        /// Sem temperatura informada, usa a coluna mais desfavorável compatível com a faixa da NBR 7229.
        /// </summary>
        public static double TempoDetencaoFiltroAnaerobio(double vazaoLitrosDia, double? temperaturaC, ColdMonthTemperatureBand faixa, List<string>? alertas = null)
        {
            (double Ate, double Frio, double Medio, double Quente)[] tabela =
            {
                (1500, 1.17, 1.00, 0.92),
                (3000, 1.08, 0.92, 0.83),
                (4500, 1.00, 0.83, 0.75),
                (6000, 0.92, 0.75, 0.67),
                (7500, 0.83, 0.67, 0.58),
                (9000, 0.75, 0.58, 0.50),
                (double.MaxValue, 0.75, 0.50, 0.50)
            };
            var linha = tabela.First(r => vazaoLitrosDia <= r.Ate);

            if (temperaturaC is double t)
                return t < 15.0 ? linha.Frio : t <= 25.0 ? linha.Medio : linha.Quente;

            switch (faixa)
            {
                case ColdMonthTemperatureBand.MenorOuIgual10C:
                    return linha.Frio;
                case ColdMonthTemperatureBand.Entre10e20C:
                    alertas?.Add("NBR 13969: a faixa 10–20 °C abrange duas colunas da Tabela 4 do filtro (abaixo de 15 °C e 15–25 °C); adotada a mais desfavorável. Informe a temperatura do mês mais frio para precisão.");
                    return linha.Frio;
                default:
                    alertas?.Add("NBR 13969: a faixa > 20 °C abrange duas colunas da Tabela 4 do filtro (15–25 °C e acima de 25 °C); adotada a mais desfavorável. Informe a temperatura do mês mais frio para precisão.");
                    return linha.Medio;
            }
        }

        /// <summary>
        /// Taxa máxima de aplicação diária (m³/m².d) a partir da taxa de percolação (min/m) —
        /// ABNT NBR 13969:1997, Anexo A, Tabela A.1, com interpolação linear entre os pontos tabelados.
        /// </summary>
        public static double TaxaAplicacaoPorPercolacao(double taxaPercolacaoMinPorMetro, List<string>? alertas = null)
        {
            (double Percolacao, double Aplicacao)[] t =
            {
                (40, 0.20), (80, 0.14), (120, 0.12), (160, 0.10), (200, 0.09),
                (400, 0.065), (600, 0.053), (1200, 0.037), (1400, 0.032), (2400, 0.024)
            };
            if (taxaPercolacaoMinPorMetro <= t[0].Percolacao) return t[0].Aplicacao;
            if (taxaPercolacaoMinPorMetro >= t[^1].Percolacao)
            {
                if (taxaPercolacaoMinPorMetro > t[^1].Percolacao)
                    alertas?.Add($"Taxa de percolação de {taxaPercolacaoMinPorMetro:F0} min/m acima do limite da Tabela A.1 (2.400 min/m): solo de infiltração muito lenta — avaliar canteiro de evapotranspiração ou outra solução.");
                return t[^1].Aplicacao;
            }
            for (int i = 1; i < t.Length; i++)
            {
                if (taxaPercolacaoMinPorMetro <= t[i].Percolacao)
                {
                    double f = (taxaPercolacaoMinPorMetro - t[i - 1].Percolacao) / (t[i].Percolacao - t[i - 1].Percolacao);
                    return t[i - 1].Aplicacao + f * (t[i].Aplicacao - t[i - 1].Aplicacao);
                }
            }
            return t[^1].Aplicacao;
        }

        private static string BuildMemorialText(
            SewageTreatmentInput input,
            int occupants,
            int sinks,
            int cleaningYears,
            string gtCode,
            string gtDesc,
            double gtVol,
            int gtDn,
            double contribC,
            double lf,
            double qDaily,
            double detT,
            int kFactor,
            double septicVol,
            double septicDia,
            double septicDepth,
            double filterVol,
            double filterDia,
            double filterBedH,
            double filterTotH,
            double filterT,
            double ci,
            double areaInf,
            int sumUnits,
            double sumDia,
            double sumDepth,
            List<string> alerts,
            bool sumidouroViavel,
            NormaTratamentoIndividual norma,
            string tipologia,
            double iv,
            int nTanques)
        {
            bool n17076 = norma == NormaTratamentoIndividual.Nbr17076de2024;
            string nTanque = n17076 ? "ABNT NBR 17076:2024 — Anexo A" : "ABNT NBR 7229";
            string nFiltro = n17076 ? "ABNT NBR 17076:2024 — Anexo D" : "ABNT NBR 13969";
            string nSolo = n17076 ? "ABNT NBR 17076:2024 — Anexos K e N" : "ABNT NBR 13969";
            var pt = new CultureInfo("pt-BR");
            var sb = new StringBuilder();
            sb.AppendLine("MEMORIAL DE TRATAMENTO INDIVIDUAL DE ESGOTO E CAIXA DE GORDURA");
            sb.AppendLine(n17076
                ? "Normas Técnicas: ABNT NBR 8160:1999 (caixa de gordura) e ABNT NBR 17076:2024 (tratamento e disposição final)"
                : "Normas Técnicas: ABNT NBR 8160:1999, ABNT NBR 7229:1993 e ABNT NBR 13969:1997 (substituídas pela NBR 17076:2024 — ver alertas)");
            sb.AppendLine(new string('=', 68));
            sb.AppendLine($"• Tipologia / População   : {tipologia} ({occupants} contribuintes)");
            sb.AppendLine($"• Contribuição Esgoto (C) : {contribC:F0} L/pessoa.dia  |  Lodo Fresco (Lf): {lf:F2} L/pessoa.dia");
            sb.AppendLine($"• Vazão Diária Total (Q)  : {qDaily.ToString("N0", pt)} L/dia  ({(qDaily / 1000.0).ToString("N2", pt)} m³/dia)");
            sb.AppendLine();
            sb.AppendLine("1. CAIXA DE GORDURA (ABNT NBR 8160 — TABELA 8)");
            sb.AppendLine($"   - Pias de Cozinha Atendidas : {sinks} unidade(s)");
            sb.AppendLine($"   - Modelo Normativo          : {gtCode}");
            sb.AppendLine($"   - Especificação Construtiva : {gtDesc}");
            sb.AppendLine($"   - Volume Retenção / Saída   : {gtVol:F0} Litros  |  Tubulação de Saída DN {gtDn} mm");
            sb.AppendLine();
            sb.AppendLine($"2. TANQUE SÉPTICO / FOSSA SÉPTICA ({nTanque})");
            sb.AppendLine($"   - Período Detenção (T)      : {detT:F2} dia ({detT * 24.0:F0} horas)");
            sb.AppendLine($"   - Taxa Acúmulo Lodo (K)     : {kFactor} dias (Limpeza a cada {cleaningYears} ano(s))");
            sb.AppendLine($"   - Volume Útil Calculado     : {septicVol.ToString("N0", pt)} Litros  ({(septicVol / 1000.0).ToString("N2", pt)} m³)");
            if (nTanques > 1)
                sb.AppendLine($"   - Tanques                   : {nTanques} × {(septicVol / nTanques).ToString("N0", pt)} L (inclui +1.000 L por tanque adicional)");
            sb.AppendLine($"   - Dimensões (Cilíndrico)    : Ø interno = {septicDia:F2} m  |  Profundidade útil = {septicDepth:F2} m{(nTanques > 1 ? " (cada tanque)" : "")}");
            sb.AppendLine();
            sb.AppendLine($"3. FILTRO ANAERÓBIO DE FLUXO ASCENDENTE ({nFiltro})");
            sb.AppendLine($"   - Tempo de Detenção (T)     : {filterT:F2} dia ({(n17076 ? "NBR 17076, Anexo D" : "NBR 13969, Tabela 4")})");
            sb.AppendLine($"   - Volume Útil ({(n17076 ? $"Iv·N·q·T, Iv = {iv:F2}" : "1,6·N·C·T")}) : {filterVol.ToString("N0", pt)} Litros  ({(filterVol / 1000.0).ToString("N2", pt)} m³)");
            sb.AppendLine($"   - Dimensões Construtivas    : Ø interno = {filterDia:F2} m  |  H_leito (brita 4/5, incl. fundo falso) = {filterBedH:F2} m  |  H_total = {filterTotH:F2} m");
            sb.AppendLine();
            sb.AppendLine($"4. SUMIDOURO / DISPOSIÇÃO FINAL NO SOLO ({nSolo})");
            sb.AppendLine($"   - Perfil / Coef. Infiltr.   : {input.SoilProfile} (Ci = {ci:F0} L/m².dia)");
            sb.AppendLine($"   - Área de Infiltração Req.  : {areaInf.ToString("N2", pt)} m²");
            if (sumidouroViavel)
                sb.AppendLine($"   - Dimensionamento Final     : {sumUnits} unidade(s) × Ø {sumDia:F2} m × Profundidade útil {sumDepth:F2} m (+ 0,30 m brita fundo)");
            else
                sb.AppendLine($"   - Dimensionamento Final     : SUMIDOURO INVIÁVEL (lençol freático raso a {input.WaterTableDepthMeters:F2} m) — ver alertas");
            sb.AppendLine();
            sb.AppendLine("5. RECOMENDAÇÕES EXECUTIVAS E AMBIENTAIS");
            foreach (var a in alerts)
                sb.AppendLine($"   * {a}");

            return sb.ToString();
        }
    }
}
