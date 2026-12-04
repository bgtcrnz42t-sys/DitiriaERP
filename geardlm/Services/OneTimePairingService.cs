using System;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nexus.Services
{
    /// <summary>
    /// Thread-safe One-Time 5-Minute QR Pairing Manager.
    /// Protects the public Funnel URL by enforcing ephemeral single-use verification
    /// for all incoming mobile connections.
    /// </summary>
    public static class OneTimePairingService
    {
        private static readonly object _lock = new();
        private static string? _activeCode;
        private static DateTime _expiresAtUtc = DateTime.MinValue;

        public static string? ActiveCode
        {
            get
            {
                lock (_lock)
                {
                    if (DateTime.UtcNow >= _expiresAtUtc)
                    {
                        _activeCode = null;
                        return null;
                    }
                    return _activeCode;
                }
            }
        }

        public static int RemainingSeconds
        {
            get
            {
                lock (_lock)
                {
                    if (DateTime.UtcNow >= _expiresAtUtc || string.IsNullOrEmpty(_activeCode))
                        return 0;

                    return Math.Max(0, (int)(_expiresAtUtc - DateTime.UtcNow).TotalSeconds);
                }
            }
        }

        public static bool IsActive => RemainingSeconds > 0;

        /// <summary>
        /// Generates a fresh 6-digit pairing code with 5-minute lifespan.
        /// </summary>
        public static (string Code, int LifetimeSeconds, string QrPayload) GenerateNewPairing(bool cloudMode = false)
        {
            lock (_lock)
            {
                int num = RandomNumberGenerator.GetInt32(100000, 999999);
                _activeCode = num.ToString();
                _expiresAtUtc = DateTime.UtcNow.AddMinutes(5);

                string serverUrl;
                if (cloudMode)
                {
                    string? cloudUrl = TailscaleBridgeService.PublicUrl;
                    if (string.IsNullOrEmpty(cloudUrl) && TailscaleBridgeService.IsActivated)
                    {
                        try
                        {
                            cloudUrl = TailscaleBridgeService.GetSelfDnsUrlAsync().GetAwaiter().GetResult();
                            if (!string.IsNullOrEmpty(cloudUrl))
                            {
                                TailscaleBridgeService.SetPublicUrl(cloudUrl);
                            }
                        }
                        catch { }
                    }

                    if (!string.IsNullOrEmpty(cloudUrl))
                    {
                        serverUrl = cloudUrl.TrimEnd('/');
                    }
                    else
                    {
                        string localIp = ApiHostService.GetLocalIpAddress();
                        int port = ApiHostService.ActivePort;
                        serverUrl = $"https://{localIp}:{port}";
                    }
                }
                else
                {
                    string localIp = ApiHostService.GetLocalIpAddress();
                    int port = ApiHostService.ActivePort;
                    serverUrl = $"https://{localIp}:{port}";
                }

                string secret = DatabaseService.GetMobileSecret() ?? "";
                string shopId = TailscaleBridgeService.ShopId ?? "ditiria-shop";
                long expiryUnix = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();

                var payloadObj = new
                {
                    v = 2,
                    url = serverUrl,
                    shop = shopId,
                    shopId = shopId,
                    key = secret,
                    code = _activeCode,
                    exp = expiryUnix,
                    mode = cloudMode ? "Cloud" : "LAN"
                };

                string json = JsonSerializer.Serialize(payloadObj);
                AppLogger.Info("OneTimePairing", $"Generated new pairing code (expires in 300s): {_activeCode}");

                return (_activeCode, 300, json);
            }
        }

        /// <summary>
        /// Validates the submitted code and consumes it if valid.
        /// </summary>
        public static bool ValidateAndConsumeCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;

            lock (_lock)
            {
                if (string.IsNullOrEmpty(_activeCode) || DateTime.UtcNow >= _expiresAtUtc)
                {
                    _activeCode = null;
                    return false;
                }

                bool match = string.Equals(code.Trim(), _activeCode, StringComparison.Ordinal);
                if (match)
                {
                    // Invalidate code after successful pairing to prevent replay
                    _activeCode = null;
                    _expiresAtUtc = DateTime.MinValue;
                    AppLogger.Info("OneTimePairing", $"Pairing code successfully consumed.");
                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Invalidates the active pairing session immediately.
        /// </summary>
        public static void Clear()
        {
            lock (_lock)
            {
                _activeCode = null;
                _expiresAtUtc = DateTime.MinValue;
            }
        }
    }
}
