using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using MedCompanion.Services.LLM;
using SkiaSharp;

namespace MedCompanion.Services.Documents
{
    /// <summary>
    /// Lit un document sans couche texte — PDF scanné, photo, feuille écrite par les parents —
    /// avec le modèle de vision local (celui réglé pour la vision : Qwen3-VL 8B, spécialisé
    /// dans la lecture de documents). Demande du médecin, 27/10/2026.
    ///
    /// Page par page, et une lecture PARTIELLE vaut mieux que rien : une page ratée n'arrête pas
    /// les autres, un passage illisible est marqué [illisible] plutôt que deviné. Le résultat
    /// est signalé « lu par vision, à vérifier » : c'est une transcription, pas un original.
    /// </summary>
    public static class LectureVisionDocument
    {
        /// <summary>Au-delà, la lecture prendrait trop longtemps ; le reste est signalé non lu.</summary>
        public const int MaxPages = 8;

        /// <summary>Largeur envoyée au modèle : au-delà, l'encodeur vision réduit de toute façon.</summary>
        private const int LargeurMax = 1800;

        private const string Consigne =
            "Cette image est une page d'un document médical (bilan, compte rendu, courrier, formulaire, ou feuille écrite à la main par des parents).\n" +
            "Transcris fidèlement TOUT le texte visible, imprimé ou manuscrit, dans l'ordre de lecture.\n" +
            "- Garde une mise en forme simple : titres, listes, tableaux en lignes « colonne : valeur ».\n" +
            "- Un mot ou un passage que tu ne peux pas lire : écris [illisible]. Ne devine pas.\n" +
            "- N'invente rien, ne résume pas, ne commente pas, ne traduis pas.\n" +
            "- Si la page ne contient aucun texte, réponds exactement : (page sans texte)";

        public record Resultat(bool Lu, string Texte, int PagesLues, int PagesTotal, string? Erreur)
        {
            public bool Partiel => PagesLues < PagesTotal;
        }

        public static async Task<Resultat> LireAsync(string chemin, Action<string>? statut, CancellationToken ct = default)
        {
            var estPdf = chemin.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            byte[] pdf = Array.Empty<byte>();
            int total;
            try
            {
                if (estPdf)
                {
                    pdf = await File.ReadAllBytesAsync(chemin, ct);
                    total = PDFtoImage.Conversion.GetPageCount(pdf);
                }
                else total = 1;
            }
            catch (Exception ex)
            {
                return new Resultat(false, "", 0, 0, $"document illisible : {ex.Message}");
            }

            var vision = new LlamaCppProvider();
            var sb = new StringBuilder();
            int lues = 0;
            string? derniereErreur = null;

            for (int page = 0; page < Math.Min(total, MaxPages); page++)
            {
                ct.ThrowIfCancellationRequested();
                statut?.Invoke(total > 1 ? $"👁 Lecture par vision : page {page + 1}/{Math.Min(total, MaxPages)}…" : "👁 Lecture par vision…");

                byte[] image;
                try { image = estPdf ? RendrePage(pdf, page) : PreparerImage(chemin); }
                catch (Exception ex) { derniereErreur = ex.Message; continue; }

                var (ok, texte, erreur) = await vision.AnalyzeImageAsync(Consigne, image, maxTokens: 2500, cancellationToken: ct);
                if (!ok || string.IsNullOrWhiteSpace(texte)) { derniereErreur = erreur ?? "réponse vide"; continue; }

                texte = texte.Trim();
                if (texte.StartsWith("(page sans texte)", StringComparison.OrdinalIgnoreCase)) { lues++; continue; }

                if (total > 1) sb.AppendLine($"--- Page {page + 1} ---");
                sb.AppendLine(texte);
                sb.AppendLine();
                lues++;
            }

            var resultat = sb.ToString().Trim();
            if (total > MaxPages)
                resultat += $"\n\n[Lecture limitée aux {MaxPages} premières pages sur {total}.]";

            return resultat.Length > 0
                ? new Resultat(true, resultat, lues, total, derniereErreur)
                : new Resultat(false, "", lues, total, derniereErreur ?? "aucun texte lu");
        }

        /// <summary>Une page de PDF en PNG, à une largeur que le modèle lit bien.</summary>
        private static byte[] RendrePage(byte[] pdf, int page)
        {
            using var bmp = PDFtoImage.Conversion.ToImage(pdf, page,
                options: new PDFtoImage.RenderOptions(Width: LargeurMax, WithAspectRatio: true));
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        /// <summary>Une photo ou un scan en image : réduit à la largeur utile, en PNG.</summary>
        private static byte[] PreparerImage(string chemin)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(chemin);
            bmp.EndInit();

            BitmapSource source = bmp;
            if (bmp.PixelWidth > LargeurMax)
            {
                double f = (double)LargeurMax / bmp.PixelWidth;
                source = new TransformedBitmap(bmp, new System.Windows.Media.ScaleTransform(f, f));
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
    }
}
