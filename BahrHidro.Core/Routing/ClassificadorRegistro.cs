using System;
using System.Globalization;
using System.Text;

namespace BahrHidro.Core.Routing
{
    /// <summary>
    /// Reconhece famílias de registro/válvula de bloqueio pelo nome (família + tipo), inclusive nomes em inglês de fabricantes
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
            bool ehBloqueio = Tem(n, "registro", "gaveta", "gate", "esfera", "ball", "valvula", "valve", "plaster", "handwheel", "embutid", "gerpex", "lbp");
            if (!ehBloqueio) return -1;

            if (registroDePressao)
                return ehPressao ? 100 : (Tem(n, "registro", "plaster", "handwheel", "embutid") && !Tem(n, "gaveta", "gate") ? 40 : 10);

            if (ehPressao) return -1;                                   // registro de gaveta nunca é o de pressão
            if (Tem(n, "gaveta", "gate")) return 100;
            if (Tem(n, "plaster", "handwheel", "embutid", "gerpex", "lbp")) return 90;   // registro embutido com canopla/volante
            if (Tem(n, "registro")) return 80;
            if (Tem(n, "esfera", "ball")) return 60;
            return 30;                                                  // válvula genérica
        }
    }
}
