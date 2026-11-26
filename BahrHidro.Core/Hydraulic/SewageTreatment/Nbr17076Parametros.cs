using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.SewageTreatment
{
    /// <summary>Linha da Tabela 1 da NBR 17076:2024 — contribuição diária de efluente (q) e de lodo fresco (Lf).</summary>
    public sealed record ContribuicaoNbr17076(string Tipo, string Unidade, double QLitrosPorUnidadeDia, double LfLitrosPorUnidadeDia);

    /// <summary>Alternância obrigatória das unidades de infiltração (Anexos K e L): 2 × 100% ou 3 × 50%.</summary>
    public enum ConfiguracaoAlternancia
    {
        DuasUnidadesDe100Porcento = 0,
        TresUnidadesDe50Porcento = 1
    }

    /// <summary>
    /// Parâmetros da ABNT NBR 17076:2024 — Projeto de sistema de tratamento de esgoto de menor porte.
    ///
    /// ORIGEM DOS VALORES: a norma é paga e não foi consultada no texto oficial. Os valores abaixo
    /// foram conferidos em fontes técnicas que reproduzem as tabelas, principalmente o artigo de um
    /// integrante da comissão de revisão (STEBio, "Nova ABNT NBR 17076:2024"), confrontado com o
    /// projeto de norma em consulta nacional (out/2022) e com publicações de projetistas.
    /// Itens em que as fontes divergem ou não detalham estão marcados "INTERPRETAÇÃO".
    /// Recomenda-se conferir este arquivo contra o texto oficial antes de uso em projeto legal.
    /// </summary>
    public static class Nbr17076Parametros
    {
        /// <summary>Escopo da norma: vazão diária máxima (L/dia).</summary>
        public const double VazaoMaximaEscopoLitrosDia = 12000.0;

        /// <summary>Escopo da norma: carga orgânica total máxima (kg DBO/dia).</summary>
        public const double CargaOrganicaMaximaKgDboDia = 3.80;

        /// <summary>Acréscimo de volume por tanque séptico adicional (Anexo A): 1.000 L por tanque extra.</summary>
        public const double AcrescimoPorTanqueAdicionalLitros = 1000.0;

        /// <summary>Fator de compensação do volume ocupado pelo meio suporte do filtro (Anexo D), padrão para brita.</summary>
        public const double IvPadraoBrita = 1.6;

        /// <summary>Volume útil mínimo do filtro anaeróbio (Anexo D).</summary>
        public const double VolumeMinimoFiltroLitros = 1000.0;

        /// <summary>Altura útil do filtro (com fundo falso e meio suporte): no mínimo 1,20 m (Anexo D).</summary>
        public const double AlturaUtilMinimaFiltroM = 1.20;

        /// <summary>Altura máxima do fundo falso, incluindo a laje (Anexo D).</summary>
        public const double AlturaMaximaFundoFalsoM = 0.60;

        /// <summary>Geometria do tanque séptico (A.3).</summary>
        public const double DiametroInternoMinimoTanqueM = 1.10;
        public const double LarguraInternaMinimaTanqueM = 0.80;

        /// <summary>Tampa de inspeção sobre o dispositivo de entrada do tanque: Ø mínimo 0,60 m (A.5 c).</summary>
        public const double DiametroMinimoInspecaoM = 0.60;

        /// <summary>Desnível entre entrada e saída do tanque séptico.</summary>
        public const double DesnivelEntradaSaidaTanqueM = 0.10;

        /// <summary>Sumidouro (Anexo K): profundidade máxima, Ø interno mínimo, folga ao aquífero.</summary>
        public const double ProfundidadeMaximaSumidouroM = 3.50;
        public const double DiametroInternoMinimoSumidouroM = 1.00;
        public const double FolgaMinimaAquiferoM = 1.50;

        /// <summary>Distância entre faces de sumidouros: 3 × diâmetro (Anexo K).</summary>
        public const double FatorEspacamentoEntreSumidouros = 3.0;

        /// <summary>Afastamentos do sumidouro (Anexo K).</summary>
        public const double AfastamentoMurosDivisasM = 1.50;
        public const double AfastamentoEdificacoesFundacoesM = 3.00;
        public const double AfastamentoTaludesM = 5.00;

        /// <summary>Período máximo recomendado para a alternância das unidades de infiltração.</summary>
        public const int AlternanciaMaximaMeses = 6;

        /// <summary>Tabela 1 — contribuição diária de efluente (q) e de lodo fresco (Lf).</summary>
        public static readonly IReadOnlyList<ContribuicaoNbr17076> Tabela1 = new List<ContribuicaoNbr17076>
        {
            new("Residência padrão alto", "pessoa", 160, 1),
            new("Residência padrão médio", "pessoa", 130, 1),
            new("Residência padrão baixo", "pessoa", 100, 1),
            new("Hotel, exceto banheira, lavanderia e cozinha", "pessoa", 100, 1),
            new("Hotel com cozinha e lavanderia, exceto banheira", "pessoa", 240, 1),
            new("Hotel com cozinha, lavanderia e banheira", "pessoa", 360, 1),
            new("Alojamento provisório", "pessoa", 80, 1),
            new("Orfanato / asilo", "pessoa", 120, 1),
            new("Escola (internato)", "pessoa", 150, 1),
            new("Presídio", "pessoa", 240, 1),
            new("Quartel", "pessoa", 120, 1),
            new("Área rural", "pessoa", 100, 1),
            new("Fábrica em geral", "pessoa", 70, 0.30),
            new("Escritório", "pessoa", 50, 0.20),
            new("Edifício público ou comercial", "pessoa", 50, 0.20),
            new("Escola de meio período", "pessoa", 50, 0.20),
            new("Escola de período integral", "pessoa", 100, 0.30),
            new("Creche", "pessoa", 50, 0.20),
            new("Bar", "pessoa", 6, 0.10),
            new("Restaurante e similares", "refeição", 25, 0.10),
            new("Cinema, teatro, templo, igreja e locais de curta permanência", "lugar", 2, 0.02),
            new("Ambulatório", "pessoa", 25, 0.20),
            new("Estação ferroviária, rodoviária e metroviária", "passageiro", 25, 0.20),
            new("Sanitário público", "bacia sanitária", 480, 4)
        }.AsReadOnly();

        public static ContribuicaoNbr17076 ObterContribuicao(string tipo)
            => Tabela1.FirstOrDefault(c => string.Equals(c.Tipo, tipo, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"Tipologia \"{tipo}\" não consta da Tabela 1 da NBR 17076:2024.");

        /// <summary>Equivalência das tipologias legadas da tela com a Tabela 1 da NBR 17076.</summary>
        public static ContribuicaoNbr17076 DeTipologiaLegada(SewageBuildingTypology t) => t switch
        {
            SewageBuildingTypology.ResidenciaPadraoAlto => ObterContribuicao("Residência padrão alto"),
            SewageBuildingTypology.ResidenciaPadraoBaixo => ObterContribuicao("Residência padrão baixo"),
            SewageBuildingTypology.HotelPousada => ObterContribuicao("Hotel, exceto banheira, lavanderia e cozinha"),
            SewageBuildingTypology.ComercialEscritorio => ObterContribuicao("Escritório"),
            SewageBuildingTypology.EscolaExternato => ObterContribuicao("Escola de meio período"),
            SewageBuildingTypology.FabricaIndustria => ObterContribuicao("Fábrica em geral"),
            _ => ObterContribuicao("Residência padrão médio")
        };

        /// <summary>
        /// Item 5.11.3 b): contribuição unitária a partir de 80% do consumo médio histórico de água
        /// (histórico de no mínimo 1 ano). Percentual diferente só com justificativa técnica.
        /// </summary>
        public static double ContribuicaoPorConsumoMedido(double consumoMedioLitrosPorUnidadeDia, double percentualRetorno = 0.80)
        {
            if (consumoMedioLitrosPorUnidadeDia <= 0) throw new ArgumentException("Consumo médio deve ser positivo.");
            return consumoMedioLitrosPorUnidadeDia * percentualRetorno;
        }

        /// <summary>Tabela A.1 — período de detenção dos efluentes no tanque séptico (dias).</summary>
        public static double PeriodoDetencaoTanque(double vazaoLitrosDia)
        {
            if (vazaoLitrosDia > VazaoMaximaEscopoLitrosDia)
                throw new ArgumentOutOfRangeException(nameof(vazaoLitrosDia),
                    $"Vazão de {vazaoLitrosDia:N0} L/dia fora do escopo da NBR 17076:2024 (até {VazaoMaximaEscopoLitrosDia:N0} L/dia): exige projeto específico.");
            return vazaoLitrosDia switch
            {
                <= 1500 => 1.00,
                <= 3000 => 0.92,
                <= 4500 => 0.83,
                <= 6000 => 0.75,
                <= 7500 => 0.67,
                <= 9000 => 0.58,
                _ => 0.50
            };
        }

        /// <summary>Tabela A.2 — taxa de acumulação total de lodo K (dias).</summary>
        public static int TaxaAcumulacaoLodo(int intervaloLimpezaAnos, ColdMonthTemperatureBand faixa)
        {
            int anos = Math.Clamp(intervaloLimpezaAnos, 1, 5);
            return faixa switch
            {
                ColdMonthTemperatureBand.MenorOuIgual10C => anos switch { 1 => 94, 2 => 134, 3 => 174, 4 => 214, _ => 254 },
                ColdMonthTemperatureBand.Entre10e20C => anos switch { 1 => 65, 2 => 105, 3 => 145, 4 => 185, _ => 225 },
                _ => anos switch { 1 => 57, 2 => 97, 3 => 137, 4 => 177, _ => 217 }
            };
        }

        /// <summary>Tabela A.3 — profundidades úteis mínima e máxima do tanque séptico (m).</summary>
        public static (double Minima, double Maxima) ProfundidadesTanque(double volumeUtilLitros) => volumeUtilLitros switch
        {
            <= 6000 => (1.20, 2.20),
            <= 10000 => (1.50, 2.50),
            _ => (1.80, 2.80)
        };

        /// <summary>
        /// Volume útil total dos tanques sépticos (Anexo A): V = 1000 + N·(q·T + K·Lf), mais 1.000 L por tanque adicional.
        /// </summary>
        public static double VolumeTanqueSeptico(int n, double q, double t, int k, double lf, int numeroTanques = 1)
            => 1000.0 + n * (q * t + k * lf) + AcrescimoPorTanqueAdicionalLitros * Math.Max(0, numeroTanques - 1);

        /// <summary>Volume útil do filtro anaeróbio (Anexo D): Vu = Iv·N·q·T, mínimo 1.000 L.</summary>
        public static double VolumeFiltroAnaerobio(int n, double q, double t, double iv = IvPadraoBrita)
            => Math.Max(VolumeMinimoFiltroLitros, iv * n * q * t);
    }
}
