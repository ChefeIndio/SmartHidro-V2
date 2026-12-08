using System;
using System.Collections.Generic;

namespace BahrHidro.Core.Routing
{
    // DTOs puros da "cena" hidráulica: o Extrator (BahrHidro.Revit) preenche, o Cérebro (este namespace) decide.
    // Tudo em METROS, no sistema de coordenadas do projeto (X/Y/Z). Nenhum tipo do Revit aparece aqui.

    public sealed record Ponto3(double X, double Y, double Z);

    /// <summary>Ponto de consumo. (X,Y) = posição do aparelho; Dir = sentido da parede PARA o ambiente (horizontal). Atenção: o conector da família aponta no sentido OPOSTO (do aparelho para a parede).</summary>
    public sealed record AparelhoCena(
        string Id, string Nome, string Categoria,
        double X, double Y, double CotaPisoM, double AlturaPontoM,
        double DirX, double DirY, double Peso = 1.0, double DiametroMm = 25.0)
    {
        public double CotaPontoM => CotaPisoM + AlturaPontoM;
    }

    /// <summary>Eixo de uma parede (planta) com espessura e faixa de cotas.</summary>
    public sealed record ParedeCena(string Id, double X1, double Y1, double X2, double Y2, double EspessuraM, double ZMinM, double ZMaxM)
    {
        public double Comprimento => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
    }

    /// <summary>
    /// Ambiente (Room do Revit) em planta, em metros. <c>Externo</c> = área que não recebe tubulação embutida (projeção de cobertura, jardim…).
    /// Contorno na face acabada das paredes, polígono fechado sem repetir o 1º ponto.
    /// <c>Hidraulico</c> = o ambiente tem aparelho no seu pavimento (<see cref="GeometriaAmbiente.MarcarHidraulicos"/>); padrão true = não julga (compatível com cenas sem marcação).
    /// </summary>
    public sealed record AmbienteCena(string Nome, IReadOnlyList<(double X, double Y)> Contorno, bool Externo, double ZMinM, double ZMaxM, bool Hidraulico = true);

    /// <summary>Caixa alinhada aos eixos do projeto: porta, janela, pilar, viga, perfil de steel frame, duto.</summary>
    public sealed record ObstaculoCena(string Categoria, double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ);

    /// <summary>Origem do suprimento (reservatório, hidrômetro, aquecedor). Dir = saída horizontal do conector.</summary>
    public sealed record OrigemCena(string Nome, double X, double Y, double Z, double DirX, double DirY);

    /// <remarks>
    /// <c>RedesExistentes</c>: tubos de OUTROS sistemas já presentes no modelo (ex.: água fria ao traçar a quente), em metros. O gerador
    /// escalona cotas e afastamentos para não interceptá-los (<see cref="CoordenadorSistemasParede"/>).
    /// </remarks>
    public sealed record CenaHidraulica(
        IReadOnlyList<AparelhoCena> Aparelhos,
        IReadOnlyList<ParedeCena> Paredes,
        IReadOnlyList<ObstaculoCena> Obstaculos,
        double CotaPisoM,
        double? CotaForroM = null,
        OrigemCena? Origem = null,
        IReadOnlyList<SegmentoTracado>? RedesExistentes = null,
        IReadOnlyList<AmbienteCena>? Ambientes = null);

    /// <summary>Trecho a criar no modelo: polilinha 3D ortogonal (ou com 45° no esgoto), um diâmetro, um sistema.</summary>
    public sealed record SegmentoTracado(
        string Rotulo, string Sistema, double DiametroMm, double CaimentoPercent,
        IReadOnlyList<Ponto3> Pontos, string? AparelhoId = null);

    /// <summary>Resultado do Cérebro e única entrada do Construtor (Revit).</summary>
    /// <summary>Caixa sifonada: o Construtor insere a família no Topo e liga as entradas/saída nos pontos dados.</summary>
    public sealed record CaixaSifonadaPlano(string Id, Ponto3 Topo, Ponto3 Entrada, Ponto3 Saida, double DnSaidaMm, IReadOnlyList<string> AparelhoIds);

    /// <summary>Registro a inserir no tubo: Tipo = "gaveta" ou "pressao". AparelhoId liga o registro à coluna exclusiva do aparelho.</summary>
    public sealed record RegistroPlano(string Rotulo, string Tipo, Ponto3 Ponto, string? AparelhoId = null);

    public sealed record PlanoDeTracado(IReadOnlyList<SegmentoTracado> Segmentos, IReadOnlyList<string> Alertas, IReadOnlyList<Ponto3>? Tes = null, IReadOnlyList<CaixaSifonadaPlano>? Caixas = null, IReadOnlyList<RegistroPlano>? RegistrosAuto = null)
    {
        /// <summary>Pontos onde três trechos se encontram (tê): o Construtor cria o tê aqui.</summary>
        public IReadOnlyList<Ponto3> PontosDeTe => Tes ?? Array.Empty<Ponto3>();
        public IReadOnlyList<RegistroPlano> Registros => RegistrosAuto ?? Array.Empty<RegistroPlano>();
        public IReadOnlyList<CaixaSifonadaPlano> CaixasSifonadas => Caixas ?? Array.Empty<CaixaSifonadaPlano>();
        public double ComprimentoTotalM
        {
            get
            {
                double t = 0;
                foreach (var s in Segmentos)
                    for (int i = 1; i < s.Pontos.Count; i++)
                    {
                        var a = s.Pontos[i - 1]; var b = s.Pontos[i];
                        t += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));
                    }
                return t;
            }
        }
    }
}
