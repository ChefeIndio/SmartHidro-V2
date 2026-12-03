namespace BahrHidro.Core.Detailing
{
    /// <summary>Retângulo em metros de papel (origem no canto inferior esquerdo da folha).</summary>
    public readonly record struct RetanguloPapel(double X0, double Y0, double X1, double Y1)
    {
        public double Largura => X1 - X0;
        public double Altura => Y1 - Y0;
        public double CentroX => (X0 + X1) / 2.0;
        public double CentroY => (Y0 + Y1) / 2.0;

        /// <summary>true quando as áreas se sobrepõem; folga positiva exige afastamento mínimo (encostar não conta).</summary>
        public bool Intersecta(RetanguloPapel o, double folgaM = 0.0)
            => X0 < o.X1 + folgaM - 1e-9 && o.X0 < X1 + folgaM - 1e-9 && Y0 < o.Y1 + folgaM - 1e-9 && o.Y0 < Y1 + folgaM - 1e-9;

        public bool Contem(RetanguloPapel o, double tolM = 1e-6)
            => o.X0 >= X0 - tolM && o.X1 <= X1 + tolM && o.Y0 >= Y0 - tolM && o.Y1 <= Y1 + tolM;
    }

    /// <summary>
    /// Faixas da folha que o layout não pode ocupar. O selo (SMART FRAME / SMART STEEL FRAMING, HID-01 / "N2") vem da família de
    /// carimbo do template: o código não o escreve nem o move. Só se reserva espaço para ele.
    /// </summary>
    public sealed record ReservaFolha(double MargemM, double SeloDireitaM, double SeloInferiorM)
    {
        /// <summary>Margem 10 mm; faixa direita de 0,17 m (o valor que o código já usava: 0,55 ft). Calibrar conforme o carimbo real.</summary>
        public static ReservaFolha Padrao { get; } = new(0.010, 0.170, 0.0);
    }

    /// <summary>Vista (viewport) a posicionar. Tamanho natural = extensão da vista em metros de modelo (escala 1:1).</summary>
    public sealed record ItemVistaPrancha(string Id, double LarguraModeloM, double AlturaModeloM, int EscalaAtual);

    /// <summary>Tabela a posicionar, com tamanho já medido em metros de papel.</summary>
    public sealed record ItemTabelaPrancha(string Id, double LarguraM, double AlturaM);

    public sealed record VistaPosicionada(string Id, RetanguloPapel Area, int Escala);
    public sealed record TabelaPosicionada(string Id, RetanguloPapel Area, bool ExcedeAlturaDaFolha);

    public sealed record ResultadoLayoutPrancha(
        IReadOnlyList<VistaPosicionada> Vistas,
        IReadOnlyList<TabelaPosicionada> Tabelas,
        RetanguloPapel AreaUtil,
        IReadOnlyList<string> Alertas,
        IReadOnlyList<string>? TabelasExcedentes = null);

    /// <summary>
    /// Posiciona vistas e tabelas na folha sem sobreposição e fora da faixa do selo. Tudo em metros de papel, sem tipos do Revit.
    /// As tabelas ocupam colunas encostadas à direita da área útil; as vistas dividem o que sobra numa grade, cada uma na maior
    /// escala padrão que cabe na célula (nunca maior que o espaço: linhas longas não invadem a folha).
    /// </summary>
    public static class LayoutPrancha
    {
        public const double EspacoEntreItensM = 0.015;
        /// <summary>Altura reservada abaixo de cada vista para o título da viewport.</summary>
        public const double AlturaTituloM = 0.012;
        /// <summary>Largura mínima que as vistas mantêm; tabelas que a tirariam vão para outra folha (<c>TabelasExcedentes</c>).</summary>
        public const double LarguraMinimaVistasM = 0.25;

        public static readonly int[] EscalasPadrao = { 1, 2, 5, 10, 20, 25, 50, 75, 100, 125, 150, 200, 250, 300, 400, 500 };

        public static RetanguloPapel AreaUtil(double larguraFolhaM, double alturaFolhaM, ReservaFolha reserva)
        {
            if (larguraFolhaM <= 0 || alturaFolhaM <= 0) throw new ArgumentOutOfRangeException(nameof(larguraFolhaM), "Folha com dimensão inválida.");
            var r = new RetanguloPapel(
                reserva.MargemM,
                reserva.MargemM + reserva.SeloInferiorM,
                larguraFolhaM - reserva.MargemM - reserva.SeloDireitaM,
                alturaFolhaM - reserva.MargemM);
            if (r.Largura <= 0 || r.Altura <= 0) throw new ArgumentException("A reserva do selo consome toda a folha.", nameof(reserva));
            return r;
        }

        /// <summary>Maior escala (menor denominador) da lista padrão em que a vista cabe na área; null quando nem 1:500 cabe.</summary>
        public static int? EscolherEscala(double larguraModeloM, double alturaModeloM, double larguraDisponivelM, double alturaDisponivelM)
        {
            foreach (int e in EscalasPadrao)
                if (larguraModeloM / e <= larguraDisponivelM + 1e-9 && alturaModeloM / e <= alturaDisponivelM + 1e-9) return e;
            return null;
        }

        public static ResultadoLayoutPrancha Calcular(
            double larguraFolhaM, double alturaFolhaM,
            IReadOnlyList<ItemVistaPrancha> vistas,
            IReadOnlyList<ItemTabelaPrancha> tabelas,
            ReservaFolha? reserva = null)
        {
            var util = AreaUtil(larguraFolhaM, alturaFolhaM, reserva ?? ReservaFolha.Padrao);
            var alertas = new List<string>();

            // 1) Tabelas: colunas à direita; quebra de coluna quando a altura da área útil acaba.
            var tabPos = new List<TabelaPosicionada>();
            double colRight = util.X1, colWidth = 0, y = util.Y1, ocupadoEsquerda = util.X1;
            var colunaAtual = new List<(ItemTabelaPrancha t, double yTop)>();
            var excedentes = new List<string>();
            void FecharColuna()
            {
                if (colunaAtual.Count == 0) return;
                double x0 = colRight - colWidth;
                foreach (var (t, yTop) in colunaAtual)
                {
                    bool excede = t.AlturaM > util.Altura + 1e-9;
                    tabPos.Add(new TabelaPosicionada(t.Id, new RetanguloPapel(x0, yTop - t.AlturaM, x0 + t.LarguraM, yTop), excede));
                    if (excede) alertas.Add($"Tabela '{t.Id}' é mais alta que a folha ({t.AlturaM:0.000} m > {util.Altura:0.000} m): segmentar ou reduzir a tabela.");
                }
                ocupadoEsquerda = x0 - EspacoEntreItensM;
                colRight = x0 - EspacoEntreItensM;
                colunaAtual.Clear(); colWidth = 0; y = util.Y1;
            }
            foreach (var t in tabelas)
            {
                if (t.LarguraM <= 0 || t.AlturaM <= 0) { alertas.Add($"Tabela '{t.Id}' sem tamanho medido: ignorada."); continue; }
                if (colunaAtual.Count > 0 && y - t.AlturaM < util.Y0 - 1e-9) FecharColuna();
                double x0Previsto = colRight - Math.Max(colWidth, t.LarguraM);
                if (vistas.Count > 0 && x0Previsto - EspacoEntreItensM - util.X0 < LarguraMinimaVistasM)
                {
                    excedentes.Add(t.Id);
                    alertas.Add($"Tabela '{t.Id}' não cabe sem espremer as vistas: mover para outra folha.");
                    continue;
                }
                colunaAtual.Add((t, y));
                colWidth = Math.Max(colWidth, t.LarguraM);
                y -= t.AlturaM + EspacoEntreItensM;
            }
            FecharColuna();

            // 2) Vistas: grade na área que sobrou à esquerda das tabelas.
            var areaVistas = new RetanguloPapel(util.X0, util.Y0, tabPos.Count == 0 ? util.X1 : ocupadoEsquerda, util.Y1);
            var vPos = new List<VistaPosicionada>();
            if (vistas.Count > 0)
            {
                var (cols, rows) = MelhorGrade(vistas, areaVistas);
                double cw = (areaVistas.Largura - (cols - 1) * EspacoEntreItensM) / cols;
                double ch = (areaVistas.Altura - (rows - 1) * EspacoEntreItensM) / rows;
                for (int i = 0; i < vistas.Count; i++)
                {
                    var v = vistas[i];
                    int c = i % cols, r = i / cols;
                    double cx0 = areaVistas.X0 + c * (cw + EspacoEntreItensM);
                    double cy1 = areaVistas.Y1 - r * (ch + EspacoEntreItensM);
                    var celula = new RetanguloPapel(cx0, cy1 - ch, cx0 + cw, cy1);
                    double dispH = ch - AlturaTituloM;
                    int? esc = EscolherEscala(v.LarguraModeloM, v.AlturaModeloM, cw, dispH);
                    if (esc == null)
                    {
                        alertas.Add($"Vista '{v.Id}' não cabe nem em 1:{EscalasPadrao[^1]} na célula; mantida a escala atual 1:{v.EscalaAtual}.");
                        esc = v.EscalaAtual;
                    }
                    double w = v.LarguraModeloM / esc.Value, h = v.AlturaModeloM / esc.Value;
                    double cxm = celula.CentroX;
                    double top = celula.Y1;
                    // vista centrada na horizontal da célula, encostada no topo; o título fica abaixo dela
                    vPos.Add(new VistaPosicionada(v.Id, new RetanguloPapel(cxm - w / 2, top - h, cxm + w / 2, top), esc.Value));
                }
            }

            var res = new ResultadoLayoutPrancha(vPos, tabPos, util, alertas, excedentes);
            return res;
        }

        /// <summary>Escolhe colunas x linhas que maximizam a menor ampliação (a vista mais apertada fica o maior possível).</summary>
        private static (int cols, int rows) MelhorGrade(IReadOnlyList<ItemVistaPrancha> vistas, RetanguloPapel area)
        {
            int n = vistas.Count, bestC = 1, bestR = n;
            double bestScore = -1;
            for (int c = 1; c <= n; c++)
            {
                int r = (int)Math.Ceiling(n / (double)c);
                double cw = (area.Largura - (c - 1) * EspacoEntreItensM) / c;
                double ch = (area.Altura - (r - 1) * EspacoEntreItensM) / r - AlturaTituloM;
                if (cw <= 0 || ch <= 0) continue;
                double menor = double.MaxValue;
                foreach (var v in vistas)
                {
                    double fator = Math.Min(cw / Math.Max(v.LarguraModeloM, 1e-9), ch / Math.Max(v.AlturaModeloM, 1e-9));
                    menor = Math.Min(menor, fator);
                }
                if (menor > bestScore + 1e-12) { bestScore = menor; bestC = c; bestR = r; }
            }
            return (bestC, bestR);
        }

        /// <summary>Verifica sobreposição entre quaisquer itens, e itens fora da área útil. Lista vazia = layout íntegro.</summary>
        public static IReadOnlyList<string> Auditar(ResultadoLayoutPrancha r)
        {
            var erros = new List<string>();
            var itens = r.Vistas.Select(v => (v.Id, v.Area)).Concat(r.Tabelas.Select(t => (t.Id, t.Area))).ToList();
            for (int i = 0; i < itens.Count; i++)
            {
                for (int j = i + 1; j < itens.Count; j++)
                    if (itens[i].Area.Intersecta(itens[j].Area)) erros.Add($"'{itens[i].Id}' sobrepõe '{itens[j].Id}'.");
            }
            foreach (var (id, area) in itens)
            {
                var t = r.Tabelas.FirstOrDefault(x => x.Id == id);
                if (t != null && t.ExcedeAlturaDaFolha) continue; // já alertado
                if (!r.AreaUtil.Contem(area)) erros.Add($"'{id}' sai da área útil (invade margem ou selo).");
            }
            return erros;
        }
    }

    /// <summary>Largura das colunas de uma tabela de quantitativo, para o texto não ficar espremido nem a tabela invadir a folha.</summary>
    public sealed record ColunaTabela(string Titulo, int MaxCaracteresConteudo, bool Numerica);

    public static class FormatoTabelaPrancha
    {
        /// <summary>Largura média de um caractere em fonte de tabela de ~2,5 mm (aproximação: validar no Revit).</summary>
        public const double LarguraCaractereM = 0.0018;
        public const double PreenchimentoCelulaM = 0.006;
        public const double LarguraMinimaColunaM = 0.014;

        /// <summary>Largura de cada coluna pelo maior texto (título ou conteúdo). Se a soma passar do máximo, reduz proporcionalmente, sem ir abaixo do mínimo.</summary>
        public static IReadOnlyList<double> LarguraColunas(IReadOnlyList<ColunaTabela> colunas, double larguraMaximaM)
        {
            if (colunas.Count == 0) return Array.Empty<double>();
            if (larguraMaximaM < colunas.Count * LarguraMinimaColunaM)
                throw new ArgumentOutOfRangeException(nameof(larguraMaximaM), "Largura máxima menor que o mínimo das colunas.");

            var ideal = colunas.Select(c =>
                Math.Max(LarguraMinimaColunaM, Math.Max(c.Titulo?.Length ?? 0, c.MaxCaracteresConteudo) * LarguraCaractereM + PreenchimentoCelulaM)).ToArray();
            double soma = ideal.Sum();
            if (soma <= larguraMaximaM) return ideal;

            // Excesso retirado só do que passa do mínimo, proporcionalmente.
            double folga = ideal.Sum(w => w - LarguraMinimaColunaM);
            double aReduzir = soma - larguraMaximaM;
            return ideal.Select(w => w - (w - LarguraMinimaColunaM) / folga * aReduzir).ToArray();
        }
    }
}
