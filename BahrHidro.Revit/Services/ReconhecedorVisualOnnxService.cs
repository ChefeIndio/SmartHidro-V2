using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace BahrHidro.Revit.Services
{
    /// <summary>Um aparelho detectado na imagem da planta: classe, confiança, centro em pixels da imagem original e ponto no sistema do projeto (pés).</summary>
    public sealed record DeteccaoVisual(int ClasseId, string Classe, float Confianca, double PxCentroX, double PxCentroY, XYZ Ponto);

    /// <summary>
    /// Reconhecimento VISUAL 100% offline de aparelhos hidráulicos: exporta a vista de planta ativa para PNG, roda o modelo YOLO11 em ONNX
    /// (<c>Modelos\smarthidro_pontos.onnx</c> + <c>Modelos\classes.json</c>), converte o centro de cada caixa em pixels para coordenadas do Revit
    /// pelo CropBox da vista e entrega os pontos ao fluxo já existente (parede mais próxima → Joelho LR da Amanco sem duplicar → Traçado Automático).
    /// </summary>
    public static class ReconhecedorVisualOnnxService
    {
        public const int TamanhoEntrada = 1024;
        public const float ConfiancaPadrao = 0.50f;
        public const float IouNms = 0.45f;
        private const string ArquivoModelo = "smarthidro_pontos.onnx", ArquivoClasses = "classes.json";

        private static readonly object _lock = new();
        private static InferenceSession? _sessao;
        private static string? _sessaoCaminho;
        private static string[]? _classes;

        public static string PastaModelos => Path.Combine(Path.GetDirectoryName(typeof(ReconhecedorVisualOnnxService).Assembly.Location) ?? ".", "Modelos");

        // ---------------------------------------------------------------------------------------------- fluxo completo no Revit

        public static ResultadoReconhecimentoGeometria DetectarEInserir(UIApplication uiApp, float confiancaMinima = ConfiancaPadrao)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return Falha("Nenhum projeto aberto no Revit.");
            var doc = uidoc.Document;
            if (doc.ActiveView is not ViewPlan vp || vp.IsTemplate)
                return Falha("O reconhecimento visual precisa de uma VISTA DE PLANTA ativa (piso). Ative a planta com o desenho dos aparelhos e tente de novo.");
            if (vp.GenLevel == null) return Falha("A planta ativa não está associada a um nível (Level).");
            string caminhoModelo = Path.Combine(PastaModelos, ArquivoModelo);
            if (!File.Exists(caminhoModelo))
                return Falha($"Modelo não encontrado: {caminhoModelo}\nTreine o modelo (preparar_e_treinar.py) e copie smarthidro_pontos.onnx e classes.json para a pasta Modelos\\ ao lado do plugin.");

            string? png = null;
            string pasta = Path.Combine(Path.GetTempPath(), "SmartHidro_Onnx_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(pasta);
                var (cropMin, cropMax, transf) = GarantirCropBox(doc, vp, out bool alterouCrop, out bool cropAntesAtivo, out bool cropAntesVisivel);
                try { png = ExportarVista(doc, uidoc, pasta); }
                finally { if (alterouCrop) RestaurarCropBox(doc, vp, cropAntesAtivo, cropAntesVisivel); }
                if (png == null) return Falha("O Revit não gerou a imagem da vista ativa (ExportImage).");

                using var imagem = new Bitmap(png);
                var dets = Inferir(imagem, confiancaMinima, caminhoModelo, out string? erroModelo);
                if (erroModelo != null) return Falha(erroModelo);

                double zNivel = vp.GenLevel.Elevation;
                var deteccoes = dets.Select(d =>
                {
                    var p = PixelParaRevit(d.CentroX, d.CentroY, imagem.Width, imagem.Height, cropMin, cropMax, transf, zNivel);
                    return new DeteccaoVisual(d.ClasseId, d.Classe, d.Confianca, d.CentroX, d.CentroY, p);
                }).ToList();

                string resumo = Resumo(deteccoes, confiancaMinima, imagem.Width, imagem.Height, vp, alterouCrop);
                if (deteccoes.Count == 0) return new ResultadoReconhecimentoGeometria(false, resumo, 0, 0, 0);

                var r = ReconhecedorGeometriaHidraulicaService.InserirBocaisDePontos(doc, deteccoes.Select(d => (d.Classe, d.Ponto)).ToList(), resumo);
                return new ResultadoReconhecimentoGeometria(r.Sucesso, r.Mensagem, deteccoes.Count, deteccoes.Count, r.Inseridos);
            }
            catch (Exception ex)
            {
                RelatorioOperacao.Registrar(ex, "ReconhecedorVisualOnnx");
                return Falha("Falha no reconhecimento visual: " + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(pasta)) Directory.Delete(pasta, true); } catch { }
            }
        }

        private static ResultadoReconhecimentoGeometria Falha(string msg) => new(false, msg, 0, 0, 0);

        // ---------------------------------------------------------------------------------------------- captura da vista

        /// <summary>
        /// Garante CropBox ativo (e o devolve em coordenadas locais da vista + a transformação para o modelo). Se a vista não tinha recorte,
        /// ativa-o temporariamente (invisível) para que a imagem exportada corresponda exatamente ao retângulo conhecido; quem chama restaura.
        /// </summary>
        private static (XYZ Min, XYZ Max, Transform T) GarantirCropBox(Document doc, ViewPlan vp, out bool alterou, out bool ativoAntes, out bool visivelAntes)
        {
            ativoAntes = vp.CropBoxActive; visivelAntes = vp.CropBoxVisible; alterou = false;
            if (!ativoAntes)
            {
                using var tx = new Transaction(doc, "Smart Hidro - recorte temporário (reconhecimento visual)");
                tx.Start();
                vp.CropBoxActive = true;
                vp.CropBoxVisible = false;
                tx.Commit();
                alterou = true;
            }
            var cb = vp.CropBox;
            return (cb.Min, cb.Max, cb.Transform ?? Transform.Identity);
        }

        private static void RestaurarCropBox(Document doc, ViewPlan vp, bool ativoAntes, bool visivelAntes)
        {
            try
            {
                using var tx = new Transaction(doc, "Smart Hidro - restaurar recorte da vista");
                tx.Start();
                vp.CropBoxActive = ativoAntes;
                vp.CropBoxVisible = visivelAntes;
                tx.Commit();
            }
            catch (Exception ex) { RelatorioOperacao.Registrar(ex, "ReconhecedorVisualOnnx.RestaurarCrop"); }
        }

        private static string? ExportarVista(Document doc, UIDocument uidoc, string pasta)
        {
            var op = new ImageExportOptions
            {
                ExportRange = ExportRange.VisibleRegionOfCurrentView,
                FilePath = Path.Combine(pasta, "planta"),
                FitDirection = FitDirectionType.Horizontal,
                HLRandWFViewsFileType = ImageFileType.PNG,
                ImageResolution = ImageResolution.DPI_300,
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = 2048,
                ShouldCreateWebSite = false
            };
            doc.ExportImage(op);
            return Directory.GetFiles(pasta, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        // ---------------------------------------------------------------------------------------------- pré-processamento (letterbox)

        public readonly record struct Letterbox(float Escala, float PadX, float PadY);

        private static (DenseTensor<float> Tensor, Letterbox Lb) PreProcessar(Bitmap origem)
        {
            int w = origem.Width, h = origem.Height;
            float escala = Math.Min((float)TamanhoEntrada / w, (float)TamanhoEntrada / h);
            int nw = Math.Max(1, (int)Math.Round(w * escala)), nh = Math.Max(1, (int)Math.Round(h * escala));
            float padX = (TamanhoEntrada - nw) / 2f, padY = (TamanhoEntrada - nh) / 2f;

            using var lb = new Bitmap(TamanhoEntrada, TamanhoEntrada, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(lb))
            {
                g.Clear(System.Drawing.Color.FromArgb(114, 114, 114));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(origem, new RectangleF((int)Math.Round(padX), (int)Math.Round(padY), nw, nh));
            }

            var tensor = new DenseTensor<float>(new[] { 1, 3, TamanhoEntrada, TamanhoEntrada });
            var bits = lb.LockBits(new System.Drawing.Rectangle(0, 0, TamanhoEntrada, TamanhoEntrada), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var buf = new byte[Math.Abs(bits.Stride) * TamanhoEntrada];
                System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < TamanhoEntrada; y++)
                {
                    int row = y * bits.Stride;
                    for (int x = 0; x < TamanhoEntrada; x++)
                    {
                        int i = row + x * 3;   // BGR
                        tensor[0, 0, y, x] = buf[i + 2] / 255f;
                        tensor[0, 1, y, x] = buf[i + 1] / 255f;
                        tensor[0, 2, y, x] = buf[i] / 255f;
                    }
                }
            }
            finally { lb.UnlockBits(bits); }
            return (tensor, new Letterbox(escala, (int)Math.Round(padX), (int)Math.Round(padY)));
        }

        // ---------------------------------------------------------------------------------------------- inferência + NMS

        public sealed record DeteccaoPixel(int ClasseId, string Classe, float Confianca, double CentroX, double CentroY, double X0, double Y0, double X1, double Y1);

        private static List<DeteccaoPixel> Inferir(Bitmap imagem, float confMin, string caminhoModelo, out string? erro)
        {
            erro = null;
            var sessao = ObterSessao(caminhoModelo, out erro);
            if (sessao == null) return new();
            var (tensor, lb) = PreProcessar(imagem);
            string entrada = sessao.InputMetadata.Keys.First();
            using var res = sessao.Run(new[] { NamedOnnxValue.CreateFromTensor(entrada, tensor) });
            var saida = res.First().AsTensor<float>();
            return Decodificar(saida, confMin, lb, imagem.Width, imagem.Height, _classes ?? Array.Empty<string>());
        }

        /// <summary>Sessão ONNX única (singleton): não recarrega o modelo a cada clique. Recarrega só se o caminho mudar.</summary>
        private static InferenceSession? ObterSessao(string caminhoModelo, out string? erro)
        {
            erro = null;
            lock (_lock)
            {
                if (_sessao != null && string.Equals(_sessaoCaminho, caminhoModelo, StringComparison.OrdinalIgnoreCase)) return _sessao;
                try
                {
                    _sessao?.Dispose();
                    _sessao = new InferenceSession(caminhoModelo);
                    _sessaoCaminho = caminhoModelo;
                    _classes = LerClasses(Path.Combine(Path.GetDirectoryName(caminhoModelo)!, ArquivoClasses));
                    return _sessao;
                }
                catch (Exception ex)
                {
                    _sessao = null; _sessaoCaminho = null;
                    erro = "Não foi possível carregar o modelo ONNX: " + ex.Message;
                    return null;
                }
            }
        }

        /// <summary>classes.json: objeto {"0":"vaso sanitario",...} ou lista ["vaso sanitario",...]. Devolve o vetor indexado pelo id.</summary>
        public static string[] LerClasses(string caminho)
        {
            if (!File.Exists(caminho)) return Array.Empty<string>();
            using var doc = JsonDocument.Parse(File.ReadAllText(caminho));
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Array) return r.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
            var mapa = new Dictionary<int, string>();
            if (r.ValueKind == JsonValueKind.Object)
                foreach (var p in r.EnumerateObject())
                    if (int.TryParse(p.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) mapa[id] = p.Value.GetString() ?? "";
            if (mapa.Count == 0) return Array.Empty<string>();
            var v = new string[mapa.Keys.Max() + 1];
            for (int i = 0; i < v.Length; i++) v[i] = mapa.TryGetValue(i, out var n) ? n : "";
            return v;
        }

        /// <summary>Saída do YOLO11: [1, 4 + nc, N] (cx, cy, w, h em pixels da entrada 1024 + escore por classe). Aceita também [1, N, 4 + nc].</summary>
        public static List<DeteccaoPixel> Decodificar(Tensor<float> saida, float confMin, Letterbox lb, int imgW, int imgH, string[] classes)
        {
            var dims = saida.Dimensions.ToArray();
            if (dims.Length != 3) return new();
            bool transposto = dims[1] > dims[2];                 // [1, N, 4+nc]
            int atributos = transposto ? dims[2] : dims[1], n = transposto ? dims[1] : dims[2];
            int nc = atributos - 4;
            if (nc <= 0) return new();
            float V(int a, int i) => transposto ? saida[0, i, a] : saida[0, a, i];

            var candidatos = new List<DeteccaoPixel>();
            for (int i = 0; i < n; i++)
            {
                int melhor = 0; float conf = float.MinValue;
                for (int c = 0; c < nc; c++) { float s = V(4 + c, i); if (s > conf) { conf = s; melhor = c; } }
                if (conf < confMin) continue;
                float cx = V(0, i), cy = V(1, i), w = V(2, i), h = V(3, i);
                // desfaz o letterbox: pixel da entrada → pixel da imagem original
                double x0 = (cx - w / 2 - lb.PadX) / lb.Escala, y0 = (cy - h / 2 - lb.PadY) / lb.Escala;
                double x1 = (cx + w / 2 - lb.PadX) / lb.Escala, y1 = (cy + h / 2 - lb.PadY) / lb.Escala;
                x0 = Math.Clamp(x0, 0, imgW); x1 = Math.Clamp(x1, 0, imgW); y0 = Math.Clamp(y0, 0, imgH); y1 = Math.Clamp(y1, 0, imgH);
                if (x1 - x0 < 1 || y1 - y0 < 1) continue;
                string nome = melhor < classes.Length && !string.IsNullOrWhiteSpace(classes[melhor]) ? classes[melhor] : $"classe {melhor}";
                candidatos.Add(new DeteccaoPixel(melhor, nome, conf, (x0 + x1) / 2, (y0 + y1) / 2, x0, y0, x1, y1));
            }
            return Nms(candidatos, IouNms);
        }

        /// <summary>Non-Maximum Suppression por classe: mantém a de maior confiança e descarta as que se sobrepõem acima do limiar de IoU.</summary>
        public static List<DeteccaoPixel> Nms(List<DeteccaoPixel> dets, float iouLimiar)
        {
            var mantidas = new List<DeteccaoPixel>();
            foreach (var grupo in dets.GroupBy(d => d.ClasseId))
            {
                var ordem = grupo.OrderByDescending(d => d.Confianca).ToList();
                var ok = new List<DeteccaoPixel>();
                foreach (var d in ordem)
                    if (ok.All(k => Iou(k, d) <= iouLimiar)) ok.Add(d);
                mantidas.AddRange(ok);
            }
            return mantidas.OrderByDescending(d => d.Confianca).ToList();
        }

        private static double Iou(DeteccaoPixel a, DeteccaoPixel b)
        {
            double ix = Math.Max(0, Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0)), iy = Math.Max(0, Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0));
            double inter = ix * iy;
            double uni = (a.X1 - a.X0) * (a.Y1 - a.Y0) + (b.X1 - b.X0) * (b.Y1 - b.Y0) - inter;
            return uni <= 0 ? 0 : inter / uni;
        }

        // ---------------------------------------------------------------------------------------------- pixel → Revit

        /// <summary>
        /// u = px / imgW; v = 1 − py / imgH (o Y da imagem é invertido); ponto local = Min + (u, v) · (Max − Min) no plano do CropBox,
        /// levado ao modelo pela transformação do CropBox (identidade em planta sem rotação) e com Z = elevação do nível da vista.
        /// </summary>
        public static XYZ PixelParaRevit(double px, double py, int imgW, int imgH, XYZ cropMin, XYZ cropMax, Transform transf, double zNivel)
        {
            double u = px / imgW, v = 1.0 - py / imgH;
            var local = new XYZ(cropMin.X + u * (cropMax.X - cropMin.X), cropMin.Y + v * (cropMax.Y - cropMin.Y), 0);
            var m = transf.OfPoint(local);
            return new XYZ(m.X, m.Y, zNivel);
        }

        // ---------------------------------------------------------------------------------------------- resumo para a tela

        private static string Resumo(List<DeteccaoVisual> dets, float conf, int w, int h, ViewPlan vp, bool cropTemporario)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Reconhecimento visual (ONNX, offline) na planta '{vp.Name}': imagem {w}×{h} px, confiança mínima {conf.ToString("P0", CultureInfo.GetCultureInfo("pt-BR"))}, NMS IoU {IouNms.ToString("0.00", CultureInfo.GetCultureInfo("pt-BR"))}.");
            if (cropTemporario) sb.AppendLine("  A vista não tinha recorte: ele foi ativado só durante a captura e restaurado em seguida.");
            if (dets.Count == 0)
            {
                sb.AppendLine("  Nenhum aparelho detectado acima da confiança mínima. Confira se a planta ativa mostra o desenho dos aparelhos e se o modelo foi treinado para esse tipo de desenho.");
                return sb.ToString().TrimEnd();
            }
            sb.AppendLine($"  {dets.Count} aparelho(s) detectado(s), confiança média {dets.Average(d => d.Confianca).ToString("P0", CultureInfo.GetCultureInfo("pt-BR"))}:");
            foreach (var g in dets.GroupBy(d => d.Classe).OrderByDescending(g => g.Count()))
                sb.AppendLine($"    • {g.Key}: {g.Count()} (confiança média {g.Average(d => d.Confianca).ToString("P0", CultureInfo.GetCultureInfo("pt-BR"))})");
            return sb.ToString().TrimEnd();
        }
    }
}
