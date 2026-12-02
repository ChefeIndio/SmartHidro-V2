using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Sewer
{
    public enum FinalidadeTuboEsgoto
    {
        RamalVasoSanitario = 1,
        RamalSecundario = 2,
        RamalCozinhaPia = 3,
        RamalMaquinaLavar = 4,
        TuboDeQueda = 5,
        RamalOuColunaVentilacao = 6,
        SubcoletorOuColetorPredial = 7
    }

    public sealed record EspecificacaoFinalidadeEsgoto(
        FinalidadeTuboEsgoto Finalidade,
        string TituloExibicao,
        int DnMinimoMm,
        double DeclividadeMinimaPercent,
        bool SomaUhc,
        int UhcPadraoManual,
        bool ExigeCaixaGordura,
        bool ExigeCaixaSifonada,
        bool IsoladoContraEspuma,
        bool EhPrumadaVertical,
        bool EhVentilacao,
        bool EhSubcoletor);

    public sealed record PontoManualEsgoto(
        Guid Id,
        FinalidadeTuboEsgoto Finalidade,
        string DescricaoElemento,
        long? ElementIdRevit,
        double XM,
        double YM,
        double ZM)
    {
        public EspecificacaoFinalidadeEsgoto Especificacao => CatalogoFinalidadesEsgoto.ObterEspecificacao(Finalidade);
        public string ResumoExibicao
        {
            get
            {
                var esp = Especificacao;
                string refRevit = ElementIdRevit.HasValue ? $"ID {ElementIdRevit.Value}" : $"({XM:F2}, {YM:F2}, {ZM:F2})";
                string uhcTxt = esp.SomaUhc ? $"{esp.UhcPadraoManual} UHC" : "0 UHC (ar)";
                return $"[{esp.TituloExibicao}] {DescricaoElemento} • {refRevit} • DN≥{esp.DnMinimoMm}mm • {uhcTxt}";
            }
        }
    }

    public sealed record ResumoPontosManuaisEsgoto(
        int TotalPontos,
        int TotalUhcAdicional,
        int DnMinimoObrigatorioMm,
        double DeclividadeMinimaObrigatoriaPercent,
        bool ExigeCaixaGordura,
        bool ExigeCaixaSifonada,
        bool TemRamalMaquinaLavar);

    /// <summary>
    /// Mapeamento das 7 finalidades manuais de tubulação de esgoto sanitário (ABNT NBR 8160).
    /// </summary>
    public static class CatalogoFinalidadesEsgoto
    {
        private static readonly IReadOnlyList<EspecificacaoFinalidadeEsgoto> Especificacoes = new List<EspecificacaoFinalidadeEsgoto>
        {
            new(FinalidadeTuboEsgoto.RamalVasoSanitario,
                "1. Ramal de Vaso Sanitário (Primário — DN 100 mín., sem Caixa Sifonada)",
                DnMinimoMm: 100, DeclividadeMinimaPercent: 1.0, SomaUhc: true, UhcPadraoManual: 6,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: false, IsoladoContraEspuma: false,
                EhPrumadaVertical: false, EhVentilacao: false, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.RamalSecundario,
                "2. Ramal Secundário (Lavatório / Box / Tanque — para Caixa Sifonada, i = 2%)",
                DnMinimoMm: 40, DeclividadeMinimaPercent: 2.0, SomaUhc: true, UhcPadraoManual: 2,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: true, IsoladoContraEspuma: false,
                EhPrumadaVertical: false, EhVentilacao: false, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.RamalCozinhaPia,
                "3. Ramal de Cozinha / Pia (passagem obrigatória por Caixa de Gordura)",
                DnMinimoMm: 50, DeclividadeMinimaPercent: 2.0, SomaUhc: true, UhcPadraoManual: 3,
                ExigeCaixaGordura: true, ExigeCaixaSifonada: false, IsoladoContraEspuma: false,
                EhPrumadaVertical: false, EhVentilacao: false, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.RamalMaquinaLavar,
                "4. Ramal de Máquina de Lavar / Área de Serviço (isolado contra retorno de espuma)",
                DnMinimoMm: 50, DeclividadeMinimaPercent: 2.0, SomaUhc: true, UhcPadraoManual: 3,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: true, IsoladoContraEspuma: true,
                EhPrumadaVertical: false, EhVentilacao: false, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.TuboDeQueda,
                "5. Tubo de Queda (TQ — prumada vertical)",
                DnMinimoMm: 100, DeclividadeMinimaPercent: 0.0, SomaUhc: true, UhcPadraoManual: 0,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: false, IsoladoContraEspuma: false,
                EhPrumadaVertical: true, EhVentilacao: false, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.RamalOuColunaVentilacao,
                "6. Ramal / Coluna de Ventilação (tubo de ar — não soma UHC)",
                DnMinimoMm: 50, DeclividadeMinimaPercent: 0.0, SomaUhc: false, UhcPadraoManual: 0,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: false, IsoladoContraEspuma: false,
                EhPrumadaVertical: false, EhVentilacao: true, EhSubcoletor: false),

            new(FinalidadeTuboEsgoto.SubcoletorOuColetorPredial,
                "7. Subcoletor / Coletor Predial (trecho enterrado até Fossa ou Rede Pública)",
                DnMinimoMm: 100, DeclividadeMinimaPercent: 1.0, SomaUhc: true, UhcPadraoManual: 0,
                ExigeCaixaGordura: false, ExigeCaixaSifonada: false, IsoladoContraEspuma: false,
                EhPrumadaVertical: false, EhVentilacao: false, EhSubcoletor: true)
        };

        public static IReadOnlyList<EspecificacaoFinalidadeEsgoto> ObterTodas() => Especificacoes;

        public static EspecificacaoFinalidadeEsgoto ObterEspecificacao(FinalidadeTuboEsgoto finalidade)
            => Especificacoes.FirstOrDefault(e => e.Finalidade == finalidade)
               ?? throw new ArgumentOutOfRangeException(nameof(finalidade), $"Finalidade de esgoto desconhecida: {finalidade}");

        public static ResumoPontosManuaisEsgoto ConsolidarPontos(IEnumerable<PontoManualEsgoto> pontos)
        {
            ArgumentNullException.ThrowIfNull(pontos);
            var lista = pontos.ToList();
            if (lista.Count == 0)
                return new ResumoPontosManuaisEsgoto(0, 0, 0, 0.0, false, false, false);

            int totalUhc = 0;
            int maxDn = 0;
            double maxDecliv = 0.0;
            bool exigeCg = false;
            bool exigeCs = false;
            bool temMaquinaLavar = false;

            foreach (var p in lista)
            {
                var esp = ObterEspecificacao(p.Finalidade);
                if (esp.SomaUhc)
                    totalUhc += esp.UhcPadraoManual;
                if (esp.DnMinimoMm > maxDn)
                    maxDn = esp.DnMinimoMm;
                if (esp.DeclividadeMinimaPercent > maxDecliv)
                    maxDecliv = esp.DeclividadeMinimaPercent;
                if (esp.ExigeCaixaGordura)
                    exigeCg = true;
                if (esp.ExigeCaixaSifonada)
                    exigeCs = true;
                if (esp.IsoladoContraEspuma)
                    temMaquinaLavar = true;
            }

            return new ResumoPontosManuaisEsgoto(
                TotalPontos: lista.Count,
                TotalUhcAdicional: totalUhc,
                DnMinimoObrigatorioMm: maxDn,
                DeclividadeMinimaObrigatoriaPercent: maxDecliv,
                ExigeCaixaGordura: exigeCg,
                ExigeCaixaSifonada: exigeCs,
                TemRamalMaquinaLavar: temMaquinaLavar);
        }
    }
}
