using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Rainwater
{
    public enum RainwaterReturnPeriod
    {
        OneYear = 1,          // Áreas pavimentadas onde empoçamentos possam ser tolerados (NBR 10844, 5.1.2)
        FiveYears = 5,        // Coberturas e/ou terraços
        TwentyFiveYears = 25  // Coberturas e áreas onde empoçamento ou extravasamento não possa ser tolerado
    }

    /// <summary>
    /// Posto pluviométrico da Tabela 5 da ABNT NBR 10844:1989 (chuvas intensas, duração de 5 min).
    ///
    /// Auditoria C1: a versão anterior tinha valores que não conferiam com a norma (ex.: Curitiba
    /// 146 mm/h contra 204 mm/h para TR = 5 anos; Belo Horizonte 162 contra 227; Teresina 162 contra 240)
    /// e convertia TR = 1 e 25 anos por fatores fixos (0,72 e 1,32) inventados. Agora as três colunas
    /// vêm da tabela; quando o posto não tem a coluna (traço na norma), o valor é nulo e a interface
    /// exige que o projetista informe a intensidade local.
    /// </summary>
    public class RainwaterRegion
    {
        public string City { get; init; } = "";
        public string State { get; init; } = "";

        /// <summary>Intensidade para TR = 1 ano (mm/h).</summary>
        public double? Intensity1YearMmPerHour { get; init; }

        /// <summary>Intensidade para TR = 5 anos (mm/h). Mantido com o nome original por compatibilidade.</summary>
        public double Intensity5YearsMmPerHour { get; init; }

        /// <summary>Intensidade para TR = 25 anos (mm/h); nula quando a norma não fornece o valor.</summary>
        public double? Intensity25YearsMmPerHour { get; init; }

        /// <summary>
        /// Período de retorno efetivamente observado para a coluna "5 anos", quando diferente de 5
        /// (valores entre parênteses na Tabela 5 — nota b).
        /// </summary>
        public int? ObservedPeriodFor5YearColumn { get; init; }

        /// <summary>Idem para a coluna "25 anos".</summary>
        public int? ObservedPeriodFor25YearColumn { get; init; }

        public bool IsCustom { get; init; }

        public string Source { get; init; } = "ABNT NBR 10844:1989 — Tabela 5 (duração de 5 min)";

        public string DisplayName => IsCustom
            ? $"{City} (Digitar índice manual)"
            : $"{City} - {State} ({Intensity5YearsMmPerHour:F0} mm/h)";

        /// <summary>
        /// Intensidade da tabela para o período de retorno pedido; nula se a norma não tiver o dado
        /// para este posto (o projetista deve então obter a intensidade local, item 5.1.1).
        /// </summary>
        public double? ObterIntensidade(RainwaterReturnPeriod periodo) => periodo switch
        {
            RainwaterReturnPeriod.OneYear => Intensity1YearMmPerHour,
            RainwaterReturnPeriod.TwentyFiveYears => Intensity25YearsMmPerHour,
            _ => Intensity5YearsMmPerHour
        };

        /// <summary>Período realmente observado para a coluna usada (para registrar no memorial).</summary>
        public int PeriodoObservado(RainwaterReturnPeriod periodo) => periodo switch
        {
            RainwaterReturnPeriod.FiveYears => ObservedPeriodFor5YearColumn ?? 5,
            RainwaterReturnPeriod.TwentyFiveYears => ObservedPeriodFor25YearColumn ?? 25,
            _ => 1
        };
    }

    public static class RainwaterRegionCatalog
    {
        /// <summary>Intensidade admitida pela NBR 10844 (5.1.4) para construções de até 100 m² de projeção horizontal.</summary>
        public const double IntensidadeSimplificadaAte100m2 = 150.0;

        private static RainwaterRegion R(string cidade, string uf, double i1, double i5, double? i25, int? periodo5, int? periodo25) => new()
        {
            City = cidade,
            State = uf,
            Intensity1YearMmPerHour = i1,
            Intensity5YearsMmPerHour = i5,
            Intensity25YearsMmPerHour = i25,
            ObservedPeriodFor5YearColumn = periodo5,
            ObservedPeriodFor25YearColumn = periodo25
        };

        public static List<RainwaterRegion> GetRegions()
        {
            var lista = new List<RainwaterRegion>
            {
                new RainwaterRegion
                {
                    City = "Personalizado / Outra Cidade",
                    State = "BR",
                    Intensity5YearsMmPerHour = IntensidadeSimplificadaAte100m2,
                    IsCustom = true,
                    Source = "Informado pelo projetista (posto próximo com clima semelhante, IDF local ou 150 mm/h até 100 m² — NBR 10844, 5.1.4)"
                }
            };
            lista.AddRange(TabelaNbr10844.OrderBy(r => r.City, StringComparer.Create(new System.Globalization.CultureInfo("pt-BR"), true)));
            return lista;
        }

        /// <summary>
        /// OBSOLETO: convertia TR por fatores fixos sem base normativa. Use
        /// <see cref="RainwaterRegion.ObterIntensidade(RainwaterReturnPeriod)"/>.
        /// Mantido apenas para compatibilidade binária; para TR ≠ 5 anos procura o posto pela intensidade de 5 anos.
        /// </summary>
        [Obsolete("Use RainwaterRegion.ObterIntensidade(periodo): os valores vêm das três colunas da Tabela 5 da NBR 10844.")]
        public static double AdjustIntensityForReturnPeriod(double intensity5Years, RainwaterReturnPeriod period)
        {
            if (period == RainwaterReturnPeriod.FiveYears) return intensity5Years;
            var posto = TabelaNbr10844.FirstOrDefault(r => Math.Abs(r.Intensity5YearsMmPerHour - intensity5Years) < 0.01);
            return posto?.ObterIntensidade(period)
                   ?? throw new InvalidOperationException("Sem dado tabelado para este período de retorno: informe a intensidade local.");
        }

        // ABNT NBR 10844:1989, Tabela 5 — Chuvas intensas no Brasil (duração 5 min), mm/h.
        // Colunas: TR 1 ano, TR 5 anos, TR 25 anos (null = traço na norma),
        // período observado da coluna 5 anos e da coluna 25 anos quando entre parênteses (nota b).
        // Para locais não listados, a norma manda correlacionar com o posto mais próximo de clima semelhante (nota a).
        private static readonly RainwaterRegion[] TabelaNbr10844 =
        {
                R("Alegrete", "RS", 174, 238, 313, null, 17),
                R("Alto Itatiaia", "RJ", 124, 164, 240, null, null),
                R("Alto Tapajós", "PA", 168, 229, 267, null, 21),
                R("Alto Teresópolis", "RJ", 114, 137, null, 3, null),
                R("Aracaju", "SE", 116, 122, 126, null, null),
                R("Avaré", "SP", 115, 144, 170, null, null),
                R("Bagé", "RS", 126, 204, 234, null, 10),
                R("Barbacena", "MG", 156, 222, 265, null, 12),
                R("Barra do Corda", "MA", 120, 128, 152, null, 20),
                R("Bauru", "SP", 110, 120, 148, null, 9),
                R("Belém", "PA", 138, 157, 185, null, 20),
                R("Belo Horizonte", "MG", 132, 227, 230, null, 12),
                R("Blumenau", "SC", 120, 125, 152, null, 15),
                R("Bonsucesso", "MG", 143, 196, null, null, null),
                R("Cabo Frio", "RJ", 113, 146, 218, null, null),
                R("Campos", "RJ", 132, 206, 240, null, null),
                R("Campos do Jordão", "SP", 122, 144, 164, null, 9),
                R("Catalão", "GO", 132, 174, 198, null, 22),
                R("Caxambu", "MG", 106, 137, null, 3, null),
                R("Caxias do Sul", "RS", 120, 127, 218, null, null),
                R("Corumbá", "MT", 120, 131, 161, null, 9),
                R("Cruz Alta", "RS", 204, 246, 347, null, 14),
                R("Cuiabá", "MT", 144, 190, 230, null, 12),
                R("Curitiba", "PR", 132, 204, 228, null, null),
                R("Encruzilhada", "RS", 106, 126, 158, null, 17),
                R("Fernando de Noronha", "FN", 110, 120, 140, null, 6),
                R("Florianópolis", "SC", 114, 120, 144, null, null),
                R("Formosa", "GO", 136, 176, 217, null, 20),
                R("Fortaleza", "CE", 120, 156, 180, null, 21),
                R("Goiânia", "GO", 120, 178, 192, null, 17),
                R("Guaramiranga", "CE", 114, 126, 152, null, 19),
                R("Iraí", "RS", 120, 198, 228, null, 16),
                R("Jacarezinho", "PR", 115, 122, 146, null, 11),
                R("João Pessoa", "PB", 115, 140, 163, null, 23),
                R("Juaretê", "AM", 192, 240, 288, null, 10),
                R("km 47 - Rodovia Presidente Dutra", "RJ", 122, 164, 174, null, 14),
                R("Lins", "SP", 96, 122, 137, null, 13),
                R("Maceió", "AL", 102, 122, 174, null, null),
                R("Manaus", "AM", 138, 180, 198, null, null),
                R("Natal", "RN", 113, 120, 143, null, 19),
                R("Nazaré", "PE", 118, 134, 155, null, 19),
                R("Niterói", "RJ", 130, 183, 250, null, null),
                R("Nova Friburgo", "RJ", 120, 124, 156, null, null),
                R("Olinda", "PE", 115, 167, 173, null, 20),
                R("Ouro Preto", "MG", 120, 211, null, null, null),
                R("Paracatu", "MG", 122, 233, null, null, null),
                R("Paranaguá", "PR", 127, 186, 191, null, 23),
                R("Paratins", "AM", 130, 200, 205, null, 13),
                R("Passa Quatro", "MG", 118, 180, 192, null, 10),
                R("Passo Fundo", "RS", 110, 125, 180, null, null),
                R("Petrópolis", "RJ", 120, 126, 156, null, null),
                R("Pinheiral", "RJ", 142, 214, 244, null, null),
                R("Piracicaba", "SP", 119, 122, 151, null, 10),
                R("Ponta Grossa", "PR", 120, 126, 148, null, null),
                R("Porto Alegre", "RS", 118, 146, 167, null, 21),
                R("Porto Velho", "RO", 130, 167, 184, null, 10),
                R("Quixeramobim", "CE", 115, 121, 126, null, null),
                R("Resende", "RJ", 130, 203, 264, null, null),
                R("Rio Branco", "AC", 126, 139, null, 2, null),
                R("Rio de Janeiro (Bangu)", "RJ", 122, 156, 174, null, 20),
                R("Rio de Janeiro (Ipanema)", "RJ", 119, 125, 160, null, 15),
                R("Rio de Janeiro (Jacarepaguá)", "RJ", 120, 142, 152, null, 6),
                R("Rio de Janeiro (Jardim Botânico)", "RJ", 122, 167, 227, null, null),
                R("Rio de Janeiro (Praça XV)", "RJ", 120, 174, 204, null, 14),
                R("Rio de Janeiro (Praça Saenz Peña)", "RJ", 125, 139, 167, null, 18),
                R("Rio de Janeiro (Santa Cruz)", "RJ", 121, 132, 172, null, 20),
                R("Rio Grande", "RS", 121, 204, 222, null, 20),
                R("Salvador", "BA", 108, 122, 145, null, 24),
                R("Santa Maria", "RS", 114, 122, 145, null, 16),
                R("Santa Maria Madalena", "RJ", 120, 126, 152, null, 7),
                R("Santa Vitória do Palmar", "RS", 120, 126, 152, null, 18),
                R("Santos", "SP", 136, 198, 240, null, null),
                R("Santos-Itapema", "SP", 120, 174, 204, null, 21),
                R("São Carlos", "SP", 120, 178, 161, null, 10),
                R("São Francisco do Sul", "SC", 118, 132, 167, null, 18),
                R("São Gonçalo", "PB", 120, 124, 152, null, 15),
                R("São Luiz", "MA", 120, 126, 152, null, 21),
                R("São Luiz Gonzaga", "RS", 158, 209, 253, null, 21),
                R("São Paulo (Congonhas)", "SP", 122, 132, null, null, null),
                R("São Paulo (Mirante Santana)", "SP", 122, 172, 191, null, 7),
                R("São Simão", "SP", 116, 148, 175, null, null),
                R("Sena Madureira", "AC", 120, 160, 170, null, 7),
                R("Sete Lagoas", "MG", 122, 182, 281, null, 19),
                R("Soure", "PA", 149, 162, 212, null, 18),
                R("Taperinha", "PA", 149, 202, 241, null, null),
                R("Taubaté", "SP", 122, 172, 208, null, 6),
                R("Teófilo Otoni", "MG", 108, 121, 154, null, 6),
                R("Teresina", "PI", 154, 240, 262, null, 23),
                R("Teresópolis", "RJ", 115, 149, 176, null, null),
                R("Tupi", "SP", 122, 154, null, null, null),
                R("Turiaçu", "MG", 126, 162, 230, null, null),
                R("Uaupés", "AM", 144, 204, 230, null, 17),
                R("Ubatuba", "SP", 122, 149, 184, null, 7),
                R("Uruguaiana", "RS", 120, 142, 161, null, 17),
                R("Vassouras", "RJ", 125, 179, 222, null, null),
                R("Viamão", "RS", 114, 126, 152, null, 15),
                R("Vitória", "ES", 102, 156, 210, null, null),
                R("Volta Redonda", "RJ", 156, 216, 265, null, 13),
        };
    }
}
