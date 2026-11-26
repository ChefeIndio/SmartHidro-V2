using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Sewer
{
    /// <summary>
    /// Lançada quando a carga excede o último valor tabelado da norma. Substitui o comportamento
    /// anterior de devolver silenciosamente o "maior DN" (ex.: DN 200 para qualquer UHC).
    /// </summary>
    public sealed class NormativeLimitException : InvalidOperationException
    {
        public NormativeLimitException(string message) : base(message) { }
    }

    public sealed record AparelhoNbr8160(string Nome, double Uhc, int DnMinimoRamalDescarga, string Observacao = "");

    /// <summary>
    /// Fonte ÚNICA das tabelas do método das UHC da ABNT NBR 8160:1999.
    ///
    /// Auditoria C10: existiam quatro implementações divergentes (SewerCalculator,
    /// RevitSewer3DProcessor, SanitarySewerRoutingEngine e RevitAutoRouter), com limites que não
    /// constavam da norma (ex.: "≤ 620 UHC → DN 150", "21 UHC → DN 150", tubo de queda misturando
    /// colunas) e mictório com válvula como 3 UHC/DN 50 (a norma dá 6 UHC/DN 75).
    /// Todos os valores abaixo foram conferidos com o texto da NBR 8160:1999.
    /// </summary>
    public static class Nbr8160Tabelas
    {
        // ----------------------------------------------------------------------------------
        // Tabela 3 — UHC dos aparelhos e DN mínimo do ramal de descarga
        // ----------------------------------------------------------------------------------
        public static readonly IReadOnlyList<AparelhoNbr8160> Tabela3 = new List<AparelhoNbr8160>
        {
            new("Bacia sanitária", 6, 100),
            new("Banheira de residência", 2, 40),
            new("Bebedouro", 0.5, 40),
            new("Bidê", 1, 40),
            new("Chuveiro de residência", 2, 40),
            new("Chuveiro coletivo", 4, 40),
            new("Lavatório de residência", 1, 40),
            new("Lavatório de uso geral", 2, 40),
            new("Mictório com válvula de descarga", 6, 75),
            new("Mictório com caixa de descarga", 5, 50),
            new("Mictório com descarga automática", 2, 40),
            new("Mictório de calha (por metro)", 2, 50, "Considerar como ramal de esgoto (Tabela 5)"),
            new("Pia de cozinha residencial", 3, 50),
            new("Pia de cozinha industrial — preparação", 3, 50),
            new("Pia de cozinha industrial — lavagem de panelas", 4, 50),
            new("Tanque de lavar roupas", 3, 40),
            new("Máquina de lavar louças", 2, 50, "Considerar recomendações do fabricante"),
            new("Máquina de lavar roupas", 3, 50, "Considerar recomendações do fabricante")
        }.AsReadOnly();

        public static AparelhoNbr8160 ObterAparelho(string nomeExato)
            => Tabela3.First(a => a.Nome == nomeExato);

        /// <summary>
        /// Identifica o aparelho da Tabela 3 a partir do nome da família/tipo, por PALAVRAS inteiras.
        /// Retorna null quando não reconhece (o chamador decide; antes, nomes desconhecidos viravam
        /// lavatório silenciosamente e "hidro"/"tub" capturavam hidrômetro e tubo como banheira).
        /// Ralos e caixas sifonadas não são aparelhos: recebem as UHC dos aparelhos ligados a eles.
        /// </summary>
        public static AparelhoNbr8160? ClassificarAparelho(string? nomeFamiliaOuTipo)
        {
            var p = BahrHidro.Core.Classification.SistemaHidraulicoClassifier.Tokenizar(nomeFamiliaOuTipo);
            if (p.Count == 0) return null;

            bool Tem(params string[] prefixos) => p.Any(w => prefixos.Any(x => w.StartsWith(x, StringComparison.Ordinal)));
            bool Palavra(params string[] exatas) => p.Any(w => exatas.Contains(w));

            if (Tem("ralo", "sifonad", "grelha")) return null;

            if (Tem("mictorio", "urinal", "urinol"))
            {
                if (Tem("calha")) return ObterAparelho("Mictório de calha (por metro)");
                if (Tem("caixa")) return ObterAparelho("Mictório com caixa de descarga");
                if (Tem("automat", "sensor")) return ObterAparelho("Mictório com descarga automática");
                return ObterAparelho("Mictório com válvula de descarga"); // a favor da segurança
            }

            if (Tem("bacia", "vaso", "toilet", "sanita") || Palavra("wc") || (Tem("water") && Tem("closet")))
                return ObterAparelho("Bacia sanitária");

            if (Tem("bide")) return ObterAparelho("Bidê");
            if (Tem("bebedouro") || (Tem("drinking") && Tem("fountain"))) return ObterAparelho("Bebedouro");

            if (Tem("lavalouca", "dishwasher") || (Tem("lava", "maquina", "lavadora") && Tem("louca", "prato")))
                return ObterAparelho("Máquina de lavar louças");
            if ((Tem("maquina", "lavadora") && Tem("roupa")) || Tem("washer", "washing", "lavaroupa"))
                return ObterAparelho("Máquina de lavar roupas");
            if (Tem("tanque") || (Tem("laundry") && Tem("tub", "sink")))
                return ObterAparelho("Tanque de lavar roupas");

            if (Tem("cozinha", "kitchen", "gourmet") || (Tem("pia") && !Tem("lavatorio", "banheiro", "wc")))
            {
                if (Tem("panela")) return ObterAparelho("Pia de cozinha industrial — lavagem de panelas");
                if (Tem("industrial", "comercial", "restaurante")) return ObterAparelho("Pia de cozinha industrial — preparação");
                return ObterAparelho("Pia de cozinha residencial");
            }

            if (Tem("chuveiro", "ducha", "shower"))
                return Tem("coletiv", "vestiario") ? ObterAparelho("Chuveiro coletivo") : ObterAparelho("Chuveiro de residência");

            if (Tem("banheira", "bathtub", "hidromassagem", "ofuro"))
                return ObterAparelho("Banheira de residência");

            if (Tem("lavatorio", "lavabo", "cuba", "vanity", "basin"))
                return Tem("coletiv", "geral", "publico") ? ObterAparelho("Lavatório de uso geral") : ObterAparelho("Lavatório de residência");

            return null;
        }

        // ----------------------------------------------------------------------------------
        // Tabela 4 — UHC de aparelhos não relacionados na Tabela 3, pelo DN do ramal de descarga
        // ----------------------------------------------------------------------------------
        private static readonly (int Dn, int Uhc)[] T4 = { (40, 2), (50, 3), (75, 5), (100, 6) };

        public static int UhcAparelhoNaoTabelado(int dnRamalDescarga)
        {
            foreach (var (dn, uhc) in T4)
                if (dnRamalDescarga <= dn) return uhc;
            throw new NormativeLimitException($"Tabela 4 da NBR 8160 vai até DN 100; DN {dnRamalDescarga} exige estimativa específica.");
        }

        // ----------------------------------------------------------------------------------
        // Tabela 5 — Ramais de esgoto
        // ----------------------------------------------------------------------------------
        private static readonly (int Dn, int UhcMax)[] T5 = { (40, 3), (50, 6), (75, 20), (100, 160) };

        public static int DnRamalDeEsgoto(double uhc, int dnMinimoAparelhos = 40)
        {
            ValidarUhc(uhc);
            foreach (var (dn, max) in T5)
                if (uhc <= max && dn >= dnMinimoAparelhos) return dn;
            throw new NormativeLimitException(
                $"{uhc:0.#} UHC excede a Tabela 5 da NBR 8160 para ramal de esgoto (máx. 160 UHC em DN 100). " +
                "Dimensione o trecho como subcoletor (Tabela 7).");
        }

        // ----------------------------------------------------------------------------------
        // Tabela 6 — Tubos de queda (duas colunas: até 3 pavimentos e mais de 3 pavimentos)
        // ----------------------------------------------------------------------------------
        private static readonly (int Dn, int Ate3Pav, int Mais3Pav)[] T6 =
        {
            (40, 4, 8), (50, 10, 24), (75, 30, 70), (100, 240, 500),
            (150, 960, 1900), (200, 2200, 3600), (250, 3800, 5600), (300, 6000, 8400)
        };

        /// <param name="numeroPavimentos">Pavimentos do prédio (define a coluna da Tabela 6).</param>
        /// <param name="recebeBaciaSanitaria">Tubo de queda que recebe bacia não pode ser menor que o ramal da bacia (DN 100).</param>
        public static int DnTuboDeQueda(double uhc, int numeroPavimentos, bool recebeBaciaSanitaria)
        {
            ValidarUhc(uhc);
            bool mais3 = numeroPavimentos > 3;
            int dnMin = recebeBaciaSanitaria ? 100 : 40;
            foreach (var (dn, a3, m3) in T6)
            {
                int max = mais3 ? m3 : a3;
                if (uhc <= max && dn >= dnMin) return dn;
            }
            throw new NormativeLimitException(
                $"{uhc:0.#} UHC excede a Tabela 6 da NBR 8160 para tubo de queda ({(mais3 ? "mais de" : "até")} 3 pavimentos). " +
                "Subdivida em mais tubos de queda.");
        }

        // ----------------------------------------------------------------------------------
        // Tabela 7 — Subcoletores e coletor predial (UHC máx. por declividade mínima)
        // "-" na norma = combinação não admitida (DN 100 e DN 150 não aceitam 0,5%).
        // ----------------------------------------------------------------------------------
        private static readonly (int Dn, int? I05, int I1, int I2, int I4)[] T7 =
        {
            (100, null, 180, 216, 250),
            (150, null, 700, 840, 1000),
            (200, 1400, 1600, 1920, 2300),
            (250, 2500, 2900, 3500, 4200),
            (300, 3900, 4600, 5600, 6700),
            (400, 7000, 8300, 10000, 12000)
        };

        /// <summary>Declividade máxima a considerar em subcoletores e coletor predial (4.2.5.2).</summary>
        public const double DeclividadeMaximaSubcoletorPercent = 5.0;

        /// <summary>
        /// DN de subcoletor/coletor predial. A capacidade é lida na coluna da MAIOR declividade
        /// tabelada que não exceda a declividade adotada (abordagem a favor da segurança).
        /// O coletor predial tem DN mínimo 100 (5.1.4.1).
        /// </summary>
        public static int DnSubcoletor(double uhc, double declividadePercent, bool coletorPredial = true)
        {
            ValidarUhc(uhc);
            if (declividadePercent < 0.5)
                throw new ArgumentException("NBR 8160: a Tabela 7 começa em 0,5% de declividade.");
            if (declividadePercent > DeclividadeMaximaSubcoletorPercent + 1e-9)
                throw new ArgumentException("NBR 8160 (4.2.5.2): a declividade máxima a ser considerada é 5%.");

            foreach (var (dn, i05, i1, i2, i4) in T7)
            {
                int? cap = declividadePercent >= 4 ? i4
                         : declividadePercent >= 2 ? i2
                         : declividadePercent >= 1 ? i1
                         : i05;
                if (cap is null) continue;                 // DN não admitido nesta declividade
                if (coletorPredial && dn < 100) continue;
                if (uhc <= cap.Value) return dn;
            }
            throw new NormativeLimitException(
                $"{uhc:0.#} UHC excede a Tabela 7 da NBR 8160 a {declividadePercent:0.##}% (máx. tabelado: DN 400). Subdivida o coletor.");
        }

        /// <summary>Declividade mínima recomendada (4.2.3.2): 2% até DN 75; 1% a partir de DN 100.</summary>
        public static double DeclividadeMinimaPercent(int dn) => dn <= 75 ? 2.0 : 1.0;

        // ----------------------------------------------------------------------------------
        // 5.1.1.2 — Caixas sifonadas
        // ----------------------------------------------------------------------------------
        public static int DnCaixaSifonada(double uhc)
        {
            ValidarUhc(uhc);
            if (uhc <= 6) return 100;
            if (uhc <= 10) return 125;
            if (uhc <= 15) return 150;
            throw new NormativeLimitException($"{uhc:0.#} UHC excede o limite de caixa sifonada (DN 150 até 15 UHC). Divida os aparelhos em mais de uma caixa.");
        }

        // ----------------------------------------------------------------------------------
        // Tabela 1 — Distância máxima de um desconector ao tubo ventilador
        // ----------------------------------------------------------------------------------
        public static double DistanciaMaximaDesconectorVentilacaoM(int dnRamalDescarga) => dnRamalDescarga switch
        {
            <= 40 => 1.00,
            <= 50 => 1.20,
            <= 75 => 1.80,
            _ => 2.40
        };

        // ----------------------------------------------------------------------------------
        // Tabela 8 — Ramais de ventilação
        // ----------------------------------------------------------------------------------
        public static int DnRamalDeVentilacao(double uhc, bool grupoComBaciaSanitaria)
        {
            ValidarUhc(uhc);
            if (grupoComBaciaSanitaria)
            {
                if (uhc <= 17) return 50;
                if (uhc <= 60) return 75;
                throw new NormativeLimitException($"{uhc:0.#} UHC com bacia excede a Tabela 8 (máx. 60 UHC): use coluna de ventilação (Tabela 2).");
            }
            if (uhc <= 12) return 40;
            if (uhc <= 18) return 50;
            if (uhc <= 36) return 75;
            throw new NormativeLimitException($"{uhc:0.#} UHC sem bacia excede a Tabela 8 (máx. 36 UHC): use coluna de ventilação (Tabela 2).");
        }

        // ----------------------------------------------------------------------------------
        // Tabela 2 — Colunas e barriletes de ventilação
        // Linha: DN do tubo de queda/ramal, UHC máximo da linha, comprimento permitido (m) por DN de ventilação.
        // ----------------------------------------------------------------------------------
        private static readonly int[] T2DnVentilacao = { 40, 50, 75, 100, 150, 200, 250, 300 };

        private static readonly (int DnTq, int Uhc, int?[] Comprimentos)[] T2 =
        {
            (40, 8,     new int?[] { 46, null, null, null, null, null, null, null }),
            (40, 10,    new int?[] { 30, null, null, null, null, null, null, null }),
            (50, 12,    new int?[] { 23, 61, null, null, null, null, null, null }),
            (50, 20,    new int?[] { 15, 46, null, null, null, null, null, null }),
            (75, 10,    new int?[] { 13, 46, 317, null, null, null, null, null }),
            (75, 21,    new int?[] { 10, 33, 247, null, null, null, null, null }),
            (75, 53,    new int?[] { 8, 29, 207, null, null, null, null, null }),
            (75, 102,   new int?[] { 8, 26, 189, null, null, null, null, null }),
            (100, 43,   new int?[] { null, 11, 76, 299, null, null, null, null }),
            (100, 140,  new int?[] { null, 8, 61, 229, null, null, null, null }),
            (100, 320,  new int?[] { null, 7, 52, 195, null, null, null, null }),
            (100, 530,  new int?[] { null, 6, 46, 177, null, null, null, null }),
            (150, 500,  new int?[] { null, null, 10, 40, 305, null, null, null }),
            (150, 1100, new int?[] { null, null, 8, 31, 238, null, null, null }),
            (150, 2000, new int?[] { null, null, 7, 26, 201, null, null, null }),
            (150, 2900, new int?[] { null, null, 6, 23, 183, null, null, null }),
            (200, 1800, new int?[] { null, null, null, 10, 73, 286, null, null }),
            (200, 3400, new int?[] { null, null, null, 7, 57, 219, null, null }),
            (200, 5600, new int?[] { null, null, null, 6, 49, 186, null, null }),
            (200, 7600, new int?[] { null, null, null, 5, 43, 171, null, null }),
            (250, 4000, new int?[] { null, null, null, null, 24, 94, 293, null }),
            (250, 7200, new int?[] { null, null, null, null, 18, 73, 225, null }),
            (250, 11000, new int?[] { null, null, null, null, 16, 60, 192, null }),
            (250, 15000, new int?[] { null, null, null, null, 14, 55, 174, null }),
            (300, 7300, new int?[] { null, null, null, null, 9, 37, 116, 287 }),
            (300, 13000, new int?[] { null, null, null, null, 7, 29, 90, 219 }),
            (300, 20000, new int?[] { null, null, null, null, 6, 24, 76, 186 }),
            (300, 26000, new int?[] { null, null, null, null, 5, 22, 70, 152 })
        };

        /// <summary>
        /// DN mínimo da coluna de ventilação (Tabela 2). O comprimento inclui o trecho do tubo
        /// ventilador primário entre a inserção da coluna e a extremidade aberta (5.2.2 d).
        /// </summary>
        public static int DnColunaDeVentilacao(int dnTuboDeQueda, double uhc, double comprimentoM)
        {
            ValidarUhc(uhc);
            if (comprimentoM <= 0) throw new ArgumentException("Comprimento da coluna de ventilação deve ser positivo.");

            var linha = T2.Where(r => r.DnTq == dnTuboDeQueda && uhc <= r.Uhc).OrderBy(r => r.Uhc).FirstOrDefault();
            if (linha.Comprimentos == null)
                throw new NormativeLimitException(
                    $"Tabela 2 da NBR 8160 não cobre tubo de queda DN {dnTuboDeQueda} com {uhc:0.#} UHC.");

            for (int i = 0; i < T2DnVentilacao.Length; i++)
            {
                int? permitido = linha.Comprimentos[i];
                if (permitido.HasValue && comprimentoM <= permitido.Value)
                    return T2DnVentilacao[i];
            }
            throw new NormativeLimitException(
                $"Coluna de ventilação de {comprimentoM:F1} m excede o comprimento permitido para TQ DN {dnTuboDeQueda} / {uhc:0.#} UHC (Tabela 2).");
        }

        /// <summary>Terminal de ventilação acima da cobertura (4.3.6 b): 0,30 m; 2,00 m se a laje tiver outro uso.</summary>
        public static double AlturaMinimaTerminalVentilacaoM(bool lajeUtilizadaParaOutrosFins) => lajeUtilizadaParaOutrosFins ? 2.00 : 0.30;

        /// <summary>Aclive mínimo de toda tubulação de ventilação (4.3.13).</summary>
        public const double AcliveMinimoVentilacaoPercent = 1.0;

        /// <summary>Trecho horizontal de ventilação: no mínimo 0,15 m acima do transbordamento do aparelho mais alto (4.3.14 c / 4.3.16 b).</summary>
        public const double FolgaVentilacaoSobreTransbordamentoM = 0.15;

        private static void ValidarUhc(double uhc)
        {
            if (!double.IsFinite(uhc) || uhc <= 0)
                throw new ArgumentException("A soma de UHC deve ser positiva.");
        }
    }
}
