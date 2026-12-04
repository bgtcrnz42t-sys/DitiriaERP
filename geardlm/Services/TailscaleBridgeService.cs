using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Services
{
    /// <summary>
    /// Production-grade Tailscale Funnel Bridge Service for Nexus Desktop.
    /// Manages silent unattended installation, activation, permanent background funneling,
    /// and live health verification without requiring customer accounts or manual setup.
    /// </summary>
    public static class TailscaleBridgeService
    {
        public const string DefaultDownloadUrl = "https://github.com/bgtcrnz42t-sys/Requairment/releases/download/v5.0.4/tailscale-setup-1.104.7.exe";
        private static readonly string ConfigPath = Path.Combine(DatabaseService.DataDir, "tailscale_cloud.json");
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly SemaphoreSlim _funnelCheckLock = new(1, 1);

        public static bool IsActivated { get; private set; }
        public static bool IsFunnelActive { get; private set; }
        public static string? ShopId { get; private set; }
        public static string? PublicUrl { get; private set; }
        public static string? LastError { get; private set; }
        public static string? FunnelEnableUrl { get; private set; }
        public static DateTime? LastCheckUtc { get; private set; }

        public static event Action? StateChanged;

        private class TailscaleConfig
        {
            public bool IsActivated { get; set; }
            public bool IsFunnelActive { get; set; }
            public string? ShopId { get; set; }
            public string? PublicUrl { get; set; }
            public string? CustomDownloadUrl { get; set; }
            public DateTime? LastCheckUtc { get; set; }
        }

        static TailscaleBridgeService()
        {
            LoadConfig();
            Task.Run(() => CleanUpGuiAndAutostart());
        }

        /// <summary>
        /// Silently suppresses the interactive Tailscale GUI (tailscale-ipn),
        /// removes Desktop/Startup shortcuts and autostart registry keys so the client
        /// operates 100% unattended as a silent Windows background service.
        /// </summary>
        public static void CleanUpGuiAndAutostart()
        {
            try
            {
                // 1. Terminate any interactive GUI processes (tailscale-ipn)
                foreach (var proc in Process.GetProcessesByName("tailscale-ipn"))
                {
                    try { proc.Kill(); } catch { }
                }

                // 2. Remove from Startup folders (both common and current user)
                try
                {
                    string commonStartup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Tailscale.lnk");
                    if (File.Exists(commonStartup)) File.Delete(commonStartup);
                }
                catch { }

                try
                {
                    string userStartup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Tailscale.lnk");
                    if (File.Exists(userStartup)) File.Delete(userStartup);
                }
                catch { }

                // 3. Remove from Run registry keys if present
                try
                {
                    using var rk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                    rk?.DeleteValue("Tailscale", false);
                }
                catch { }

                try
                {
                    using var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                    rk?.DeleteValue("Tailscale", false);
                }
                catch { }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("TailscaleBridge", "Failed to cleanup GUI autostart", ex);
            }
        }

        public static void LoadConfig()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<TailscaleConfig>(json);
                    if (cfg != null)
                    {
                        IsActivated = cfg.IsActivated;
                        IsFunnelActive = cfg.IsFunnelActive;
                        ShopId = cfg.ShopId;
                        PublicUrl = cfg.PublicUrl;
                        LastCheckUtc = cfg.LastCheckUtc;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("TailscaleBridge", "Failed to load Tailscale config", ex);
            }
        }

        public static void SaveConfig()
        {
            try
            {
                var cfg = new TailscaleConfig
                {
                    IsActivated = IsActivated,
                    IsFunnelActive = IsFunnelActive,
                    ShopId = ShopId,
                    PublicUrl = PublicUrl,
                    LastCheckUtc = LastCheckUtc
                };
                string json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigPath, json);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("TailscaleBridge", "Failed to save Tailscale config", ex);
            }
        }

        /// <summary>
        /// Locates the installed tailscale.exe executable on this PC.
        /// </summary>
        public static string? GetTailscaleExePath()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
                Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files", "Tailscale", "tailscale.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "tailscale.exe")
            };

            foreach (var path in candidates)
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;
            }

            // Check PATH environment
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "where",
                    Arguments = "tailscale.exe",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string output = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit();
                    if (!string.IsNullOrEmpty(output) && File.Exists(output))
                        return output;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Checks if Tailscale is installed on this PC.
        /// </summary>
        public static bool IsInstalled => !string.IsNullOrEmpty(GetTailscaleExePath());

        /// <summary>
        /// Checks if the Windows background service 'Tailscale' is running.
        /// </summary>
        public static bool IsServiceRunning
        {
            get
            {
                try
                {
                    using var sc = new ServiceController("Tailscale");
                    return sc.Status == ServiceControllerStatus.Running;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Downloads the Tailscale setup MSI with live progress reporting.
        /// </summary>
        public static async Task<(bool Success, string Message, string? FilePath)> DownloadInstallerAsync(
            string? downloadUrl = null,
            IProgress<(double Percent, long DownloadedBytes, long TotalBytes)>? progress = null,
            CancellationToken ct = default)
        {
            string url = !string.IsNullOrWhiteSpace(downloadUrl) ? downloadUrl.Trim() : DefaultDownloadUrl;
            string tempDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ditiria", "Temp");
            Directory.CreateDirectory(tempDir);

            string fileName = "tailscale-setup.exe";
            try
            {
                var uri = new Uri(url);
                string seg = Path.GetFileName(uri.LocalPath);
                if (!string.IsNullOrEmpty(seg)) fileName = seg;
            }
            catch { }

            string destinationFile = Path.Combine(tempDir, fileName);

            try
            {
                using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                long totalBytes = response.Content.Headers.ContentLength ?? -1;
                using var contentStream = await response.Content.ReadAsStreamAsync(ct);
                using var fileStream = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

                var buffer = new byte[8192];
                long totalDownloaded = 0;
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, bytesRead, ct);
                    totalDownloaded += bytesRead;

                    if (totalBytes > 0 && progress != null)
                    {
                        double percent = Math.Round((double)totalDownloaded / totalBytes * 100, 1);
                        progress.Report((percent, totalDownloaded, totalBytes));
                    }
                }

                AppLogger.Info("TailscaleBridge", $"Downloaded installer successfully: {destinationFile} ({totalDownloaded} bytes)");
                return (true, "تم تنزيل المحرك السحابي بنجاح.", destinationFile);
            }
            catch (OperationCanceledException)
            {
                return (false, "تم إلغاء عملية التنزيل.", null);
            }
            catch (Exception ex)
            {
                AppLogger.Error("TailscaleBridge", "Failed to download installer", ex);
                return (false, $"فشل تنزيل المحرك: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Silently installs Tailscale (EXE or MSI) with UAC elevation.
        /// </summary>
        public static async Task<(bool Success, string Message)> InstallAsync(string? installerPath = null)
        {
            string targetPath = installerPath ?? "";
            if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath))
            {
                string tempDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ditiria", "Temp");
                string[] possibleFiles = new[]
                {
                    Path.Combine(tempDir, "tailscale-setup-1.104.7.exe"),
                    Path.Combine(tempDir, "tailscale-setup.exe"),
                    Path.Combine(tempDir, "tailscale-setup.msi"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "tailscale-setup-1.104.7.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "tailscale-setup.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "tailscale-setup.msi")
                };

                foreach (var p in possibleFiles)
                {
                    if (File.Exists(p)) { targetPath = p; break; }
                }

                if (string.IsNullOrEmpty(targetPath))
                    return (false, "ملف التثبيت غير موجود. يرجى تنزيله أولاً.");
            }

            try
            {
                AppLogger.Info("TailscaleBridge", $"Starting silent installation from: {targetPath}");

                ProcessStartInfo psi;
                if (targetPath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = "msiexec.exe",
                        Arguments = $"/i \"{targetPath}\" /qn TS_NOLAUNCH=true TS_UNATTENDEDMODE=always",
                        Verb = "runas",
                        UseShellExecute = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                }
                else
                {
                    // Tailscale .exe installer (WiX Burn bundle)
                    psi = new ProcessStartInfo
                    {
                        FileName = targetPath,
                        Arguments = "/install /quiet /norestart TS_NOLAUNCH=true TS_UNATTENDEDMODE=always",
                        Verb = "runas",
                        UseShellExecute = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                }

                using var proc = Process.Start(psi);
                if (proc == null)
                    return (false, "تعذر تشغيل مثبت ويندوز.");

                await proc.WaitForExitAsync();
                CleanUpGuiAndAutostart();

                if (proc.ExitCode != 0 && proc.ExitCode != 3010)
                {
                    return (false, $"فشل التثبيت (رمز الخطأ: {proc.ExitCode}). يرجى التأكد من قبول صلاحيات المسؤول.");
                }

                // Wait up to 10 seconds for service and executable to be registered
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(500);
                    if (IsInstalled) break;
                }

                if (!IsInstalled)
                    return (false, "اكتمل التثبيت لكن تعذر العثور على tailscale.exe.");

                // Ensure service is running
                try
                {
                    using var sc = new ServiceController("Tailscale");
                    if (sc.Status != ServiceControllerStatus.Running && sc.Status != ServiceControllerStatus.StartPending)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                    }
                }
                catch { }

                CleanUpGuiAndAutostart();
                AppLogger.Info("TailscaleBridge", "Tailscale installed and verified successfully.");
                return (true, "تم تثبيت محرك الاتصال السحابي بنجاح.");
            }
            catch (Exception ex)
            {
                AppLogger.Error("TailscaleBridge", "Failed to install Tailscale MSI", ex);
                return (false, $"فشل التثبيت: {ex.Message}");
            }
        }

        /// <summary>
        /// Normalizes any store name or slug into a DNS-safe lowercase Tailscale hostname label.
        /// Falls back cleanly to a machine-based slug when input contains no ASCII alphanumeric characters.
        /// </summary>
        public static string SanitizeShopId(string? rawName, string? fallback = null)
        {
            string input = (rawName ?? "").Trim();
            if (!string.IsNullOrEmpty(input))
            {
                string decomposed = input.Normalize(NormalizationForm.FormD);
                var sb = new StringBuilder(decomposed.Length);
                bool lastDash = false;
                foreach (char c in decomposed)
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                        continue;

                    char lower = char.ToLowerInvariant(c);
                    if ((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9'))
                    {
                        sb.Append(lower);
                        lastDash = false;
                    }
                    else if ((char.IsWhiteSpace(lower) || lower == '-' || lower == '_' || lower == '.') && !lastDash && sb.Length > 0)
                    {
                        sb.Append('-');
                        lastDash = true;
                    }
                }

                string slug = sb.ToString().Trim('-');
                if (slug.Length > 63)
                    slug = slug[..63].Trim('-');
                if (!string.IsNullOrEmpty(slug))
                    return slug;
            }

            if (fallback != null)
                return fallback;

            string hostSlug = SanitizeShopId(Environment.MachineName, "");
            return string.IsNullOrEmpty(hostSlug) ? "ditiria-shop" : $"ditiria-shop-{hostSlug}";
        }

        /// <summary>
        /// Suggests a default cloud Shop ID derived from the store's real <c>AppSettings.ShopName</c>,
        /// while letting the system admin customize or replace it at any time.
        /// </summary>
        public static string GetSuggestedShopId(string? overrideShopName = null)
        {
            string? realShopName = overrideShopName;
            if (string.IsNullOrWhiteSpace(realShopName))
            {
                try
                {
                    var dt = DatabaseService.Query("SELECT FIRST 1 ShopName FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                    if (dt.Rows.Count > 0 && dt.Rows[0]["ShopName"] != DBNull.Value)
                        realShopName = dt.Rows[0]["ShopName"]?.ToString();
                }
                catch { }
            }

            return SanitizeShopId(realShopName);
        }

        /// <summary>
        /// Silently activates Tailscale using the provided auth key and shop ID.
        /// </summary>
        public static async Task<(bool Success, string Message)> ActivateAsync(string authKey, string shopId)
        {
            string? exe = GetTailscaleExePath();
            if (string.IsNullOrEmpty(exe))
                return (false, "محرك الاتصال السحابي غير مثبت على هذا الجهاز.");

            if (string.IsNullOrWhiteSpace(authKey))
                return (false, "يرجى إدخال مفتاح التفعيل السحابي.");

            authKey = authKey.Trim();
            string sanitized = SanitizeShopId(shopId, fallback: "ditiria-pos-" + Guid.NewGuid().ToString("N")[..6]);

            try
            {
                AppLogger.Info("TailscaleBridge", $"Activating node with hostname '{sanitized}'");

                // Execute: tailscale.exe up --auth-key="key" --hostname="shopId" --unattended --accept-routes=false
                var (exitCode, stdout, stderr) = await RunTailscaleCommandAsync($"up --auth-key=\"{authKey}\" --hostname=\"{sanitized}\" --unattended --accept-routes=false");

                if (exitCode != 0)
                {
                    string err = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                    AppLogger.Warn("TailscaleBridge", $"Activation failed (code {exitCode}): {err}");

                    if (err.Contains("invalid", StringComparison.OrdinalIgnoreCase) || err.Contains("expired", StringComparison.OrdinalIgnoreCase))
                        return (false, "مفتاح التفعيل غير صالح أو انتهت صلاحيته.");

                    return (false, $"تعذر التفعيل السحابي: {err}");
                }

                IsActivated = true;
                ShopId = sanitized;
                string? liveDns = await GetSelfDnsUrlAsync();
                if (!string.IsNullOrEmpty(liveDns))
                    PublicUrl = liveDns;
                CleanUpGuiAndAutostart();
                SaveConfig();
                StateChanged?.Invoke();

                AppLogger.Info("TailscaleBridge", "Node activated successfully.");
                return (true, "تم تفعيل الاتصال السحابي بنجاح.");
            }
            catch (Exception ex)
            {
                AppLogger.Error("TailscaleBridge", "Activation exception", ex);
                return (false, $"حدث خطأ أثناء التفعيل: {ex.Message}");
            }
        }

        /// <summary>
        /// Changes the Tailscale machine hostname (Shop ID) even after activation and rebinds
        /// Funnel cleanly so no stale domain remains in <c>tailscale funnel status</c>.
        /// </summary>
        public static async Task<(bool Success, string Message, string? Url)> RenameShopAsync(string newShopName, int port = 5001)
        {
            string? exe = GetTailscaleExePath();
            if (string.IsNullOrEmpty(exe))
                return (false, "محرك الاتصال السحابي غير مثبت على هذا الجهاز.", null);

            string sanitized = SanitizeShopId(newShopName, fallback: "");
            if (string.IsNullOrWhiteSpace(sanitized))
                return (false, "يرجى إدخال اسم صالح بالأحرف الإنجليزية أو الأرقام (مثال: my-shop).", null);

            try
            {
                AppLogger.Info("TailscaleBridge", $"Renaming cloud shop hostname to '{sanitized}'");
                await ResetFunnelRoutesAsync();

                var (exitCode, stdout, stderr) = await RunTailscaleCommandAsync($"set --hostname=\"{sanitized}\"");
                if (exitCode != 0)
                {
                    string err = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                    AppLogger.Warn("TailscaleBridge", $"Rename hostname failed (code {exitCode}): {err}");
                    return (false, $"تعذر تغيير اسم المحل: {err}", PublicUrl);
                }

                string? updatedDns = null;
                for (int i = 0; i < 8; i++)
                {
                    updatedDns = await GetSelfDnsUrlAsync();
                    if (!string.IsNullOrEmpty(updatedDns) && updatedDns.Contains($"://{sanitized}.", StringComparison.OrdinalIgnoreCase))
                        break;
                    await Task.Delay(350);
                }

                ShopId = sanitized;
                if (!string.IsNullOrEmpty(updatedDns))
                    PublicUrl = updatedDns;

                SaveConfig();
                StateChanged?.Invoke();

                if (port > 0)
                {
                    var (funnelOk, funnelMsg, funnelUrl) = await EnableFunnelAsync(port);
                    if (!funnelOk)
                        return (true, $"تم تغيير الاسم إلى '{sanitized}' ولكن تعذر تفعيل Funnel: {funnelMsg}", PublicUrl);
                    return (true, string.Format(Nexus.Resources.Strings.qr_rename_shop_success, sanitized, funnelUrl ?? PublicUrl), funnelUrl ?? PublicUrl);
                }

                return (true, string.Format(Nexus.Resources.Strings.qr_rename_shop_success, sanitized, PublicUrl ?? sanitized), PublicUrl);
            }
            catch (Exception ex)
            {
                AppLogger.Error("TailscaleBridge", "RenameShop exception", ex);
                return (false, $"حدث خطأ أثناء تغيير اسم المحل: {ex.Message}", PublicUrl);
            }
        }

        private static async Task ResetFunnelRoutesAsync()
        {
            try { await RunTailscaleCommandAsync("serve reset"); } catch { }
            try { await RunTailscaleCommandAsync("funnel reset"); } catch { }
        }

        /// <summary>
        /// Enables persistent background funneling to the local Kestrel port.
        /// Clears any stale serve/funnel vhosts first so renamed hostnames bind cleanly.
        /// </summary>
        public static async Task<(bool Success, string Message, string? Url)> EnableFunnelAsync(int port = 5001)
        {
            string? exe = GetTailscaleExePath();
            if (string.IsNullOrEmpty(exe))
                return (false, "محرك الاتصال السحابي غير مثبت.", null);

            try
            {
                AppLogger.Info("TailscaleBridge", $"Enabling funnel to local port {port} via https+insecure");

                await ResetFunnelRoutesAsync();

                // tailscale.exe funnel --bg https+insecure://localhost:{port}
                var (exitCode, stdout, stderr) = await RunTailscaleCommandAsync($"funnel --bg https+insecure://localhost:{port}");

                if (exitCode != 0)
                {
                    string err = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                    AppLogger.Warn("TailscaleBridge", $"Funnel failed (code {exitCode}): {err}");

                    var match = Regex.Match(err, @"https://login\.tailscale\.com/f/funnel[^\s]+");
                    FunnelEnableUrl = match.Success ? match.Value : "https://login.tailscale.com/f/funnel";

                    string? selfDnsOnErr = await GetSelfDnsUrlAsync();
                    if (!string.IsNullOrEmpty(selfDnsOnErr))
                    {
                        PublicUrl = selfDnsOnErr;
                        SaveConfig();
                    }

                    if (err.Contains("Funnel is not enabled", StringComparison.OrdinalIgnoreCase) || err.Contains("ACL", StringComparison.OrdinalIgnoreCase) || err.Contains("permission", StringComparison.OrdinalIgnoreCase))
                        return (false, "ميزة Funnel غير مفعلة في حسابك في Tailscale.", PublicUrl);

                    return (false, $"تعذر تفعيل الرابط السحابي: {err}", PublicUrl);
                }

                string? selfDns = await GetSelfDnsUrlAsync();
                string? discoveredUrl = await DiscoverFunnelUrlAsync(selfDns) ?? selfDns;

                if (!string.IsNullOrEmpty(discoveredUrl))
                {
                    PublicUrl = discoveredUrl;
                    IsFunnelActive = true;
                    SaveConfig();
                    StateChanged?.Invoke();

                    AppLogger.Info("TailscaleBridge", $"Funnel active at: {PublicUrl}");
                    return (true, "تم تفعيل الرابط السحابي الدائم بنجاح.", PublicUrl);
                }

                return (false, "تم تفعيل الفانل ولكن تعذر استخراج الرابط العام.", null);
            }
            catch (Exception ex)
            {
                AppLogger.Error("TailscaleBridge", "EnableFunnel exception", ex);
                return (false, $"فشل تفعيل الرابط: {ex.Message}", null);
            }
        }

        public static async Task<bool> CheckAndUpdateFunnelStatusAsync(int port = 5001)
        {
            if (!await _funnelCheckLock.WaitAsync(0))
                return IsFunnelActive;

            try
            {
                string? prevUrl = PublicUrl;
                bool prevFunnel = IsFunnelActive;
                string? selfDns = await GetSelfDnsUrlAsync();
                string? discovered = await DiscoverFunnelUrlAsync(selfDns);
                if (!string.IsNullOrEmpty(discovered))
                {
                    bool changed = !string.Equals(prevUrl, discovered, StringComparison.OrdinalIgnoreCase) || !prevFunnel;
                    PublicUrl = discovered;
                    IsFunnelActive = true;
                    if (changed)
                    {
                        SaveConfig();
                        StateChanged?.Invoke();
                    }
                    return true;
                }

                // If Tailscale has a stale vhost from an earlier hostname, rebind Funnel to live Self.DNSName.
                if (IsActivated && !string.IsNullOrEmpty(selfDns))
                {
                    string? anyFunnel = await DiscoverFunnelUrlAsync(expectedBaseUrl: null);
                    if (!string.IsNullOrEmpty(anyFunnel) && !string.Equals(anyFunnel, selfDns, StringComparison.OrdinalIgnoreCase))
                    {
                        AppLogger.Info("TailscaleBridge", $"Migrating stale funnel route '{anyFunnel}' to current hostname '{selfDns}'");
                        await EnableFunnelAsync(port);
                        return IsFunnelActive;
                    }

                    if (!string.Equals(PublicUrl, selfDns, StringComparison.OrdinalIgnoreCase))
                    {
                        PublicUrl = selfDns;
                        SaveConfig();
                        StateChanged?.Invoke();
                    }
                }
            }
            catch { }
            finally
            {
                _funnelCheckLock.Release();
            }
            return IsFunnelActive;
        }

        public static async Task<string?> EnsurePublicUrlAsync()
        {
            string? dns = await GetSelfDnsUrlAsync();
            if (!string.IsNullOrEmpty(dns))
            {
                if (!string.Equals(PublicUrl, dns, StringComparison.OrdinalIgnoreCase))
                {
                    PublicUrl = dns;
                    SaveConfig();
                    StateChanged?.Invoke();
                }
                return PublicUrl;
            }
            return PublicUrl;
        }

        public static void SetPublicUrl(string? url)
        {
            PublicUrl = url;
            SaveConfig();
            StateChanged?.Invoke();
        }

        public static async Task<string?> GetSelfDnsUrlAsync()
        {
            try
            {
                var (sc, statusJson, _) = await RunTailscaleCommandAsync("status --json");
                if (sc == 0 && !string.IsNullOrEmpty(statusJson))
                {
                    using var doc = JsonDocument.Parse(statusJson);
                    if (doc.RootElement.TryGetProperty("Self", out var self))
                    {
                        if (self.TryGetProperty("HostName", out var hnProp))
                        {
                            string hn = (hnProp.GetString() ?? "").Trim();
                            if (!string.IsNullOrEmpty(hn))
                                ShopId = hn;
                        }

                        string dnsName = self.TryGetProperty("DNSName", out var dnsProp)
                            ? (dnsProp.GetString() ?? "").TrimEnd('.')
                            : "";
                        if (!string.IsNullOrEmpty(dnsName))
                        {
                            return $"https://{dnsName}";
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Discovers the active Funnel public URL from Tailscale CLI.
        /// When <paramref name="expectedBaseUrl"/> is provided, ignores stale vhosts from old hostnames.
        /// </summary>
        public static async Task<string?> DiscoverFunnelUrlAsync(string? expectedBaseUrl = null)
        {
            string? expectedHost = null;
            if (!string.IsNullOrWhiteSpace(expectedBaseUrl) && Uri.TryCreate(expectedBaseUrl, UriKind.Absolute, out var expUri))
                expectedHost = expUri.Host;

            try
            {
                var (exitCode, stdout, _) = await RunTailscaleCommandAsync("funnel status --json");
                if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(stdout);
                        if (doc.RootElement.TryGetProperty("Web", out var webProp) && webProp.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var entry in webProp.EnumerateObject())
                            {
                                string hostPort = entry.Name;
                                string hostOnly = hostPort.Split(':')[0].TrimEnd('.');
                                if (string.IsNullOrEmpty(hostOnly)) continue;

                                if (!string.IsNullOrEmpty(expectedHost) && !string.Equals(hostOnly, expectedHost, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                if (doc.RootElement.TryGetProperty("AllowFunnel", out var allowProp) &&
                                    allowProp.TryGetProperty(hostPort, out var allowedVal) &&
                                    allowedVal.ValueKind == JsonValueKind.False)
                                {
                                    continue;
                                }

                                return $"https://{hostOnly}";
                            }
                        }

                        if (doc.RootElement.TryGetProperty("URL", out var urlProp))
                        {
                            string? u = urlProp.GetString()?.TrimEnd('/');
                            if (!string.IsNullOrEmpty(u))
                            {
                                if (string.IsNullOrEmpty(expectedHost) || u.Contains(expectedHost, StringComparison.OrdinalIgnoreCase))
                                    return u;
                            }
                        }
                    }
                    catch { }
                }

                // Fallback: plain text status with Regex
                var (_, textOut, _) = await RunTailscaleCommandAsync("funnel status");
                foreach (Match match in Regex.Matches(textOut, @"https://[a-zA-Z0-9.-]+\.ts\.net", RegexOptions.IgnoreCase))
                {
                    string candidate = match.Value.TrimEnd('/');
                    if (string.IsNullOrEmpty(expectedHost) || candidate.Contains(expectedHost, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Performs live ping verification against the public funnel URL.
        /// </summary>
        public static async Task<(bool Reachable, string Message)> VerifyHealthAsync()
        {
            if (string.IsNullOrEmpty(PublicUrl))
                return (false, "الرابط السحابي غير محدد.");

            string pingUrl = $"{PublicUrl.TrimEnd('/')}/api/ping";

            try
            {
                using var response = await _httpClient.GetAsync(pingUrl);
                if (response.IsSuccessStatusCode)
                {
                    LastCheckUtc = DateTime.UtcNow;
                    SaveConfig();
                    return (true, "الاتصال السحابي نشط وسريع ومحمي 100%.");
                }

                return (false, $"الرابط غير متاح حالياً (رمز الحالة: {(int)response.StatusCode}).");
            }
            catch (Exception ex)
            {
                return (false, $"تعذر الوصول للرابط السحابي: {ex.Message}");
            }
        }

        /// <summary>
        /// Disables the background Funnel.
        /// </summary>
        public static async Task<(bool Success, string Message)> DisableFunnelAsync()
        {
            try
            {
                await ResetFunnelRoutesAsync();
                IsFunnelActive = false;
                SaveConfig();
                StateChanged?.Invoke();
                return (true, "تم إيقاف الرابط السحابي.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>
        /// Logs out and resets the node connection.
        /// </summary>
        public static async Task<(bool Success, string Message)> LogoutAsync()
        {
            try
            {
                await ResetFunnelRoutesAsync();
                await RunTailscaleCommandAsync("logout");
                IsActivated = false;
                IsFunnelActive = false;
                ShopId = null;
                PublicUrl = null;
                SaveConfig();
                StateChanged?.Invoke();
                return (true, "تم تسجيل الخروج وإلغاء تفعيل السحاب.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static async Task<(int ExitCode, string StdOut, string StdErr)> RunTailscaleCommandAsync(string arguments)
        {
            string? exe = GetTailscaleExePath();
            if (string.IsNullOrEmpty(exe))
                return (-1, "", "tailscale.exe not found");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return (-1, "", "Failed to start process");

            string stdout = await proc.StandardOutput.ReadToEndAsync();
            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            return (proc.ExitCode, stdout, stderr);
        }
    }
}
