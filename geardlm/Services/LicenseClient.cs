using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Services
{
    /// <summary>
    /// Best-effort, privacy-respecting telemetry that reports license/state
    /// changes to the Nexus Soft monitoring server. It is silent unless the
    /// caller explicitly chooses to alert the user (trial start / purchase).
    /// State transitions are deduplicated locally so we never spam the server.
    /// </summary>
    public static class LicenseClient
    {
        // Store the monitor state in the same folder as the rest of the app
        // settings (dbconfig.json, server_prefs.json, ...) instead of a separate
        // %LOCALAPPDATA%\Nexus directory.
        private static readonly string StateDir = Nexus.DatabaseService.DataDir;
        private static readonly string StatePath = Path.Combine(StateDir, "license_monitor.json");

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        static LicenseClient()
        {
            try
            {
                var baseUrl = GetConfig("LicenseMonBaseUrl", "http://localhost:5136").TrimEnd('/');
                var key = GetConfig("LicenseMonApiKey", "");
                Http.DefaultRequestHeaders.UserAgent.ParseAdd("Nexus-Desktop/1.0");
                if (!string.IsNullOrWhiteSpace(key))
                {
                    Http.DefaultRequestHeaders.TryAddWithoutValidation("X-Device-Key", key);
                }
                BaseUrl = baseUrl;
            }
            catch
            {
                BaseUrl = "http://localhost:5136";
            }
        }

        /// <summary>Base URL of the Nexus Soft license monitoring server.</summary>
        public static string BaseUrl { get; private set; }

        /// <summary>True when the configured monitoring server is reachable.</summary>
        public static async Task<bool> HasConnectionAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return false;
            }
            try
            {
                using var msg = new HttpRequestMessage(HttpMethod.Options, BaseUrl);
                msg.Headers.TryAddWithoutValidation("User-Agent", "Nexus-Desktop/1.0");
                using var resp = await Http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
                return resp.IsSuccessStatusCode || (int)resp.StatusCode >= 400;
            }
            catch
            {
                return false;
            }
        }

        // ---- Low-level POSTs ----

        private static async Task<JsonElement?> PostAsync(string path, object payload, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            try
            {
                var json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await Http.PostAsync(BaseUrl + path, content, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }
                var text = await resp.Content.ReadAsStringAsync(ct);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    return doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Like <see cref="PostAsync"/> but also surfaces non-success responses
        /// (e.g. 409 username taken, 401 wrong password) so callers can tell a
        /// real server error apart from "no internet". Returns null ONLY when the
        /// server could not be reached at all.
        /// </summary>
        private static async Task<(int Status, JsonElement? Body)?> PostWithStatusAsync(string path, object payload, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            try
            {
                var json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await Http.PostAsync(BaseUrl + path, content, ct);
                var text = await resp.Content.ReadAsStringAsync(ct);
                JsonElement? body = null;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        body = doc.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        body = null;
                    }
                }
                return ((int)resp.StatusCode, body);
            }
            catch
            {
                return null;
            }
        }

        // ---- Monitor state ----

        private sealed class MonitorState
        {
            public string? LastEvent { get; set; }
            public string? LicenseKey { get; set; }
        }

        private static MonitorState ReadState()
        {
            try
            {
                // Migrate any state previously stored in the old %LOCALAPPDATA%\Nexus
                // folder into the app settings folder.
                var oldPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Nexus", "license_monitor.json");
                if (!File.Exists(StatePath) && File.Exists(oldPath))
                {
                    try
                    {
                        Directory.CreateDirectory(StateDir);
                        File.Copy(oldPath, StatePath, true);
                        File.Delete(oldPath);
                    }
                    catch { }
                }

                if (!File.Exists(StatePath))
                {
                    return new MonitorState();
                }
                var json = File.ReadAllText(StatePath);
                return JsonSerializer.Deserialize<MonitorState>(json) ?? new MonitorState();
            }
            catch
            {
                return new MonitorState();
            }
        }

        private static void SaveState(MonitorState state)
        {
            try
            {
                if (!Directory.Exists(StateDir))
                {
                    Directory.CreateDirectory(StateDir);
                }
                File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
            }
            catch { }
        }

        private static string LastEvent
        {
            get => ReadState().LastEvent ?? "";
            set
            {
                // Preserve the device LicenseKey when updating LastEvent —
                // overwriting with a fresh MonitorState used to erase it.
                var st = ReadState();
                st.LastEvent = value;
                SaveState(st);
            }
        }

        // ---- Public monitoring entry point (called at startup) ----

        /// <summary>
        /// Registers the machine with the server (assigns a per-device key and
        /// records FirstSeenAt) and reports the current license state once.
        /// Best-effort and silent. Call once on application start.
        /// </summary>
        public static async Task ReportStartupAsync(CancellationToken ct = default)
        {
            // Always (re)ensure the device exists on the server; register is
            // idempotent and records FirstSeenAt for first open.
            await RegisterDeviceAsync(ct);

            var statusCode = ToEventCode(LicenseService.Status);
            if (statusCode == null)
            {
                return;
            }
            await SendEventOnceAsync(statusCode, ct);
        }

        private static async Task<JsonElement?> RegisterDeviceAsync(CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            string machineId = LicenseService.HWID;
            string deviceName = Environment.MachineName;
            var payload = new { MachineId = machineId, DeviceName = deviceName };
            var result = await PostAsync("/api/license/register", payload, ct);
            if (result is not null && result.Value.TryGetProperty("licenseKey", out var key) &&
                key.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(key.GetString()))
            {
                // Remember the device's server key so later state changes use it.
                if (ReadState() is var st)
                {
                    st.LicenseKey = key.GetString();
                    SaveState(st);
                }
            }
            return result;
        }

        private static async Task<bool> SendEventOnceAsync(string eventCode, CancellationToken ct)
        {
            // Only transmit when the event actually changed (prevents spam per launch).
            if (eventCode == LastEvent)
            {
                return true;
            }
            var ok = await SendEventAsync(eventCode, ct);
            if (ok)
            {
                LastEvent = eventCode;
            }
            return ok;
        }

        /// <summary>Fire-and-forget event report (TrialExpired / Tampered / etc).</summary>
        public static void ReportBackground(string eventCode)
        {
            if (string.IsNullOrWhiteSpace(eventCode) || eventCode == LastEvent)
            {
                return;
            }
            _ = Task.Run(async () =>
            {
                if (await SendEventAsync(eventCode))
                {
                    LastEvent = eventCode;
                }
            });
        }

        /// <summary>
        /// Reports a trial activation to the site. Returns true when the site
        /// confirmed the trial; false when there was no connection or it was already used.
        /// </summary>
        public static async Task<bool> ReportTrialAsync(CancellationToken ct = default)
        {
            var ok = await SendEventAsync("TrialStarted", ct);
            if (ok)
            {
                LastEvent = "TrialStarted";
            }
            return ok;
        }

        /// <summary>
        /// Reports a Pro purchase/activation to the site. Returns true when the
        /// site confirmed; false when offline or rejected.
        /// </summary>
        public static async Task<bool> ReportPurchaseAsync(CancellationToken ct = default)
        {
            var ok = await SendEventAsync("ProPurchased", ct);
            if (ok)
            {
                LastEvent = "ProPurchased";
            }
            return ok;
        }

        private static async Task<bool> SendEventAsync(string eventCode, CancellationToken ct = default)
        {
            var key = ReadState().LicenseKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                // Ensure device registered first.
                var reg = await RegisterDeviceAsync(ct);
                if (reg is not null && !string.IsNullOrWhiteSpace(ReadState().LicenseKey))
                {
                    key = ReadState().LicenseKey;
                }
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }
            // map: Trial -> /api/license/trial ; purchase -> /api/license/activate ; else /api/license/report
            return eventCode switch
            {
                "TrialStarted" => await PostAsync("/api/license/trial",
                    new { MachineId = LicenseService.HWID, LicenseKey = key }, ct) is not null,
                "ProPurchased" => await PostAsync("/api/license/activate",
                    new { MachineId = LicenseService.HWID, LicenseKey = key, PackageName = "Pro" }, ct) is not null,
                _ => await PostAsync("/api/license/report",
                    new { MachineId = LicenseService.HWID, LicenseKey = key, Event = eventCode }, ct) is not null,
            };
        }

        private static string? ToEventCode(LicenseStatus status)
        {
            return status switch
            {
                LicenseStatus.Unlicensed => null,
                LicenseStatus.Trial => "TrialStarted",
                LicenseStatus.Wholesale or LicenseStatus.Retail => "ProPurchased",
                LicenseStatus.Expired => "TrialExpired",
                LicenseStatus.Tampered => "Tampered",
                _ => null
            };
        }

        /// <summary>
        /// Requests a self-service trial from the site using the customer's site
        /// account. On success the site returns a signed Base64 trial license plus
        /// the account profile used to create the local app user and shop info.
        /// Throws when the server is unreachable so the caller can prompt the user
        /// to check their internet connection.
        /// </summary>
        public static async Task<TrialResult?> RequestTrialAsync(string username, string password,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            var payload = new
            {
                Username = username,
                Password = password,
                MachineId = LicenseService.HWID,
                DeviceName = Environment.MachineName
            };
            var json = JsonSerializer.Serialize(payload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(BaseUrl + "/api/license/request-trial", content, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;

                if (!resp.IsSuccessStatusCode)
                {
                    var msg = root.TryGetProperty("message", out var m) ? m.GetString() : null;
                    return new TrialResult { Ok = false, Error = msg ?? $"HTTP{(int)resp.StatusCode}" };
                }

                if (!root.TryGetProperty("ok", out var ok) || ok.GetBoolean() != true)
                {
                    return new TrialResult { Ok = false, Error = "UnexpectedResponse" };
                }

                var result = new TrialResult
                {
                    Ok = true,
                    LicenseBase64 = root.GetProperty("licenseBase64").GetString() ?? "",
                    TrialExpiresAt = root.TryGetProperty("trialExpiresAt", out var te)
                        ? (te.ValueKind == JsonValueKind.String ? te.GetDateTime() : (DateTime?)null)
                        : null,
                    TrialDays = root.TryGetProperty("trialDays", out var td) ? td.GetInt32() : 7
                };

                if (root.TryGetProperty("account", out var acc))
                {
                    result.UserName = acc.TryGetProperty("userName", out var un) ? un.GetString() ?? "" : username;
                    result.FullName = acc.TryGetProperty("fullName", out var fn) ? fn.GetString() ?? "" : "";
                    result.Email = acc.TryGetProperty("email", out var em) ? em.GetString() ?? "" : "";
                    result.Phone = acc.TryGetProperty("phoneNumber", out var ph) ? ph.GetString() ?? "" : "";
                    result.City = acc.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : "";
                    result.Address = acc.TryGetProperty("address", out var ad) ? ad.GetString() ?? "" : "";
                }
                return result;
            }
            catch (JsonException)
            {
                return new TrialResult { Ok = false, Error = "InvalidResponse" };
            }
        }

        /// <summary>
        /// Registers a new site account from the desktop app and binds this
        /// machine to it in one call. Used ONLY for a direct purchase (no trial
        /// was used), where the customer has no site account yet. Returns null
        /// when the server is unreachable so the caller can tell the user to
        /// check their internet connection.
        /// </summary>
        public static async Task<RegisterAccountResult?> RegisterAccountAsync(string username, string fullName,
            string email, string phone, string city, string address, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            var key = ReadState().LicenseKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                var reg = await RegisterDeviceAsync(ct);
                if (reg is not null && !string.IsNullOrWhiteSpace(ReadState().LicenseKey))
                {
                    key = ReadState().LicenseKey;
                }
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            var payload = new
            {
                MachineId = LicenseService.HWID,
                LicenseKey = key,
                DeviceName = Environment.MachineName,
                Username = username,
                FullName = fullName,
                Email = email,
                Phone = phone,
                City = city,
                Address = address,
                Password = password
            };
            var raw = await PostWithStatusAsync("/api/license/register-account", payload, ct);
            if (raw is null)
            {
                // Server unreachable — that is a genuine offline situation.
                return null;
            }
            var body = raw.Value.Body;
            if (body is null || !body.Value.TryGetProperty("ok", out var ok) || ok.GetBoolean() != true)
            {
                var msg = body is { } b && b.TryGetProperty("message", out var m) ? m.GetString() : null;
                return new RegisterAccountResult { Ok = false, Error = msg ?? "RegisterFailed", Status = raw.Value.Status };
            }
            var acc = body.Value.TryGetProperty("account", out var a) ? a : default;
            return new RegisterAccountResult
            {
                Ok = true,
                UserName = acc.TryGetProperty("userName", out var un) ? un.GetString() ?? "" : username,
                FullName = acc.TryGetProperty("fullName", out var fn) ? fn.GetString() ?? "" : fullName,
                Email = acc.TryGetProperty("email", out var em) ? em.GetString() ?? "" : email,
                Phone = acc.TryGetProperty("phoneNumber", out var ph) ? ph.GetString() ?? "" : phone,
                City = acc.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : city,
                Address = acc.TryGetProperty("address", out var ad) ? ad.GetString() ?? "" : address,
                Password = password
            };
        }

        /// <summary>
        /// Signs in with an EXISTING site account after a direct purchase (no
        /// trial used): validates the credentials on the site and binds this
        /// machine to the account. Returns null when the server is unreachable;
        /// otherwise <see cref="RegisterAccountResult.Ok"/> is false with a
        /// machine-readable error such as "InvalidCredentials".
        /// </summary>
        public static async Task<RegisterAccountResult?> LoginWithAccountAsync(string username, string password,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl))
            {
                return null;
            }
            var payload = new
            {
                MachineId = LicenseService.HWID,
                DeviceName = Environment.MachineName,
                Username = username,
                Password = password
            };
            var raw = await PostWithStatusAsync("/api/license/account-login", payload, ct);
            if (raw is null)
            {
                return null;
            }
            var body = raw.Value.Body;
            if (body is null || !body.Value.TryGetProperty("ok", out var ok) || ok.GetBoolean() != true)
            {
                var msg = body is { } b && b.TryGetProperty("message", out var m) ? m.GetString() : null;
                return new RegisterAccountResult { Ok = false, Error = msg ?? "InvalidCredentials", Status = raw.Value.Status };
            }
            var acc = body.Value.TryGetProperty("account", out var a) ? a : default;
            return new RegisterAccountResult
            {
                Ok = true,
                UserName = acc.TryGetProperty("userName", out var un) ? un.GetString() ?? "" : username,
                FullName = acc.TryGetProperty("fullName", out var fn) ? fn.GetString() ?? "" : "",
                Email = acc.TryGetProperty("email", out var em) ? em.GetString() ?? "" : "",
                Phone = acc.TryGetProperty("phoneNumber", out var ph) ? ph.GetString() ?? "" : "",
                City = acc.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : "",
                Address = acc.TryGetProperty("address", out var ad) ? ad.GetString() ?? "" : "",
                Password = password
            };
        }

        private static string GetConfig(string key, string fallback)
        {
            try
            {
                var val = System.Configuration.ConfigurationManager.AppSettings[key];
                return string.IsNullOrWhiteSpace(val) ? fallback : val!;
            }
            catch
            {
                return fallback;
            }
        }
    }

    /// <summary>Result of a self-service trial request, mirroring the site's response.</summary>
    public sealed class TrialResult
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public string LicenseBase64 { get; set; } = "";
        public DateTime? TrialExpiresAt { get; set; }
        public int TrialDays { get; set; } = 7;
        public string UserName { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string City { get; set; } = "";
        public string Address { get; set; } = "";
    }

    /// <summary>Result of a direct-purchase site account registration.</summary>
    public sealed class RegisterAccountResult
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public int Status { get; set; }
        public string UserName { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string City { get; set; } = "";
        public string Address { get; set; } = "";
        public string Password { get; set; } = "";
    }
}