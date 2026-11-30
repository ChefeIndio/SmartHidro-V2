using System;
using System.Globalization;
using System.Text;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Reconhece famílias de registro/válvula de bloqueio pelo nome. Registro de gaveta exige o nome explícito (gaveta/gate, esfera/ball,
    /// bloqueio ou o embutido com volante): um "registro" sem tipo é tratado como registro de pressão (chuveiro) e nunca vai para a gaveta. (família + tipo), inclusive nomes em inglês de fabricantes
    /// (ex.: "Gerpex LBP - Under plaster valve with handwheel"). Maior pontuação = melhor candidato; -1 = não é registro de bloqueio.
    /// </summary>
    public static class ClassificadorRegistro
    {
        private static readonly string[] Excluir =
        {
            "descarga", "flush", "retencao", "check", "alivio", "relief", "seguranca", "ventosa", "air vent", "boia", "float",
            "torneira", "tap", "faucet", "chuveiro", "ducha", "misturador", "mixer", "sifao", "ralo", "esgoto", "drain"
        };
        private static readonly string[] Pressao = { "pressao", "pressure", "redutora", "reducing", "regulador" };

        public static string Normalizar(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (var c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().ToLowerInvariant();
        }

        private static bool Tem(string n, params string[] termos) { foreach (var t in termos) if (n.Contains(t, StringComparison.Ordinal)) return true; return false; }

        public static int Pontuacao(string? familia, string? tipo, bool registroDePressao)
        {
            string n = Normalizar($"{familia} {tipo}");
            if (n.Length == 0 || Tem(n, Excluir)) return -1;
            bool ehPressao = Tem(n, Pressao);
            bool ehBloqueio = Tem(n, "registro", "gaveta", "gate", "esfera", "ball", "valvula", "valve", "plaster", "handwheel", "embutid", "gerpex", "lbp", "bloqueio");
            if (!ehBloqueio) return -1;

            if (registroDePressao)
                return ehPressao ? 100 : (Tem(n, "registro", "plaster", "handwheel", "embutid") && !Tem(n, "gaveta", "gate") ? 40 : 10);

            if (ehPressao) return -1;                                   // registro de gaveta nunca é o de pressão
            if (Tem(n, "gaveta", "gate")) return 100;
            if (Tem(n, "plaster", "handwheel", "gerpex", "lbp")) return 90;   // registro de bloqueio embutido com volante
            if (Tem(n, "esfera", "ball", "bloqueio", "shutoff", "shut-off", "stop valve", "fecho")) return 60;
            // "registro" genérico (sem dizer gaveta/esfera/bloqueio) é, nos catálogos nacionais, a base do registro de pressão do
            // chuveiro: usá-lo no barrilete ou na coluna punha um "registro de chuveiro" no lugar do de gaveta. Não serve.
            return -1;
        }
    }
}
