using System;
using System.Linq;
using BahrHidro.Core.Classification;

namespace BahrHidro.Core.Hydraulic.Network
{
    /// <summary>Aparelho de água fria: categoria (nome usado no restante do plugin), peso relativo e altura do ponto.</summary>
    public sealed record AparelhoAguaFria(string Categoria, double PesoRelativo, double AlturaPontoM, string Descricao);

    /// <summary>
    /// Fonte ÚNICA de pesos relativos (método da raiz da soma dos pesos, Q = 0,3·√ΣP — NBR 5626) e
    /// alturas de ponto adotadas para os aparelhos.
    ///
    /// Auditoria E4: havia três classificadores divergentes (RevitAutoRouter.ClassifyFixture,
    /// RevitNetworkExtractor.ReadFixtureWeight e TracadoAutomaticoPlanner.ObterAlturaNormativaMetros), com
    /// erros de substring: "hidro" classificava hidrômetro como banheira, "tub" pegava "tubo", "bancada"
    /// virava pia de cozinha (peso 0,7 em vez de 0,3), e a bacia com válvula recebia altura de 0,20 m.
    /// As alturas são de projeto (a NBR não fixa) e devem seguir o detalhamento do fabricante do aparelho.
    /// </summary>
    public static class CatalogoAparelhosAguaFria
    {
        public static readonly AparelhoAguaFria Reservatorio = new("Reservatório", 0.0, 2.80, "Reservatório / cisterna (fonte, não consumidor)");
        public static readonly AparelhoAguaFria BaciaValvula = new("Bacia c/ Válvula", 32.0, 1.10, "Bacia sanitária com válvula de descarga");
        public static readonly AparelhoAguaFria BaciaCaixa = new("Vaso Sanitário", 0.3, 0.20, "Bacia sanitária com caixa de descarga");
        public static readonly AparelhoAguaFria Chuveiro = new("Chuveiro", 0.4, 2.10, "Chuveiro ou ducha");
        public static readonly AparelhoAguaFria ChuveiroEletrico = new("Chuveiro", 0.1, 2.10, "Chuveiro elétrico");
        public static readonly AparelhoAguaFria PiaCozinha = new("Pia de Cozinha", 0.7, 0.60, "Pia — torneira ou misturador");
        public static readonly AparelhoAguaFria Tanque = new("Tanque", 0.7, 0.90, "Tanque — torneira");
        public static readonly AparelhoAguaFria MaquinaRoupas = new("Máquina de Lavar", 1.0, 0.90, "Máquina de lavar roupas — registro de pressão");
        public static readonly AparelhoAguaFria MaquinaLoucas = new("Máquina de Lavar", 1.0, 0.60, "Máquina de lavar louças — registro de pressão");
        public static readonly AparelhoAguaFria Lavatorio = new("Lavatório", 0.3, 0.60, "Lavatório — torneira ou misturador");
        public static readonly AparelhoAguaFria Banheira = new("Banheira", 1.0, 0.55, "Banheira — misturador");
        public static readonly AparelhoAguaFria Bide = new("Bidê", 0.1, 0.20, "Bidê — misturador");
        public static readonly AparelhoAguaFria Bebedouro = new("Bebedouro", 0.1, 1.00, "Bebedouro — registro de pressão");
        public static readonly AparelhoAguaFria MictorioValvula = new("Mictório", 2.8, 1.10, "Mictório cerâmico com sifão integrado — válvula de descarga");
        public static readonly AparelhoAguaFria MictorioSemSifao = new("Mictório", 0.3, 1.05, "Mictório sem sifão integrado — caixa, registro ou válvula de mictório");
        public static readonly AparelhoAguaFria MictorioCalha = new("Mictório", 0.3, 1.05, "Mictório tipo calha — peso por metro");
        public static readonly AparelhoAguaFria TorneiraJardim = new("Torneira Externa", 0.4, 0.60, "Torneira de jardim ou lavagem em geral");

        /// <summary>Classifica pelo nome da família/tipo usando palavras inteiras; null quando não reconhece.</summary>
        public static AparelhoAguaFria? Classificar(string? nome)
        {
            var p = SistemaHidraulicoClassifier.Tokenizar(nome);
            if (p.Count == 0) return null;
            bool Tem(params string[] prefixos) => p.Any(w => prefixos.Any(x => w.StartsWith(x, StringComparison.Ordinal)));
            bool Palavra(params string[] exatas) => p.Any(w => exatas.Contains(w));

            if (Tem("reservat", "cisterna") || (Tem("caixa") && Palavra("agua", "dagua")) || (Tem("water") && Tem("tank")))
                return Reservatorio;
            if (Tem("hidrometro", "registro", "ralo", "sifonad", "tubo", "conexao"))
                return null; // componentes, não aparelhos

            if (Tem("mictorio", "urinal", "urinol"))
            {
                if (Tem("calha")) return MictorioCalha;
                if (Tem("integrado") || Tem("valvula", "flush")) return MictorioValvula;
                return MictorioSemSifao;
            }

            bool bacia = Tem("bacia", "vaso", "toilet", "sanita") || Palavra("wc") || (Tem("water") && Tem("closet"));
            if (bacia || Tem("descarga"))
                return Tem("valvula", "flush", "flux") ? BaciaValvula : BaciaCaixa;

            if (Tem("chuveiro", "ducha", "shower"))
                return Tem("eletric") ? ChuveiroEletrico : Chuveiro;

            if (Tem("lavalouca", "dishwasher") || (Tem("lava", "maquina", "lavadora") && Tem("louca", "prato")))
                return MaquinaLoucas;
            if ((Tem("maquina", "lavadora") && (Tem("roupa") || p.Count <= 3)) || Tem("washer", "washing", "lavaroupa"))
                return MaquinaRoupas;
            if (Tem("tanque") || (Tem("laundry") && Tem("tub", "sink")))
                return Tanque;

            if (Tem("cozinha", "kitchen", "gourmet") || (Tem("pia") && !Tem("lavatorio", "banheiro", "lavabo")))
                return PiaCozinha;

            if (Tem("lavatorio", "lavabo", "cuba", "vanity", "basin") || (Tem("bancada") && Tem("banheiro", "lavabo", "suite")))
                return Lavatorio;

            if (Tem("banheira", "bathtub", "hidromassagem", "ofuro"))
                return Banheira;
            if (Tem("bide")) return Bide;
            if (Tem("bebedouro") || (Tem("drinking") && Tem("fountain"))) return Bebedouro;
            if (Tem("jardim", "hose", "bibb") || (Tem("torneira") && Tem("externa", "lavagem")))
                return TorneiraJardim;

            return null;
        }
    }
}
