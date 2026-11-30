using BahrHidro.Core.Routing;
using Xunit;

namespace BahrHidro.Tests;

/// <summary>
/// v6.3 — traçado "de projetista" (plantas reais): aparelhos geminados dividem a prumada com tê passante, cada ponto sai
/// perpendicular da parede (sem deslizar à frente dela), ponto de espera na face da parede, prumada nunca no vão de porta/janela,
/// ramal nunca cortando vão, água quente sem colidir com a fria, registro de gaveta a 1,80 m.
/// </summary>
public class TracadoProjetistaV63Tests
{
    private static ParedeCena W(string id, double x1, double y1, double x2, double y2) => new(id, x1, y1, x2, y2, 0.12, 0, 2.7);
    private static readonly PontoCaixaAgua Caixa = new(1.0, -0.8, 3.2, OrigemPontoCaixa.PontoClicado);
    private static List<ParedeCena> Paredes() => new() { W("comum", 0, 0, 0, 3), W("sul", -1.5, 0, 1.5, 0), W("norte", -1.5, 3, 1.5, 3) };

    /// <summary>Planta da 1ª imagem do usuário: dois vasos e duas cubas, um de cada lado da parede comum.</summary>
    private static CenaHidraulica VasosECubasGeminados() => new(new List<AparelhoCena>
    {
        new("v1", "Vaso 01", "Bacia sanitária com caixa acoplada", -0.25, 1.0, 0, 0.30, -1, 0, 0.3),
        new("v2", "Vaso 02", "Bacia sanitária com caixa acoplada", 0.25, 1.0, 0, 0.30, 1, 0, 0.3),
        new("l1", "Cuba 01", "Lavatório", -0.25, 2.0, 0, 0.60, -1, 0, 0.3),
        new("l2", "Cuba 02", "Lavatório", 0.25, 2.0, 0, 0.60, 1, 0, 0.3),
    }, Paredes(), new List<ObstaculoCena>(), 0, 2.7);

    /// <summary>Planta da 2ª imagem: um chuveiro de cada lado da parede.</summary>
    private static CenaHidraulica ChuveirosGeminados() => new(new List<AparelhoCena>
    {
        new("c1", "Chuveiro 01", "Chuveiro", -0.25, 1.5, 0, 2.10, -1, 0, 0.4),
        new("c2", "Chuveiro 02", "Chuveiro", 0.25, 1.5, 0, 2.10, 1, 0, 0.4),
    }, Paredes(), new List<ObstaculoCena>(), 0, 2.7);

    private static bool Igual(Ponto3 a, Ponto3 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(a.Z - b.Z) < 1e-6;
    private static bool Vertical(Ponto3 a, Ponto3 b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Z - b.Z) > 1e-9;

    [Theory]
    [InlineData("vasos")]
    [InlineData("chuveiros")]
    public void Geminados_Cada_Ponto_Sai_Reto_Da_Parede_Sem_Curva_Extra(string qual)
    {
        var cena = qual == "vasos" ? VasosECubasGeminados() : ChuveirosGeminados();
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });
        var falhas = AuditorPlanoTracado.Auditar(r.Plano);
        Assert.True(falhas.Count == 0, string.Join("\n", falhas.Select(f => f.Mensagem)));

        foreach (var a in cena.Aparelhos)
        {
            var s = Assert.Single(r.Plano.Segmentos, x => x.AparelhoId == a.Id);
            Assert.Equal(s.Pontos[0].Y, s.Pontos[1].Y, 6);                       // 1ª perna reta, perpendicular à parede: nada desliza à frente dela
            Assert.Equal(s.Pontos[0].Z, s.Pontos[1].Z, 6);
            Assert.Equal(a.X, s.Pontos[0].X, 6);                                 // o ponto fica na posição do aparelho (±7,5 cm ao longo da parede)
            Assert.InRange(Math.Abs(a.Y - s.Pontos[0].Y), 0, 0.08);
            Assert.Equal(0.0, s.Pontos[1].X, 6);                                 // e entra perpendicular até o eixo
            Assert.True(s.Pontos.Count == 2 ? r.Plano.PontosDeTe.Any(t => Igual(t, s.Pontos[1])) : s.Pontos.Count <= 3,
                $"'{s.Rotulo}': no máximo uma curva (fim do ramal) depois do ponto");
        }
    }

    [Fact]
    public void Banheiro_Tem_Ramal_Baixo_E_Chuveiros_Geminados_Sobem_Por_Uma_Prumada_So()
    {
        // padrão da prancha (I.S.1/I.S.2): ramal a ~0,30 m dentro da parede; os chuveiros sobem dele (registro a 1,10 m no caminho)
        var r = GeradorTracadoMultiPiso.Gerar(ChuveirosGeminados(), new OpcoesMultiPiso { Caixa = Caixa });
        Assert.Equal(0.30, r.Pavimentos[0].CotaRamalM, 6);
        var verticaisChuveiro = r.Plano.Segmentos.Where(s => s.Rotulo.StartsWith("Piso", StringComparison.Ordinal))
            .SelectMany(s => Enumerable.Range(1, s.Pontos.Count - 1).Select(i => (s.Pontos[i - 1], s.Pontos[i])))
            .Where(t => Vertical(t.Item1, t.Item2)).Select(t => (Math.Round(t.Item1.X, 3), Math.Round(t.Item1.Y, 3))).Distinct().ToList();
        Assert.Single(verticaisChuveiro);                                          // uma prumada para os dois chuveiros
        Assert.Contains(r.Plano.PontosDeTe, t => Math.Abs(t.Z - 2.10) < 1e-6);   // tê passante a 2,10 m
        Assert.Empty(AuditorPlanoTracado.Auditar(r.Plano));
    }

    [Fact]
    public void Aparelho_Longe_Da_Parede_Tem_Ponto_De_Espera_Na_Face_E_Nao_No_Meio_Do_Ambiente()
    {
        // ponto de inserção no meio da bacia (0,45 m da parede): o tubo termina na face da parede, como num executivo
        var cena = new CenaHidraulica(new List<AparelhoCena> { new("v", "Vaso", "Bacia sanitária com caixa acoplada", 0.45, 1.0, 0, 0.30, 1, 0, 0.3) },
            Paredes(), new List<ObstaculoCena>(), 0, 2.7);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa });
        var s = r.Plano.Segmentos.Single(x => x.AparelhoId == "v");
        Assert.Equal(0.06 + 0.02, s.Pontos[0].X, 6);                              // meia espessura (0,06) + 2 cm
        Assert.Equal(1.0, s.Pontos[0].Y, 6);
    }

    [Fact]
    public void Prumada_Nunca_Desce_No_Vao_Da_Janela_Sobre_A_Pia()
    {
        // pia sob a janela (vão de 1,10 a 2,10 m) e ramal pelo forro (2,40 m): a descida passa AO LADO da janela
        var janela = new ObstaculoCena("Porta/Janela", -0.06, 0.06, 0.80, 1.60, 1.10, 2.10);
        var cena = new CenaHidraulica(new List<AparelhoCena> { new("p", "Pia", "Pia de cozinha", 0.25, 1.20, 0, 1.00, 1, 0, 0.7) },
            Paredes(), new List<ObstaculoCena> { janela }, 0, 2.7);
        var op = new OpcoesTracadoAF { Cotas = new OpcoesCotas { Modo = ModoPlanoRamal.AlturaFixa, AlturaRamalM = 2.40 } };
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = Caixa, Af = op });
        foreach (var s in r.Plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
                Assert.False(CortaCaixa(s.Pontos[i - 1], s.Pontos[i], janela), $"'{s.Rotulo}' passa pelo vão da janela");
        Assert.Contains(r.Plano.Alertas, a => a.Contains("vão"));
    }

    [Fact]
    public void Ramal_Nunca_Corta_O_Vao_Da_Porta()
    {
        // porta na parede sul entre x = 0,3 e 1,1; lavatório de um lado da porta e chuveiro do outro, ramal a 0,60 m
        var porta = new ObstaculoCena("Porta/Janela", 0.30, 1.10, -0.06, 0.06, 0.0, 2.10);
        var cena = new CenaHidraulica(new List<AparelhoCena>
        {
            new("l", "Lavatório", "Lavatório", 0.15, 0.25, 0, 0.60, 0, 1, 0.3),
            new("c", "Chuveiro", "Chuveiro", 1.30, 0.25, 0, 2.10, 0, 1, 0.4),
        }, new List<ParedeCena> { W("sul", -1.5, 0, 1.5, 0), W("leste", 1.5, 0, 1.5, 3), W("oeste", -1.5, 0, -1.5, 3), W("norte", -1.5, 3, 1.5, 3) },
            new List<ObstaculoCena> { porta }, 0, 2.7);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(-1.0, 1.5, 3.2, OrigemPontoCaixa.PontoClicado) });
        foreach (var s in r.Plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
                Assert.False(CortaCaixa(s.Pontos[i - 1], s.Pontos[i], porta), $"'{s.Rotulo}' corta o vão da porta");
    }

    [Fact]
    public void Agua_Quente_Nao_Colide_Com_Agua_Fria_No_Banheiro()
    {
        // misturadores: quente à esquerda, fria à direita (conectores reais a 0,10 m um do outro)
        var paredes = new List<ParedeCena> { W("sul", 0, 0, 4, 0), W("oeste", 0, 0, 0, 3) };
        var fria = new CenaHidraulica(new List<AparelhoCena>
        {
            new("lf", "Lavatório", "Lavatório", 1.05, 0.20, 0, 0.60, 0, 1, 0.3),
            new("cf", "Chuveiro", "Chuveiro", 2.55, 0.20, 0, 2.10, 0, 1, 0.4),
            new("v", "Vaso", "Bacia sanitária com caixa acoplada", 3.40, 0.20, 0, 0.30, 0, 1, 0.3),
        }, paredes, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Coluna AF", 0.30, 0.0, 0.60, 1, 0));
        var quente = new CenaHidraulica(new List<AparelhoCena>
        {
            new("lq", "Lavatório", "Lavatório", 0.95, 0.20, 0, 0.60, 0, 1, 0.3),
            new("cq", "Chuveiro", "Chuveiro", 2.45, 0.20, 0, 2.10, 0, 1, 0.4),
        }, paredes, new List<ObstaculoCena>(), 0, 2.7, new OrigemCena("Aquecedor", 0.30, 0.0, 0.65, 1, 0));
        var af = GeradorTracadoAguaFria.Gerar(fria);
        var aq = GeradorTracadoAguaFria.Gerar(quente, new OpcoesTracadoAF { Sistema = "Água Quente", OffsetLateralM = 0.05, OffsetCotaM = 0.05 });
        var conflitos = VerificadorColisoes.Verificar(af.Segmentos.Concat(aq.Segmentos).ToList()).Where(c => c.Tipo == TipoConflito.SistemasDiferentes).ToList();
        Assert.True(conflitos.Count == 0, string.Join("\n", conflitos.Select(c => $"{c.RotuloA} x {c.RotuloB}: {c.DistanciaLivreM:F3} m")));
        // a água quente corre dentro da parede (no máximo 5 cm à frente do eixo, que é a face de uma parede de 12 cm)
        Assert.All(aq.Segmentos.Where(s => s.AparelhoId == null).SelectMany(s => s.Pontos).Where(p => p.Y > 0.0 + 1e-6 && p.Y < 0.15), p => Assert.True(p.Y <= 0.05 + 1e-6));
    }

    [Fact]
    public void Registro_De_Gaveta_Do_Banheiro_Fica_Na_Descida_Logo_Acima_Do_Ramal()
    {
        // padrão da prancha (I.S.1/I.S.2): RG 3/4" na descida, logo acima do ramal, sob o lavatório
        var r = GeradorTracadoMultiPiso.Gerar(VasosECubasGeminados(), new OpcoesMultiPiso { Caixa = Caixa });
        var reg = Assert.Single(r.Plano.Registros, g => g.Rotulo.StartsWith("Registro de gaveta - Coluna", StringComparison.Ordinal));
        Assert.Equal(r.Pavimentos[0].CotaRamalM + 0.15, reg.Ponto.Z, 6);
    }

    [Fact]
    public void Registro_De_Gaveta_Da_Lavanderia_Fica_A_180m_Na_Descida()
    {
        var cena = new CenaHidraulica(new List<AparelhoCena>
        {
            new("tq", "Tanque", "Tanque", 0.80, 0.25, 0, 1.00, 0, 1, 0.7),
            new("mlr", "Máquina de lavar", "Máquina de lavar roupa", 1.60, 0.25, 0, 0.90, 0, 1, 1.0),
        }, new List<ParedeCena> { W("sul", 0, 0, 3, 0), W("oeste", 0, 0, 0, 3) }, new List<ObstaculoCena>(), 0, 2.7);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(2.5, 1.5, 3.2, OrigemPontoCaixa.PontoClicado) });
        var reg = Assert.Single(r.Plano.Registros, g => g.Rotulo.StartsWith("Registro de gaveta - Coluna", StringComparison.Ordinal));
        Assert.Equal(1.80, reg.Ponto.Z, 6);
        // pontos altos: o ramal fica perto deles (descidas zero ou ≥ 0,15 m), não desce ao ramal baixo de 0,60 m para subir de volta
        Assert.InRange(r.Pavimentos[0].CotaRamalM, 0.70, 0.90 + 1e-9);
    }

    [Fact]
    public void Cada_Ambiente_Tem_A_Sua_Descida()
    {
        // banheiro e lavanderia a 4 m um do outro no mesmo pavimento: duas descidas do barrilete, cada uma com o seu registro
        var cena = new CenaHidraulica(new List<AparelhoCena>
        {
            new("l", "Lavatório", "Lavatório", 0.60, 0.25, 0, 0.60, 0, 1, 0.3),
            new("v", "Vaso", "Bacia sanitária com caixa acoplada", 1.30, 0.25, 0, 0.30, 0, 1, 0.3),
            new("tq", "Tanque", "Tanque", 5.40, 0.25, 0, 1.00, 0, 1, 0.7),
        }, new List<ParedeCena> { W("sul", 0, 0, 7, 0) }, new List<ObstaculoCena>(), 0, 2.7);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(3.0, 2.0, 3.2, OrigemPontoCaixa.PontoClicado) });
        Assert.Equal(2, r.Plano.Segmentos.Count(s => s.Rotulo.StartsWith("Coluna AF", StringComparison.Ordinal)));
        Assert.Equal(2, r.Plano.Registros.Count(g => g.Rotulo.StartsWith("Registro de gaveta - Coluna", StringComparison.Ordinal)));
        Assert.Single(r.Pavimentos);
        Assert.Empty(AuditorPlanoTracado.Auditar(r.Plano));
    }

    [Fact]
    public void Cozinha_E_Area_De_Servico_Plano_Integro_Sem_Pedaco_Curto()
    {
        // cozinha (pia sob a janela) e área de serviço (tanque + máquina) separadas por parede; caixa sobre a área de serviço
        var paredes = new List<ParedeCena> { W("sul", 0, 0, 5, 0), W("norte", 0, 3, 5, 3), W("meio", 2.8, 0, 2.8, 3), W("oeste", 0, 0, 0, 3), W("leste", 5, 0, 5, 3) };
        var janela = new ObstaculoCena("Porta/Janela", 1.00, 1.80, -0.06, 0.06, 1.20, 2.10);
        var porta = new ObstaculoCena("Porta/Janela", 2.74, 2.86, 1.80, 2.60, 0.0, 2.10);
        var cena = new CenaHidraulica(new List<AparelhoCena>
        {
            new("pia", "Pia", "Pia de cozinha", 1.40, 0.25, 0, 1.10, 0, 1, 0.7),
            new("tq", "Tanque", "Tanque", 3.40, 0.25, 0, 1.00, 0, 1, 0.7),
            new("mlr", "Máquina de lavar", "Máquina de lavar roupa", 4.30, 0.25, 0, 0.90, 0, 1, 1.0),
        }, paredes, new List<ObstaculoCena> { janela, porta }, 0, 2.7);
        var r = GeradorTracadoMultiPiso.Gerar(cena, new OpcoesMultiPiso { Caixa = new PontoCaixaAgua(4.0, 2.0, 3.2, OrigemPontoCaixa.PontoClicado) });
        var falhas = AuditorPlanoTracado.Auditar(r.Plano);
        Assert.True(falhas.Count == 0, string.Join("\n", falhas.Select(f => f.Mensagem)));
        Assert.DoesNotContain(r.Plano.Alertas, a => a.Contains("sem caminho livre"));
        foreach (var s in r.Plano.Segmentos)
            for (int i = 1; i < s.Pontos.Count; i++)
            {
                Assert.False(CortaCaixa(s.Pontos[i - 1], s.Pontos[i], janela), $"'{s.Rotulo}' passa pelo vão da janela");
                Assert.False(CortaCaixa(s.Pontos[i - 1], s.Pontos[i], porta), $"'{s.Rotulo}' passa pelo vão da porta");
            }
    }

    private static bool CortaCaixa(Ponto3 a, Ponto3 b, ObstaculoCena o)
    {
        for (int i = 0; i <= 100; i++)
        {
            double t = i / 100.0, x = a.X + (b.X - a.X) * t, y = a.Y + (b.Y - a.Y) * t, z = a.Z + (b.Z - a.Z) * t;
            if (x > o.MinX + 1e-6 && x < o.MaxX - 1e-6 && y > o.MinY + 1e-6 && y < o.MaxY - 1e-6 && z > o.MinZ + 1e-6 && z < o.MaxZ - 1e-6) return true;
        }
        return false;
    }
}
