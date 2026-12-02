using System;
using System.Collections.Generic;
using System.Linq;

namespace BahrHidro.Core.Hydraulic.Pumping
{
    public enum FuncaoBomba
    {
        PressurizadorRede,
        BombaRecalque
    }

    public enum StatusAtendimentoBomba
    {
        DispensadaGravidade,
        AtendeComFolga,
        Atende,
        Subdimensionada
    }

    public sealed record BombaComercialSpec(
        string Id,
        string Marca,
        string Modelo,
        FuncaoBomba Funcao,
        double PotenciaCv,
        double PotenciaWatts,
        string Tensao,
        double VazaoNominalLps,
        double AmtNominalMca,
        double AmtMaximaMca,
        double RendimentoPercent,
        string DescricaoAplicacao,
        bool EhManual = false)
    {
        public double VazaoNominalM3h => Math.Round(VazaoNominalLps * 3.6, 2);
        public string NomeExibicao => EhManual
            ? "Personalizada (Manual)"
            : $"{Marca} {Modelo} ({PotenciaCv:0.##} CV | {Tensao} | até {VazaoNominalM3h:0.##} m³/h | {AmtMaximaMca:0.#} m.c.a.)";
    }

    public sealed record ValidacaoBombaResult(
        StatusAtendimentoBomba Status,
        string BadgeTexto,
        string MensagemDetalhada,
        double VazaoProjetoLps,
        double AmtExigidaMca,
        double PotenciaHidraulicaNecessariaCv,
        double RendimentoAplicadoPercent);

    /// <summary>
    /// Catálogo comercial pré-cadastrado e validador isolado para seleção de pressurizadores e bombas de recalque.
    /// </summary>
    public static class CatalogoBombas
    {
        private static readonly IReadOnlyList<BombaComercialSpec> Catalogo = new List<BombaComercialSpec>
        {
            // Pressurizadores de Rede
            new("GRUNDFOS_SCALA2", "Grundfos", "Scala2", FuncaoBomba.PressurizadorRede,
                0.75, 550, "220V", 1.00, 27.0, 45.0, 68.0,
                "Pressurizador com inversor de frequência e pressão constante; baixo ruído."),
            new("GRUNDFOS_CMB", "Grundfos", "CMB 3-37", FuncaoBomba.PressurizadorRede,
                0.50, 370, "220V", 0.83, 24.0, 37.0, 65.0,
                "Pressurizador compacto multiestágio para residências de médio/alto padrão."),
            new("ROWA_TANGO", "Rowa", "Tango Press 20", FuncaoBomba.PressurizadorRede,
                0.33, 250, "127V/220V", 0.75, 14.0, 20.0, 60.0,
                "Rotor úmido silencioso com fluxostato automático."),
            new("ROWA_PRESS", "Rowa", "Press 26", FuncaoBomba.PressurizadorRede,
                0.50, 370, "220V", 1.10, 19.0, 26.0, 62.0,
                "Pressurizador silencioso para redes com múltiplos pontos simultâneos."),
            new("KOMECO_TP40", "Komeco", "TP 40 G3", FuncaoBomba.PressurizadorRede,
                0.33, 250, "127V/220V", 0.67, 12.0, 18.0, 58.0,
                "Pressurizador residencial compacto com controle por fluxostato."),
            new("KOMECO_TP80", "Komeco", "TP 80 G3", FuncaoBomba.PressurizadorRede,
                0.50, 370, "220V", 0.95, 18.0, 25.0, 62.0,
                "Pressurizador de maior vazão para residências com 2 a 4 banheiros."),
            new("SYLLENT_LSF", "Syllent", "AQQA MB71E0050 (Silenciosa LSF)", FuncaoBomba.PressurizadorRede,
                0.50, 370, "127V/220V", 0.85, 18.0, 26.0, 64.0,
                "Linha ultrassilenciosa blindada, ideal para estruturas Light Steel Framing."),
            new("TEXIUS_TBH30", "Texius", "TBH-30", FuncaoBomba.PressurizadorRede,
                0.50, 370, "127V/220V", 0.80, 16.0, 24.0, 60.0,
                "Pressurizador residencial com proteção contra funcionamento a seco."),
            new("LORENZETTI_PL20", "Lorenzetti", "PL 20", FuncaoBomba.PressurizadorRede,
                0.35, 260, "127V/220V", 0.65, 12.0, 18.0, 56.0,
                "Pressurizador econômico para pequenos ramais e duchas."),
            new("LORENZETTI_PL400P", "Lorenzetti", "PL 400P", FuncaoBomba.PressurizadorRede,
                0.55, 400, "127V/220V", 0.90, 20.0, 30.0, 61.0,
                "Pressurizador periférico automático para redes residenciais."),

            // Bombas de Recalque / Centrífugas (1/2 CV, 3/4 CV, 1 CV, 1,5 CV)
            new("SCHNEIDER_050", "Schneider", "BC-91S 1/2 CV", FuncaoBomba.BombaRecalque,
                0.50, 370, "127V/220V", 1.10, 16.0, 24.0, 58.0,
                "Motobomba centrífuga de recalque 1/2 CV para pequenas elevações."),
            new("SCHNEIDER_075", "Schneider", "BC-91S 3/4 CV", FuncaoBomba.BombaRecalque,
                0.75, 550, "127V/220V", 1.50, 20.0, 28.0, 62.0,
                "Motobomba centrífuga de recalque 3/4 CV para edificações de até 3 pavimentos."),
            new("SCHNEIDER_100", "Schneider", "BC-92R 1 CV", FuncaoBomba.BombaRecalque,
                1.00, 736, "127V/220V", 1.90, 24.0, 33.0, 65.0,
                "Motobomba centrífuga de recalque 1 CV para prédios residenciais/comerciais."),
            new("SCHNEIDER_150", "Schneider", "BC-92R 1,5 CV", FuncaoBomba.BombaRecalque,
                1.50, 1100, "220V", 2.40, 28.0, 38.0, 68.0,
                "Motobomba centrífuga de recalque 1,5 CV para grandes vazões ou alturas."),

            new("DANCOR_050", "Dancor", "CAM-W6 1/2 CV", FuncaoBomba.BombaRecalque,
                0.50, 370, "127V/220V", 1.05, 15.0, 22.0, 56.0,
                "Motobomba centrífuga Dancor 1/2 CV para recalque cisterna-caixa."),
            new("DANCOR_075", "Dancor", "CAM-W6 3/4 CV", FuncaoBomba.BombaRecalque,
                0.75, 550, "127V/220V", 1.45, 19.0, 27.0, 60.0,
                "Motobomba centrífuga Dancor 3/4 CV."),
            new("DANCOR_100", "Dancor", "CAM-W6 1 CV", FuncaoBomba.BombaRecalque,
                1.00, 736, "127V/220V", 1.85, 23.0, 32.0, 63.0,
                "Motobomba centrífuga Dancor 1 CV."),
            new("DANCOR_150", "Dancor", "CAM-W6 1,5 CV", FuncaoBomba.BombaRecalque,
                1.50, 1100, "220V", 2.35, 27.0, 37.0, 66.0,
                "Motobomba centrífuga Dancor 1,5 CV."),

            new("THEBE_050", "Thebe", "P-15 1/2 CV", FuncaoBomba.BombaRecalque,
                0.50, 370, "127V/220V", 1.00, 16.0, 23.0, 57.0,
                "Motobomba centrífuga Thebe 1/2 CV."),
            new("THEBE_075", "Thebe", "P-15 3/4 CV", FuncaoBomba.BombaRecalque,
                0.75, 550, "127V/220V", 1.40, 20.0, 28.0, 61.0,
                "Motobomba centrífuga Thebe 3/4 CV."),
            new("THEBE_100", "Thebe", "P-15 1 CV", FuncaoBomba.BombaRecalque,
                1.00, 736, "127V/220V", 1.80, 24.0, 33.0, 64.0,
                "Motobomba centrífuga Thebe 1 CV."),
            new("THEBE_150", "Thebe", "P-16 1,5 CV", FuncaoBomba.BombaRecalque,
                1.50, 1100, "220V", 2.30, 29.0, 39.0, 67.0,
                "Motobomba centrífuga Thebe 1,5 CV.")
        };

        public static IReadOnlyList<BombaComercialSpec> ObterTodas() => Catalogo;

        public static IReadOnlyList<BombaComercialSpec> ObterPorFuncao(FuncaoBomba funcao)
            => Catalogo.Where(b => b.Funcao == funcao).ToList();

        public static BombaComercialSpec CriarManual(
            FuncaoBomba funcao,
            double potenciaCv,
            string tensao,
            double vazaoNominalLps,
            double amtMaximaMca,
            double rendimentoPercent)
        {
            if (potenciaCv <= 0)
                throw new ArgumentOutOfRangeException(nameof(potenciaCv), "A potência do motor deve ser maior que zero.");
            if (string.IsNullOrWhiteSpace(tensao))
                throw new ArgumentException("Informe a tensão do motor (127V ou 220V).", nameof(tensao));
            if (vazaoNominalLps <= 0)
                throw new ArgumentOutOfRangeException(nameof(vazaoNominalLps), "A vazão nominal deve ser maior que zero.");
            if (amtMaximaMca <= 0)
                throw new ArgumentOutOfRangeException(nameof(amtMaximaMca), "A AMT máxima deve ser maior que zero.");
            if (rendimentoPercent <= 0 || rendimentoPercent > 100)
                throw new ArgumentOutOfRangeException(nameof(rendimentoPercent), "O rendimento deve estar entre 1% e 100%.");

            return new BombaComercialSpec(
                Id: "MANUAL",
                Marca: "Personalizada",
                Modelo: $"Manual ({potenciaCv:0.##} CV)",
                Funcao: funcao,
                PotenciaCv: potenciaCv,
                PotenciaWatts: Math.Round(potenciaCv * 735.5, 0),
                Tensao: tensao.Trim(),
                VazaoNominalLps: vazaoNominalLps,
                AmtNominalMca: Math.Round(amtMaximaMca * 0.75, 2),
                AmtMaximaMca: amtMaximaMca,
                RendimentoPercent: rendimentoPercent,
                DescricaoAplicacao: "Equipamento configurado manualmente pelo projetista.",
                EhManual: true);
        }

        public static (double VazaoRecalqueLps, double AmtRecalqueMca) CalcularParametrosRecalque(
            double volumeReservatorioSuperiorLitros,
            double desnivelGeometricoM,
            double perdasCargaEstimadasMca)
        {
            if (volumeReservatorioSuperiorLitros <= 0)
                throw new ArgumentOutOfRangeException(nameof(volumeReservatorioSuperiorLitros), "O volume do reservatório superior deve ser maior que zero.");
            if (desnivelGeometricoM < 0)
                throw new ArgumentOutOfRangeException(nameof(desnivelGeometricoM), "O desnível geométrico não pode ser negativo.");
            if (perdasCargaEstimadasMca < 0)
                throw new ArgumentOutOfRangeException(nameof(perdasCargaEstimadasMca), "As perdas de carga não podem ser negativas.");

            // Critério NBR 5626: recalque mínimo de 15% do consumo diário por hora (~4 a 5 horas de operação/dia)
            double vazaoLps = Math.Max(0.40, (volumeReservatorioSuperiorLitros / (4.0 * 3600.0)));
            double amtMca = desnivelGeometricoM + perdasCargaEstimadasMca;
            return (Math.Round(vazaoLps, 3), Math.Round(amtMca, 2));
        }

        public static ValidacaoBombaResult AvaliarAtendimento(
            BombaComercialSpec bomba,
            double vazaoProjetoLps,
            double amtExigidaMca)
        {
            ArgumentNullException.ThrowIfNull(bomba);

            double rendimentoFracao = Math.Clamp(bomba.RendimentoPercent / 100.0, 0.05, 1.0);

            if (vazaoProjetoLps <= 0 || amtExigidaMca <= 0)
            {
                return new ValidacaoBombaResult(
                    StatusAtendimentoBomba.DispensadaGravidade,
                    "DISPENSADA (GRAVIDADE)",
                    "O sistema atende por gravidade com a pressão atual; o equipamento selecionado é opcional.",
                    vazaoProjetoLps,
                    amtExigidaMca,
                    0.0,
                    bomba.RendimentoPercent);
            }

            // P_cv = (Q[L/s] * AMT[m]) / (75 * eta)
            double potNecessariaCv = (vazaoProjetoLps * amtExigidaMca) / (75.0 * rendimentoFracao);

            bool vazaoOk = bomba.VazaoNominalLps >= vazaoProjetoLps;
            bool amtOk = bomba.AmtMaximaMca >= amtExigidaMca;
            bool potenciaOk = bomba.PotenciaCv >= potNecessariaCv;

            if (!vazaoOk || !amtOk || !potenciaOk)
            {
                var motivos = new List<string>();
                if (!vazaoOk)
                    motivos.Add($"vazão nominal ({bomba.VazaoNominalLps:F2} L/s) < exigida ({vazaoProjetoLps:F2} L/s)");
                if (!amtOk)
                    motivos.Add($"AMT máxima ({bomba.AmtMaximaMca:F2} m.c.a.) < exigida ({amtExigidaMca:F2} m.c.a.)");
                if (!potenciaOk)
                    motivos.Add($"potência ({bomba.PotenciaCv:F2} CV) < necessária ({potNecessariaCv:F2} CV com η={bomba.RendimentoPercent:F0}%)");

                return new ValidacaoBombaResult(
                    StatusAtendimentoBomba.Subdimensionada,
                    "SUBDIMENSIONADA",
                    $"O modelo {bomba.Marca} {bomba.Modelo} NÃO atende ao ponto de projeto: {string.Join("; ", motivos)}.",
                    vazaoProjetoLps,
                    amtExigidaMca,
                    Math.Round(potNecessariaCv, 2),
                    bomba.RendimentoPercent);
            }

            bool comFolga = bomba.VazaoNominalLps >= vazaoProjetoLps * 1.15 &&
                            bomba.AmtMaximaMca >= amtExigidaMca * 1.15 &&
                            bomba.AmtNominalMca >= amtExigidaMca;

            if (comFolga)
            {
                return new ValidacaoBombaResult(
                    StatusAtendimentoBomba.AtendeComFolga,
                    "ATENDE COM FOLGA",
                    $"{bomba.Marca} {bomba.Modelo} ({bomba.PotenciaCv:0.##} CV, η={bomba.RendimentoPercent:F0}%) atende com folga de vazão ({bomba.VazaoNominalLps:F2} ≥ {vazaoProjetoLps:F2} L/s) e AMT ({bomba.AmtNominalMca:F1}–{bomba.AmtMaximaMca:F1} ≥ {amtExigidaMca:F2} m.c.a.).",
                    vazaoProjetoLps,
                    amtExigidaMca,
                    Math.Round(potNecessariaCv, 2),
                    bomba.RendimentoPercent);
            }

            return new ValidacaoBombaResult(
                StatusAtendimentoBomba.Atende,
                "ATENDE",
                $"{bomba.Marca} {bomba.Modelo} ({bomba.PotenciaCv:0.##} CV, η={bomba.RendimentoPercent:F0}%) atende aos requisitos do ponto de projeto ({bomba.VazaoNominalLps:F2} L/s e AMT máx. {bomba.AmtMaximaMca:F1} m.c.a.).",
                vazaoProjetoLps,
                amtExigidaMca,
                Math.Round(potNecessariaCv, 2),
                bomba.RendimentoPercent);
        }
    }
}
