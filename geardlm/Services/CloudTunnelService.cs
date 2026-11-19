using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Services
{
    /// <summary>
    /// High-performance zero-knowledge Cloud Mesh Tunnel Service.
    /// Manages local high-speed Cloudflare Tunnel and registers dynamic session
    /// with the central gateway so mobile devices have a fixed, permanent URL.
    /// </summary>
    public static class CloudTunnelService
    {
        private static readonly string ConfigPath = Path.Combine(DatabaseService.DataDir, "api_cloud.json");
        private static Process? _tunnelProcess;
        private static CancellationTokenSource? _cts;
        private static Task? _heartbeatTask;
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly Regex _urlRegex = new Regex(@"https://[a-zA-Z0-9-]+\.trycloudflare\.com", RegexOptions.Compiled);

        public static bool IsEnabled { get; private set; } = true;
        public static bool IsConnected { get; private set; }
        public static string GatewayUrl { get; set; } = "https://gateway.imadslm7.workers.dev";
        public static string? ActiveTunnelUrl { get; private set; }
        public static string? LastError { get; private set; }

        public static event Action<bool>? StateChanged;

        private class CloudConfig
        {
            public bool Enabled { get; set; }
            public string? GatewayUrl { get; set; }
        }

        public static void Init()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<CloudConfig>(json);
                    if (cfg != null)
                    {
                        IsEnabled = cfg.Enabled;
                        if (!string.IsNullOrWhiteSpace(cfg.GatewayUrl))
                            GatewayUrl = cfg.GatewayUrl.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("CloudTunnel", "Failed to load cloud tunnel config.", ex);
            }

            if (IsEnabled)
            {
                Start();
            }
        }

        public static void SetEnabled(bool enabled)
        {
            if (IsEnabled == enabled) return;
            IsEnabled = enabled;
            SaveConfig();

            if (enabled)
            {
                Start();
            }
            else
            {
                Stop();
            }
        }

        public static void SetGatewayUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            GatewayUrl = url.Trim();
            SaveConfig();

            if (IsEnabled)
            {
                Stop();
                Start();
            }
        }

        private static void SaveConfig()
        {
            try
            {
                Directory.CreateDirectory(DatabaseService.DataDir);
                var cfg = new CloudConfig
                {
                    Enabled = IsEnabled,
                    GatewayUrl = GatewayUrl
                };
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("CloudTunnel", "Failed to save cloud tunnel config.", ex);
            }
        }

        public static void Start()
        {
            Stop();

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    string? binPath = ResolveBinaryPath();
                    if (string.IsNullOrEmpty(binPath) || !File.Exists(binPath))
                    {
                        AppLogger.Warn("CloudTunnel", "cloudflared binary not found; downloading in background...");
                        binPath = await EnsureBinaryDownloadedAsync(ct);
                        if (string.IsNullOrEmpty(binPath))
                        {
                            LastError = "Failed to download tunnel binary.";
                            AppLogger.Error("CloudTunnel", LastError);
                            return;
                        }
                    }

                    int port = ApiHostService.ActivePort;
                    var psi = new ProcessStartInfo
                    {
                        FileName = binPath,
                        Arguments = $"tunnel --url https://127.0.0.1:{port} --no-tls-verify",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    AppLogger.Info("CloudTunnel", $"Starting tunnel on port {port}...");
                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

                    proc.OutputDataReceived += (_, e) => OnProcessOutput(e.Data, ct);
                    proc.ErrorDataReceived += (_, e) => OnProcessOutput(e.Data, ct);
                    proc.Exited += (_, _) =>
                    {
                        IsConnected = false;
                        ActiveTunnelUrl = null;
                        StateChanged?.Invoke(false);
                        AppLogger.Info("CloudTunnel", "Tunnel process exited.");
                    };

                    if (!proc.Start())
                    {
                        LastError = "Failed to start tunnel process.";
                        AppLogger.Error("CloudTunnel", LastError);
                        return;
                    }

                    _tunnelProcess = proc;
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    AppLogger.Error("CloudTunnel", "Error starting tunnel process.", ex);
                }
            }, ct);
        }

        public static void Stop()
        {
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;

                if (_tunnelProcess != null && !_tunnelProcess.HasExited)
                {
                    _tunnelProcess.Kill(true);
                    _tunnelProcess.Dispose();
                }
                _tunnelProcess = null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CloudTunnel", $"Error stopping tunnel: {ex.Message}");
            }
            finally
            {
                IsConnected = false;
                ActiveTunnelUrl = null;
                StateChanged?.Invoke(false);
            }
        }

        private static void OnProcessOutput(string? data, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(data)) return;

            var match = _urlRegex.Match(data);
            if (match.Success && string.IsNullOrEmpty(ActiveTunnelUrl))
            {
                ActiveTunnelUrl = match.Value;
                AppLogger.Info("CloudTunnel", $"Discovered tunnel URL: {ActiveTunnelUrl}");

                _ = RegisterAndStartHeartbeatAsync(ActiveTunnelUrl, ct);
            }
        }

        private static async Task RegisterAndStartHeartbeatAsync(string tunnelUrl, CancellationToken ct)
        {
            bool ok = await RegisterWithGatewayAsync(tunnelUrl, ct);
            if (ok)
            {
                IsConnected = true;
                StateChanged?.Invoke(true);

                _heartbeatTask = Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested && IsConnected)
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromHours(2), ct);
                            if (ct.IsCancellationRequested) break;
                            await RegisterWithGatewayAsync(tunnelUrl, ct);
                        }
                        catch { break; }
                    }
                }, ct);
            }
        }

        private static async Task<bool> RegisterWithGatewayAsync(string tunnelUrl, CancellationToken ct)
        {
            try
            {
                string hwid = LicenseService.HWID;
                if (string.IsNullOrWhiteSpace(hwid))
                    hwid = Environment.MachineName;

                string secret = DatabaseService.GetMobileSecret() ?? "";
                string escHwid = (hwid ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
                string escKey = secret.Replace("\\", "\\\\").Replace("\"", "\\\"");
                string escUrl = (tunnelUrl ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

                string json = $"{{\"shop\":\"{escHwid}\",\"key\":\"{escKey}\",\"targetUrl\":\"{escUrl}\"}}";
                using var content = new StringContent(json, Encoding.UTF8, "application/json");

                string targetEndpoint = $"{GatewayUrl.TrimEnd('/')}/api/register";
                var resp = await _httpClient.PostAsync(targetEndpoint, content, ct);

                if (resp.IsSuccessStatusCode)
                {
                    AppLogger.Info("CloudTunnel", $"Successfully registered with gateway: {targetEndpoint}");
                    return true;
                }
                else
                {
                    AppLogger.Warn("CloudTunnel", $"Gateway registration failed with status {resp.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CloudTunnel", $"Gateway registration error: {ex.Message}");
            }
            return false;
        }

        private static string? ResolveBinaryPath()
        {
            if (DependencyDownloadService.IsCloudflaredAvailable())
            {
                return DependencyDownloadService.GetCloudflaredPath();
            }

            string[] searchPaths =
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "cloudflared.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Prerequisites", "cloudflared.exe"),
                Path.Combine(DatabaseService.DataDir, "tools", "cloudflared.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Nexus", "tools", "cloudflared.exe")
            };

            foreach (var path in searchPaths)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024)
                    return path;
            }
            return null;
        }

        private static async Task<string?> EnsureBinaryDownloadedAsync(CancellationToken ct)
        {
            try
            {
                var (success, filePath, error) = await DependencyDownloadService.DownloadCloudflaredAsync(null, ct);
                if (success && File.Exists(filePath))
                {
                    return filePath;
                }

                if (!string.IsNullOrEmpty(error))
                {
                    AppLogger.Error("CloudTunnel", $"Failed to download cloudflared: {error}");
                }
                return null;
            }
            catch (Exception ex)
            {
                AppLogger.Error("CloudTunnel", "Failed to download cloudflared.", ex);
                return null;
            }
        }
    }
}
