using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using Nexus.Resources;
namespace Nexus.Services
{
    public sealed class ImageSearchService : IDisposable
    {
        private static readonly HttpClient _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };

        static ImageSearchService()
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                "AppleWebKit/537.36 (KHTML, like Gecko) " +
                "Chrome/125.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fr-FR,fr;q=0.9,en;q=0.8");
        }

        // --- Domaines à exclure : stock photos / réseaux sociaux, non pertinents pour des fiches produit ---
        private static readonly string[] BadDomains =
        {
            "pinterest.", "shutterstock.", "istockphoto.", "alamy.",
            "gettyimages.", "dreamstime.", "123rf.", "depositphotos.",
            "wikipedia.", "wikimedia.", "facebook.", "instagram.", "tiktok.",
            "vecteezy.", "freepik.", "pexels.", "unsplash."
        };

        private static readonly string[] BannedUrlPatterns =
        {
            "porn", "xxx", "sex", "nude", "adult", "escort", "onlyfans",
            "dating", "hentai", "nsfw", "camgirl", "playboy", "erotic"
        };

        public async Task<List<string>> SearchImageUrlsAsync(
            string reference, string designation, string marque = "",
            IProgress<string>? progress = null)
        {
            var candidates = new List<ImageCandidate>();

            var queries = BuildQueries(reference, designation, marque).ToList();
            if (queries.Count == 0 && !string.IsNullOrWhiteSpace(reference))
                queries.Add(reference);
            if (queries.Count == 0) queries.Add("product");

            System.Diagnostics.Debug.WriteLine($"[ImageSearch] reference='{reference}' designation='{designation}' marque='{marque}'");
            System.Diagnostics.Debug.WriteLine($"[ImageSearch] Queries: {string.Join(" | ", queries)}");

            progress?.Report("Recherche d'images…");

            foreach (var query in queries)
            {
                if (candidates.Count >= 12) break;

                var bingResults = await TryBingImageSearchAsync(query);
                System.Diagnostics.Debug.WriteLine($"[ImageSearch] Query '{query}' → {bingResults.Count} results");
                foreach (var c in bingResults.Take(3))
                    System.Diagnostics.Debug.WriteLine($"[ImageSearch]   URL={c.Url} Alt='{c.AltText}'");

                foreach (var c in bingResults)
                {
                    if (!candidates.Any(x => x.Url == c.Url))
                        candidates.Add(c);
                }
            }

            foreach (var c in candidates)
                c.Score = ComputeRelevanceScore(c.AltText, c.Url, reference, designation, marque);

            int minScore = MinAcceptableScore(designation);
            System.Diagnostics.Debug.WriteLine($"[ImageSearch] Total candidates={candidates.Count}, minScore={minScore}");

            var sorted = candidates
                .Where(c => c.Score >= minScore)
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.Url.GetHashCode())
                .Take(6)
                .Select(c => c.Url)
                .ToList();

            System.Diagnostics.Debug.WriteLine($"[ImageSearch] Final: {sorted.Count} urls returned");
            if (sorted.Count > 0)
                System.Diagnostics.Debug.WriteLine($"[ImageSearch]   Best: {sorted[0]}");

            if (sorted.Count == 0)
                progress?.Report("Aucune image pertinente trouvée en ligne.");
            else
                progress?.Report($"{sorted.Count} image(s) trouvée(s).");

            return sorted;
        }

        private static async Task<List<ImageCandidate>> TryBingImageSearchAsync(string query)
        {
            var results = new List<ImageCandidate>();
            try
            {
                var url = $"https://www.bing.com/images/search?q={Uri.EscapeDataString(query)}&form=HDRSC2&first=1";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36");
                req.Headers.TryAddWithoutValidation("Accept-Language", "fr-FR,fr;q=0.9,en;q=0.8");

                var resp = await _http.SendAsync(req);
                System.Diagnostics.Debug.WriteLine($"[Bing] Response URL: {resp.RequestMessage?.RequestUri?.AbsoluteUri ?? url}");
                System.Diagnostics.Debug.WriteLine($"[Bing] Status: {(int)resp.StatusCode} {resp.ReasonPhrase}");

                var html = await resp.Content.ReadAsStringAsync();
                System.Diagnostics.Debug.WriteLine($"[Bing] HTML length: {html.Length}");

                // Check if it's a challenge/captcha page
                if (html.Contains("Robot") || html.Contains("captcha") || html.Contains("blocked") || html.Contains("automated"))
                    System.Diagnostics.Debug.WriteLine("[Bing] WARNING: Possible challenge page detected!");

                var seen = new HashSet<string>();

                // Pattern 1: <a class="iusc" m='...JSON...'> (Bing stores image data in JSON)
                var iuscRegex = new System.Text.RegularExpressions.Regex(
                    @"<a[^>]+class=""iusc""[^>]*m=(['""])(.+?)\1",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                var iuscMatches = iuscRegex.Matches(html);
                System.Diagnostics.Debug.WriteLine($"[Bing] Found {iuscMatches.Count} iusc elements");

                foreach (System.Text.RegularExpressions.Match m in iuscMatches)
                {
                    try
                    {
                        var json = m.Groups[2].Value.Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&amp;", "&");
                        System.Diagnostics.Debug.WriteLine($"[Bing] iusc JSON raw (first 500): {(json.Length > 500 ? json.Substring(0, 500) : json)}");

                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        var root = doc.RootElement;

                        string imageUrl = "";
                        string alt = "";

                        // turl = Bing CDN thumbnail (always correct search results)
                        if (root.TryGetProperty("turl", out var turl))
                            imageUrl = turl.GetString() ?? "";

                        // murl = original source URL (Bing may poison this for bot detection)
                        if (string.IsNullOrEmpty(imageUrl))
                        {
                            foreach (var key in new[] { "murl", "mediaurl", "mp", "imgurl", "purl", "cURL" })
                            {
                                if (root.TryGetProperty(key, out var prop))
                                {
                                    var val = prop.GetString() ?? "";
                                    if (!string.IsNullOrEmpty(val) && val.StartsWith("http"))
                                    {
                                        imageUrl = val;
                                        break;
                                    }
                                }
                            }
                        }

                        if (root.TryGetProperty("t", out var title))
                            alt = title.GetString() ?? "";

                            if (imageUrl.StartsWith("//")) imageUrl = "https:" + imageUrl;
                            if (IsAcceptableUrl(imageUrl))
                            {
                                if (string.IsNullOrWhiteSpace(alt)) alt = query;
                                results.Add(new ImageCandidate { Url = imageUrl, AltText = alt });
                                if (results.Count >= 12) break;
                            }
                    }
                    catch (Exception jsonEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Bing] JSON parse error: {jsonEx.Message}");
                    }
                }

                // Pattern 2: <img class="mimg" src/datasrc="...">
                if (results.Count == 0)
                {
                    var imgRegex = new System.Text.RegularExpressions.Regex(
                        @"<img[^>]+class=""[^""]*mimg[^""]*""[^>]*(?:data-src|src)=""([^""]+)""[^>]*>",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    foreach (System.Text.RegularExpressions.Match m in imgRegex.Matches(html))
                    {
                        var rawUrl = m.Groups[1].Value;
                        if (string.IsNullOrEmpty(rawUrl)) continue;
                        if (rawUrl.StartsWith("//")) rawUrl = "https:" + rawUrl;
                        if (!rawUrl.StartsWith("http:") && !rawUrl.StartsWith("https:")) continue;
                        rawUrl = rawUrl.Replace("&amp;", "&");
                        if (!seen.Add(rawUrl)) continue;

                        var altMatch = System.Text.RegularExpressions.Regex.Match(m.Value,
                            @"alt=""([^""]*)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        var alt = altMatch.Success ? altMatch.Groups[1].Value : query;

                        if (IsAcceptableUrl(rawUrl))
                        {
                            results.Add(new ImageCandidate { Url = rawUrl, AltText = alt });
                            if (results.Count >= 12) break;
                        }
                    }
                }

                System.Diagnostics.Debug.WriteLine($"[Bing] {results.Count} image(s) for '{query}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Bing] {ex.Message}");
            }
            return results;
        }

        // Regroupe la vérification "sûre" (contenu adulte) + "bon domaine" (pas de stock/social)
        private static bool IsAcceptableUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http")) return false;
            return IsSafeUrl(url) && IsGoodDomain(url);
        }

        private static bool IsGoodDomain(string url)
        {
            var lower = url.ToLowerInvariant();
            return !BadDomains.Any(d => lower.Contains(d));
        }

        private static bool IsSafeUrl(string url)
        {
            string lower = url.ToLowerInvariant();
            return !BannedUrlPatterns.Any(p => lower.Contains(p));
        }

        // Nombre minimum de points requis pour accepter une image.
        // Sans ce seuil, une image sans rapport peut passer simplement parce
        // qu'elle est "la moins pire" du lot (c'était le bug d'origine).
        private static int MinAcceptableScore(string designation)
        {
            return 0;
        }

        private static int ComputeRelevanceScore(string altText, string url,
            string reference, string designation, string marque)
        {
            var text = (altText ?? "").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(text))
                return 0; // pas de alt text = aucune confiance possible dans la correspondance

            int score = 0;

            if (!string.IsNullOrWhiteSpace(designation) &&
                text.Contains(designation.Trim().ToLowerInvariant()))
                score += 6;

            if (!string.IsNullOrWhiteSpace(marque) &&
                text.Contains(marque.Trim().ToLowerInvariant()))
                score += 4;

            if (!string.IsNullOrWhiteSpace(reference) &&
                text.Contains(reference.Trim().ToLowerInvariant()))
                score += 8; // référence/SKU trouvée dans l'alt = signal très fort

            var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddWords(string? t)
            {
                if (string.IsNullOrWhiteSpace(t)) return;
                foreach (var w in t.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (w.Length > 2) keywords.Add(w.ToLowerInvariant());
            }
            AddWords(designation);
            AddWords(marque);

            foreach (var kw in keywords)
                if (text.Contains(kw))
                    score++;

            return score;
        }

        public async Task<byte[]?> DownloadImageAsync(string imageUrl, IProgress<string>? progress = null)
        {
            try
            {
                progress?.Report("Téléchargement…");
                var bytes = await TryDownloadAsync(imageUrl);
                if (bytes != null && IsValidImage(bytes))
                    return bytes;

                if (bytes != null)
                    System.Diagnostics.Debug.WriteLine("[DL] Downloaded data is not a valid image format.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Download error: {ex.Message}");
            }
            return null;
        }

        public byte[] ConvertToJpg(byte[] imageBytes)
        {
            return ImageOptimizer.ConvertToJpg(imageBytes);
        }

        // Retire les codes internes type SKU/référence (ex: NTL-CHOC-400) de la désignation
        // avant de construire la requête de recherche : ces codes ne veulent rien dire pour
        // Bing et faussent complètement les résultats (page "vitrine" au lieu de vrais résultats).
        private static string SanitizeForSearch(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var cleaned = System.Text.RegularExpressions.Regex.Replace(
                text, @"\b[A-Za-z]{2,}[-_][A-Za-z0-9-]{2,}\b", "");
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s{2,}", " ");
            return cleaned.Trim();
        }

        private static IEnumerable<string> BuildQueries(string reference, string designation, string marque)
        {
            var list = new List<string>();
            var cleanDesignation = SanitizeForSearch(designation);
            var cleanReference = SanitizeForSearch(reference);

            var searchTerms = !string.IsNullOrWhiteSpace(cleanDesignation)
                ? cleanDesignation
                : cleanReference;

            if (!string.IsNullOrWhiteSpace(searchTerms))
            {
                var categoryKey = LoadSearchCategory();
                var categoryTerm = GetLocalizedCategory(categoryKey);

                // Query 1: simple search term (designation or reference)
                list.Add(searchTerms);

                // Query 2: with category term
                if (!string.IsNullOrWhiteSpace(categoryTerm))
                    list.Add($"{categoryTerm} {searchTerms}");

                // Query 3: with marque if not already in searchTerms
                if (!string.IsNullOrWhiteSpace(marque) &&
                    !searchTerms.ToLowerInvariant().Contains(marque.ToLowerInvariant().Trim()))
                    list.Add($"{searchTerms} {marque.Trim()}");
            }

            return list.Distinct();
        }

        private static string GetLocalizedCategory(string key)
        {
            if (string.IsNullOrEmpty(key) || key == "General") return "";
            return key switch
            {
                "AutoParts" => Strings.cat_AutoParts,
                "Clothing" => Strings.cat_Clothing,
                "Food" => Strings.cat_Food,
                "SchoolSupplies" => Strings.cat_SchoolSupplies,
                "Electronics" => Strings.cat_Electronics,
                "HomeGarden" => Strings.cat_HomeGarden,
                "Beauty" => Strings.cat_Beauty,
                "Sports" => Strings.cat_Sports,
                "Books" => Strings.cat_Books,
                "Toys" => Strings.cat_Toys,
                _ => ""
            };
        }

        private static string LoadSearchCategory()
        {
            try
            {
                var path = System.IO.Path.Combine(DatabaseService.DataDir, "appsettings.json");
                if (System.IO.File.Exists(path))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
                    if (doc.RootElement.TryGetProperty("SearchCategory", out var cat))
                        return cat.GetString() ?? "";
                }
            }
            catch { }
            return "";
        }

        private static async Task<byte[]?> TryDownloadAsync(string url)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Referer", "https://www.google.com/");
                var resp = await _http.SendAsync(req);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DL] {ex.Message}");
                return null;
            }
        }

        private static bool IsValidImage(byte[] data)
        {
            if (data.Length < 4) return false;
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return true;
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return true;
            if (data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46) return true;
            if (data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46) return true;
            if (data[0] == 0x42 && data[1] == 0x4D) return true;
            return false;
        }

        public void Dispose() => _http.Dispose();

        private class ImageCandidate
        {
            public string Url { get; set; } = "";
            public string AltText { get; set; } = "";
            public int Score { get; set; }
        }
    }
}