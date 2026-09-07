using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Nexus.Services
{
    /// <summary>
    /// Optimise les images des produits avant enregistrement : conversion en JPG,
    /// dimension maximale unifiée (800 px sur le côté le plus long) et compression
    /// à qualité 82 afin de réduire l'empreinte en base de données.
    ///
    /// Les paramètres sont fixes (internes), non configurables.
    /// </summary>
    public static class ImageOptimizer
    {
        private const int MaxLongestSide = 800;
        private const long JpegQuality = 82L;
        private static readonly Color BackgroundColor = Color.White;

        /// <summary>
        /// Convertit l'image en JPG unifié (dimension max 800 px sur le grand côté,
        /// proportions conservées, transparence remplacée par du blanc).
        /// Retourne les octets d'origine si le décodage/encodage échoue.
        /// </summary>
        public static byte[] ConvertToJpg(byte[]? imageBytes)
        {
            if (imageBytes == null || imageBytes.Length == 0) return imageBytes ?? Array.Empty<byte>();

            try
            {
                using var input = new MemoryStream(imageBytes);
                using var source = new Bitmap(input);
                if (source.Width <= 0 || source.Height <= 0) return imageBytes;

                // Redimensionner seulement si le grand côté dépasse la limite.
                int largest = Math.Max(source.Width, source.Height);
                int targetWidth = source.Width;
                int targetHeight = source.Height;
                if (largest > MaxLongestSide)
                {
                    double scale = (double)MaxLongestSide / largest;
                    targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
                    targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));
                }

                using var resized = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(resized))
                {
                    g.Clear(BackgroundColor);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(source, 0, 0, targetWidth, targetHeight);
                }

                using var output = new MemoryStream();
                var encoder = GetJpegEncoder();
                if (encoder == null) return imageBytes;

                using (var paramsList = new EncoderParameters(1))
                {
                    paramsList.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
                    resized.Save(output, encoder, paramsList);
                }

                byte[] result = output.ToArray();
                return result.Length > 0 ? result : imageBytes;
            }
            catch
            {
                return imageBytes ?? Array.Empty<byte>();
            }
        }

        /// <summary>Indique si les octets donnés forment déjà une image JPEG valide.</summary>
        public static bool IsJpeg(byte[]? imageBytes)
        {
            return imageBytes != null && imageBytes.Length > 3 &&
                   imageBytes[0] == 0xFF && imageBytes[1] == 0xD8 && imageBytes[2] == 0xFF;
        }

        private static ImageCodecInfo? GetJpegEncoder()
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
                if (codec.FormatID == ImageFormat.Jpeg.Guid)
                    return codec;
            return null;
        }
    }
}
