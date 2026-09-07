using System.Drawing;
using System.IO;
using System.Threading;
using Nexus.Models;

namespace Nexus.Invextract;

public class VisionExtractorService : IDisposable
{
    private GeminiExtractor? _extractor;
    private bool _disposed;
    private static readonly object _lock = new();

    private GeminiExtractor EnsureLoaded()
    {
        if (_extractor != null) return _extractor;
        lock (_lock)
        {
            if (_extractor != null) return _extractor;
            _extractor = new GeminiExtractor();

            var settings = DatabaseService.GetGeminiSettings();
            if (!string.IsNullOrWhiteSpace(settings.modelName))
                _extractor.SetModel(settings.modelName);

            return _extractor;
        }
    }

    public Task<List<PurchaseItem>> ExtractFromImageAsync(string imagePath, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var settings = DatabaseService.GetGeminiSettings();
        var ext = EnsureLoaded();
        return ext.ExtractFromImageAsync(imagePath, settings.apiKey, progress, ct);
    }

    public Task<List<PurchaseItem>> ExtractFromPdfAsync(string pdfPath, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            var settings = DatabaseService.GetGeminiSettings();
            if (string.IsNullOrWhiteSpace(settings.apiKey))
                throw new InvalidOperationException("Clé API Gemini non configurée. Veuillez l'ajouter dans Paramètres → Intégration IA.");

            var ext = EnsureLoaded();
            progress?.Report(10);
            using var doc = PdfiumViewer.PdfDocument.Load(pdfPath);
            int pageCount = doc.PageCount;
            var pages = new List<Bitmap>();

            for (int i = 0; i < pageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(10 + (60 * (i + 1) / pageCount));
                using var pageImage = doc.Render(i, 200, 200, true);
                var bitmap = new Bitmap(pageImage);
                pages.Add(bitmap);
            }

            try
            {
                return await ext.ExtractFromPdfPagesAsync(pages, settings.apiKey, progress, ct);
            }
            finally
            {
                foreach (var p in pages) p.Dispose();
            }
        }, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _extractor?.Dispose();
    }
}
