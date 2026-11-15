using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Services
{
    /// <summary>
    /// High-performance zero-knowledge Cloud Relay client.
    /// Bridges remote mobile companion requests from anywhere over 4G/WAN
    /// to the local Firebird database without opening router ports.
    /// </summary>
    public static class CloudTunnelService
    {
        private static readonly string ConfigPath = Path.Combine(DatabaseService.DataDir, "api_cloud.json");
        private static ClientWebSocket? _webSocket;
        private static CancellationTokenSource? _cts;
        private static Task? _workerTask;
        private static readonly SemaphoreSlim _sendLock = new(1, 1);

        public static bool IsEnabled { get; private set; } = true;
        public static bool IsConnected => _webSocket != null && _webSocket.State == WebSocketState.Open;
        public static string GatewayUrl { get; set; } = "https://gateway.imadslm7.workers.dev";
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
            var token = _cts.Token;
            _workerTask = Task.Run(() => ConnectionLoopAsync(token), token);
        }

        public static void Stop()
        {
            try
            {
                _cts?.Cancel();
                if (_webSocket != null)
                {
                    if (_webSocket.State == WebSocketState.Open)
                    {
                        try { _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client closing", CancellationToken.None).Wait(1000); }
                        catch { }
                    }
                    _webSocket.Dispose();
                    _webSocket = null;
                }
            }
            catch { }
            finally
            {
                StateChanged?.Invoke(false);
            }
        }

        private static async Task ConnectionLoopAsync(CancellationToken ct)
        {
            int backoffSec = 2;
            while (!ct.IsCancellationRequested && IsEnabled)
            {
                try
                {
                    string hwid = LicenseService.HWID;
                    if (string.IsNullOrWhiteSpace(hwid))
                        hwid = NativeBridge.GetHWID() ?? Environment.MachineName;

                    string wsBase = GatewayUrl.TrimEnd('/')
                        .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase)
                        .Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase);

                    var tunnelUri = new Uri($"{wsBase}/tunnel?shop={Uri.EscapeDataString(hwid)}");

                    _webSocket = new ClientWebSocket();
                    _webSocket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

                    AppLogger.Info("CloudTunnel", $"Connecting to Cloud Relay: {tunnelUri}...");
                    await _webSocket.ConnectAsync(tunnelUri, ct);

                    AppLogger.Info("CloudTunnel", "Cloud Relay tunnel established successfully.");
                    backoffSec = 2;
                    LastError = null;
                    StateChanged?.Invoke(true);

                    // Start background ping keep-alive
                    using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _ = Task.Run(() => HeartbeatLoopAsync(_webSocket, pingCts.Token), pingCts.Token);

                    // Receive loop
                    await ReceiveLoopAsync(_webSocket, ct);
                    pingCts.Cancel();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    AppLogger.Warn("CloudTunnel", $"Cloud Relay connection error: {ex.Message}. Retrying in {backoffSec}s...");
                }
                finally
                {
                    StateChanged?.Invoke(false);
                }

                if (!ct.IsCancellationRequested && IsEnabled)
                {
                    await Task.Delay(TimeSpan.FromSeconds(backoffSec), ct).ConfigureAwait(false);
                    backoffSec = Math.Min(backoffSec * 2, 30);
                }
            }
        }

        private static async Task HeartbeatLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var pingBytes = Encoding.UTF8.GetBytes("{\"type\":\"ping\"}");
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(25), ct);
                    await _sendLock.WaitAsync(ct);
                    try
                    {
                        if (ws.State == WebSocketState.Open)
                            await ws.SendAsync(new ArraySegment<byte>(pingBytes), WebSocketMessageType.Text, true, ct);
                    }
                    finally
                    {
                        _sendLock.Release();
                    }
                }
                catch { break; }
            }
        }

        private static async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[16 * 1024];
            using var ms = new MemoryStream();

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server closed", ct);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text && ms.Length > 0)
                {
                    string message = Encoding.UTF8.GetString(ms.ToArray());
                    _ = Task.Run(() => ProcessMessageAsync(ws, message, ct), ct);
                }
            }
        }

        private static async Task ProcessMessageAsync(ClientWebSocket ws, string message, CancellationToken ct)
        {
            try
            {
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;

                if (root.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "ping")
                {
                    // Ignore ping or reply pong if needed
                    return;
                }

                if (!root.TryGetProperty("reqId", out var reqIdProp))
                    return;

                string reqId = reqIdProp.GetString() ?? "";
                string path = root.TryGetProperty("path", out var pathProp) ? pathProp.GetString() ?? "" : "";
                string method = root.TryGetProperty("method", out var methProp) ? methProp.GetString() ?? "POST" : "POST";
                string body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
                string query = root.TryGetProperty("query", out var qProp) ? qProp.GetString() ?? "" : "";

                // Dispatch to existing ApiHostService processor
                var (statusCode, responseBody) = await ApiHostService.ProcessCloudRequestAsync(path, method, body, query);

                // Send back response frame
                var responseFrame = new
                {
                    reqId = reqId,
                    status = statusCode,
                    body = responseBody
                };

                string responseJson = JsonSerializer.Serialize(responseFrame);
                byte[] responseBytes = Encoding.UTF8.GetBytes(responseJson);

                await _sendLock.WaitAsync(ct);
                try
                {
                    if (ws.State == WebSocketState.Open)
                    {
                        await ws.SendAsync(new ArraySegment<byte>(responseBytes), WebSocketMessageType.Text, true, ct);
                    }
                }
                finally
                {
                    _sendLock.Release();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("CloudTunnel", "Error dispatching cloud tunnel message.", ex);
            }
        }
    }
}
