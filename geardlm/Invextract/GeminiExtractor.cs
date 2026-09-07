using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Drawing;
using System.IO;
using System.Threading;
using Nexus.Models;

namespace Nexus.Invextract;

public class GeminiExtractor : IDisposable
{
    private readonly HttpClient _http;
    private string? _modelName;
    private bool _disposed;

    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private const string SystemPrompt = @"Tu es un extracteur de données de factures. Analyse l'image de la facture fournie et extrait les lignes d'articles.

Règles strictes:
1. Réponds UNIQUEMENT avec un tableau JSON valide, rien d'autre avant ni après.
2. Ne mets pas le JSON dans un bloc markdown (pas de ```json).
3. Chaque objet du tableau doit avoir ces champs, mais NE retourne QUE ceux réellement présents sur la facture (les absents en null):
   - ""Designation"": string (nom de l'article, obligatoire)
   - ""qty"": number (quantité, défaut 1)
   - ""price"": number (prix unitaire HT, obligatoire si trouvé)
   - ""Reference"": string ou null (référence de l'article si présente)
   - ""codeBarres"": string ou null (code-barres de l'article si présent)
   - ""marque"": string ou null (marque si présente)
   - ""category"": string ou null (catégorie de l'article si présente)
   - ""tva"": number ou null (taux de TVA en pourcentage, ex: 19, si présent)
   - ""expiry"": string ou null (date de péremption au format AAAA-MM-JJ, si présente)
4. Si un article n'a pas de prix, ne l'inclus pas.
5. Les nombres doivent utiliser le point comme séparateur décimal.
6. Ne te limite pas aux colonnes ci-dessus : si la facture contient une valeur claire pour une de ces colonnes, extrais-la ; sinon renvoie null pour cette colonne. Ne renvoie jamais un champ inventé.
7. Si la facture est en arabe, lis de droite à gauche.

Exemple de réponse attendue:
[{""Designation"":""Article 1"",""qty"":2,""price"":15.50,""codeBarres"":""6131234567890"",""tva"":19,""expiry"":""2027-06-30"",""Reference"":null,""marque"":null,""category"":null}]";

    public GeminiExtractor()
    {
        _http = new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(300);
    }

    public GeminiExtractor(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public void SetModel(string modelName) => _modelName = modelName;

    /// <summary>
    /// Tests the API key with the given model name. If modelName is null/empty, uses _modelName (from settings).
    /// Throws on failure.
    /// </summary>
    public async Task<string> TestConnectionAsync(string apiKey, string? modelName = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Clé API vide.");

        string model = !string.IsNullOrWhiteSpace(modelName) ? modelName : _modelName ?? "";
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException(
                "Aucun modèle spécifié. Saisissez un nom de modèle (ex: gemini-3-flash-preview).");

        // Verify by sending a minimal request
        var body = new
        {
            contents = new[]
            {
                new
                {
                    parts = new[]
                    {
                        new { text = "Hi" }
                    }
                }
            }
        };
        var content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");
        var response = await _http.PostAsync($"{BaseUrl}/models/{model}:generateContent?key={apiKey}", content);

        if (!response.IsSuccessStatusCode)
        {
            string err = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Erreur {response.StatusCode}: {err}");
        }

        _modelName = model;
        return model;
    }

    public async Task<List<PurchaseItem>> ExtractFromImageAsync(string imagePath, string apiKey, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(10);
        byte[] imageBytes = await File.ReadAllBytesAsync(imagePath, ct);
        progress?.Report(30);
        string mimeType = GetMimeType(imagePath);
        return await CallGeminiAsync(apiKey, imageBytes, mimeType, progress, ct);
    }

    public async Task<List<PurchaseItem>> ExtractFromBitmapAsync(Bitmap bitmap, string apiKey, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(10);
        using var ms = new MemoryStream();
        bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        byte[] imageBytes = ms.ToArray();
        progress?.Report(30);
        return await CallGeminiAsync(apiKey, imageBytes, "image/png", progress, ct);
    }

    public async Task<List<PurchaseItem>> ExtractFromPdfPagesAsync(List<Bitmap> pages, string apiKey, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(10);
        var allParts = new List<object>();
        int pageNum = 0;
        foreach (var page in pages)
        {
            using var ms = new MemoryStream();
            page.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            string b64 = Convert.ToBase64String(ms.ToArray());
            allParts.Add(new { inline_data = new { mime_type = "image/png", data = b64 } });
            pageNum++;
            progress?.Report(10 + (60 * pageNum / pages.Count));
        }
        allParts.Add(new { text = SystemPrompt });
        progress?.Report(80);
        return await CallGeminiWithPartsAsync(apiKey, allParts, progress);
    }

    private async Task<List<PurchaseItem>> CallGeminiAsync(string apiKey, byte[] imageBytes, string mimeType, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        string b64 = Convert.ToBase64String(imageBytes);
        var parts = new List<object>
        {
            new { inline_data = new { mime_type = mimeType, data = b64 } },
            new { text = SystemPrompt }
        };
        return await CallGeminiWithPartsAsync(apiKey, parts, progress, ct);
    }

    private async Task<List<PurchaseItem>> CallGeminiWithPartsAsync(string apiKey, List<object> parts, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Clé API Gemini non configurée. Veuillez l'ajouter dans Paramètres → Intégration IA.");

        string model = await EnsureModelAsync(apiKey);

        var requestBody = new
        {
            contents = new[]
            {
                new { parts = parts.ToArray() }
            },
            generationConfig = new
            {
                temperature = 0.0,
                maxOutputTokens = 65536,
                topP = 0.95
            }
        };

        string jsonRequest = JsonSerializer.Serialize(requestBody, JsonOpts);
        var content = new StringContent(jsonRequest, Encoding.UTF8, "application/json");

        progress?.Report(50);
        var response = await _http.PostAsync($"{BaseUrl}/models/{model}:generateContent?key={apiKey}", content, ct);
        progress?.Report(80);

        string jsonResponse = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            string errorMsg = $"Erreur API Gemini ({response.StatusCode})";
            try
            {
                using var errDoc = JsonDocument.Parse(jsonResponse);
                if (errDoc.RootElement.TryGetProperty("error", out var errObj))
                {
                    if (errObj.TryGetProperty("message", out var msg))
                        errorMsg += $": {msg.GetString()}";
                }
            } catch { }
            throw new HttpRequestException(errorMsg);
        }

        var extractedText = ExtractJsonFromResponse(jsonResponse);
        if (string.IsNullOrWhiteSpace(extractedText))
            return new List<PurchaseItem>();

        progress?.Report(90);
        return ParseItems(extractedText);
    }

    private Task<string> EnsureModelAsync(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Clé API Gemini non configurée.");

        if (!string.IsNullOrEmpty(_modelName))
            return Task.FromResult(_modelName);

        throw new InvalidOperationException(
            "Aucun modèle configuré. Saisissez un nom de modèle dans Paramètres → Intégration IA (ex: gemini-3-flash-preview).");
    }

    /// <summary>
    /// Tests the API key and returns the discovered model name, or throws on failure.
    /// </summary>
    public async Task<string> TestConnectionAsync(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Clé API vide.");

        // Reset cached model so we re-discover
        _modelName = null;
        string model = await EnsureModelAsync(apiKey);

        // Verify by sending a minimal request
        var body = new
        {
            contents = new[] { new { parts = new[] { new { text = "OK" } } } }
        };
        var content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");
        var response = await _http.PostAsync($"{BaseUrl}/models/{model}:generateContent?key={apiKey}", content);

        if (!response.IsSuccessStatusCode)
        {
            string err = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Erreur {response.StatusCode}: {err}");
        }

        return model;
    }

    private static string ExtractJsonFromResponse(string jsonResponse)
    {
        using var doc = JsonDocument.Parse(jsonResponse);
        var root = doc.RootElement;

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            return "";

        var first = candidates[0];
        if (!first.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.GetArrayLength() == 0)
            return "";

        string? text = parts[0].GetProperty("text").GetString();
        if (string.IsNullOrWhiteSpace(text)) return "";

        return ExtractJsonArray(text);
    }

    private static string ExtractJsonArray(string text)
    {
        int start = text.IndexOf('[');
        int end = text.LastIndexOf(']');
        if (start >= 0 && end > start)
            return text[start..(end + 1)];

        int objStart = text.IndexOf('{');
        int objEnd = text.LastIndexOf('}');
        if (objStart >= 0 && objEnd > objStart)
            return "[" + text[objStart..(objEnd + 1)] + "]";

        return text;
    }

    private static List<PurchaseItem> ParseItems(string json)
    {
        var items = new List<PurchaseItem>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var item = new PurchaseItem();
                if (element.TryGetProperty("Designation", out var des))
                    item.Designation = des.GetString() ?? "";

                if (element.TryGetProperty("Reference", out var refProp) && refProp.ValueKind == JsonValueKind.String)
                    item.Reference = refProp.GetString() ?? "";

                if (element.TryGetProperty("codeBarres", out var cb) && cb.ValueKind == JsonValueKind.String)
                    item.CodeBarres = cb.GetString() ?? "";

                if (element.TryGetProperty("marque", out var marque) && marque.ValueKind == JsonValueKind.String)
                    item.Marque = marque.GetString() ?? "";

                if (element.TryGetProperty("category", out var category) && category.ValueKind == JsonValueKind.String)
                    item.Category = category.GetString() ?? "";

                if (element.TryGetProperty("qty", out var qty))
                    item.Qty = ParseDecimalInvariant(qty);

                if (element.TryGetProperty("price", out var price))
                    item.Price = ParseDecimalInvariant(price);

                if (element.TryGetProperty("tva", out var tva) && tva.ValueKind != JsonValueKind.Null)
                {
                    decimal tvaVal = ParseDecimalInvariant(tva);
                    if (tvaVal > 0) item.Tva = tvaVal;
                }

                if (element.TryGetProperty("expiry", out var expiry) && expiry.ValueKind == JsonValueKind.String)
                    item.DatePeremption = ParseDateInvariant(expiry.GetString() ?? "");

                if (!string.IsNullOrWhiteSpace(item.Designation) && item.Price > 0)
                    items.Add(item);
            }
        }
        catch (JsonException) { }
        return items;
    }

    private static decimal ParseDecimalInvariant(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetDecimal(out var d)) return d;
            if (el.TryGetDouble(out var f)) return (decimal)f;
        }
        if (el.ValueKind == JsonValueKind.String)
        {
            string s = el.GetString()!.Replace(",", ".");
            if (decimal.TryParse(s, NumberStyles.Any, Inv, out var r)) return r;
        }
        return 0;
    }

    private static DateTime? ParseDateInvariant(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim();
        if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy", "yyyy/MM/dd" }, Inv, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
            return d2;
        return null;
    }

    private static string GetMimeType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".bmp" => "image/bmp",
            ".gif" => "image/gif",
            ".tiff" or ".tif" => "image/tiff",
            ".webp" => "image/webp",
            ".heic" => "image/heic",
            ".heif" => "image/heif",
            _ => "image/png"
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http?.Dispose();
    }
}
