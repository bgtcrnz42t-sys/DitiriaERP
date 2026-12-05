using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nexus;

namespace Nexus.Services
{
    public static class ApiHostService
    {
        public static int ActivePort { get; private set; } = 5001;
        private static readonly string PortFile = Path.Combine(DatabaseService.DataDir, "api_port.json");
        private static readonly ConcurrentDictionary<string, (int Count, DateTime WindowStart)> _rateLimits = new();

        private static readonly JsonSerializerOptions _caseInsensitiveJsonOpts = new() { PropertyNameCaseInsensitive = true };

        private sealed record CachedDeviceAuth(bool IsAuthorized, DateTime CachedUtc, DateTime LastActivityFlushUtc);
        private static readonly ConcurrentDictionary<string, CachedDeviceAuth> _deviceAuthCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan DeviceAuthCacheTtl = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan DeviceActivityFlushInterval = TimeSpan.FromSeconds(60);

        public static void InvalidateDeviceAuthCache(string? deviceId = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                _deviceAuthCache.Clear();
            else
                _deviceAuthCache.TryRemove(deviceId.Trim(), out _);
        }

        /// <summary>
        /// Checks device authorization using a 60s TTL in-memory cache (with optional injectable lookup for unit tests)
        /// and debounces LastActivity SQL updates to at most once every 60s per device.
        /// </summary>
        public static bool IsDeviceAuthorizedCached(
            string deviceId,
            out bool shouldFlushActivity,
            Func<string, bool>? lookupAuthorized = null,
            DateTime? utcNow = null)
        {
            shouldFlushActivity = false;
            string id = deviceId.Trim();
            if (string.IsNullOrEmpty(id)) return true;

            DateTime now = utcNow ?? DateTime.UtcNow;

            if (_deviceAuthCache.TryGetValue(id, out var cached) && now - cached.CachedUtc < DeviceAuthCacheTtl)
            {
                if (cached.IsAuthorized && now - cached.LastActivityFlushUtc >= DeviceActivityFlushInterval)
                {
                    var updated = cached with { LastActivityFlushUtc = now };
                    if (_deviceAuthCache.TryUpdate(id, updated, cached))
                        shouldFlushActivity = true;
                }
                return cached.IsAuthorized;
            }

            bool authorized = lookupAuthorized != null
                ? lookupAuthorized(id)
                : QueryDeviceAuthorizedFromDb(id);

            shouldFlushActivity = authorized;
            _deviceAuthCache[id] = new CachedDeviceAuth(authorized, now, authorized ? now : DateTime.MinValue);
            return authorized;
        }

        private static bool QueryDeviceAuthorizedFromDb(string devId)
        {
            var devDt = DatabaseService.Query(
                "SELECT FIRST 1 IsAuthorized FROM MobileDevices WHERE DeviceID = @id",
                new[] { new FbParameter("@id", devId) },
                suppressErrorDialog: true);
            return devDt.Rows.Count > 0 &&
                   devDt.Rows[0]["IsAuthorized"] != DBNull.Value &&
                   Convert.ToInt32(devDt.Rows[0]["IsAuthorized"]) == 1;
        }

        public static bool CheckRateLimit(string clientIp, int maxRequestsPerMinute)
        {
            if (string.IsNullOrEmpty(clientIp)) return true;
            var now = DateTime.UtcNow;
            var entry = _rateLimits.AddOrUpdate(clientIp,
                _ => (1, now),
                (_, existing) =>
                {
                    if (now - existing.WindowStart > TimeSpan.FromMinutes(1))
                        return (1, now);
                    return (existing.Count + 1, existing.WindowStart);
                });
            return entry.Count <= maxRequestsPerMinute;
        }

        public static int LoadSavedPort()
        {
            try
            {
                if (File.Exists(PortFile))
                {
                    string json = File.ReadAllText(PortFile);
                    var data = System.Text.Json.JsonSerializer.Deserialize<PortData>(json);
                    if (data != null && data.Port > 0)
                        return data.Port;
                }
            }
            catch { }
            return 0;
        }

        public static void SavePort(int port)
        {
            try
            {
                var data = new PortData { Port = port };
                File.WriteAllText(PortFile, System.Text.Json.JsonSerializer.Serialize(data));
            }
            catch { }
        }

        public static int FindAvailablePort(int startPort, int maxAttempts)
        {
            int saved = LoadSavedPort();
            if (saved >= startPort)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Any, saved);
                    listener.Start();
                    listener.Stop();
                    return saved;
                }
                catch { }
            }

            for (int port = startPort; port < startPort + maxAttempts; port++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                    listener.Stop();
                    return port;
                }
                catch { continue; }
            }
            return startPort;
        }

        public static void SetActivePort(int port)
        {
            ActivePort = port;
            SavePort(port);
        }

        private class PortData
        {
            public int Port { get; set; }
        }

        public static string GetLocalIpAddress()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                var localIp = host.AddressList.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && ip.ToString().StartsWith("192.168."));
                if (localIp != null) return localIp.ToString();
                localIp = host.AddressList.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
                return localIp?.ToString() ?? "0.0.0.0";
            }
            catch { return "0.0.0.0"; }
        }

        public static X509Certificate2 GenerateSelfSignedCertificate(string localIp)
        {
            using (RSA rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=Ditiria_Local_API", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var sanBuilder = new SubjectAlternativeNameBuilder();
                sanBuilder.AddIpAddress(IPAddress.Parse(localIp));
                sanBuilder.AddDnsName("localhost");
                request.CertificateExtensions.Add(sanBuilder.Build());
                var certificate = request.CreateSelfSigned(DateTimeOffset.Now, DateTimeOffset.Now.AddYears(10));
                string ephemeralPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                byte[] pfxData = certificate.Export(X509ContentType.Pfx, ephemeralPassword);
                return X509CertificateLoader.LoadPkcs12(pfxData, ephemeralPassword, X509KeyStorageFlags.Exportable);
            }
        }

        public static void EnsureFirewallPortOpen(int port)
        {
            try
            {
                string markerFile = Path.Combine(DatabaseService.DataDir, $".firewall_configured_{port}");
                if (File.Exists(markerFile)) return;
                string ruleName = $"Ditiria_Mobile_API_Port_{port}";
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port}",
                    UseShellExecute = true, Verb = "runas", CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi)?.WaitForExit();
                File.WriteAllText(markerFile, "Firewall configured successfully on: " + DateTime.Now.ToString());
            }
            catch { }
        }

        // ─────────────────────────────────────────────
        // API Host Builder (endpoints & middleware)
        // ─────────────────────────────────────────────

        public static IHost BuildApiHost(int port, X509Certificate2 cert)
        {
            string localIp = GetLocalIpAddress();
            string baseUrl = $"https://{localIp}:{port}";

            // Warm schema migrations once at startup rather than inside request handlers
            _ = Task.Run(() =>
            {
                try
                {
                    DatabaseService.EnsureAlertSettingsColumns();
                    DatabaseService.EnsureSupplierSettingsColumns();
                    DatabaseService.EnsureGmailSettingsColumns();
                    DatabaseService.EnsurePrintSettingsColumn();
                    DatabaseService.EnsureMobileDevicesTable();
                }
                catch { }
            });

            return Host.CreateDefaultBuilder()
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.ConfigureKestrel(serverOptions =>
                    {
                        serverOptions.ListenAnyIP(port, listenOptions =>
                        {
                            listenOptions.UseHttps(cert);
                        });
                    });

                    webBuilder.ConfigureServices(services =>
                    {
                        services.AddResponseCompression(options =>
                        {
                            options.EnableForHttps = true;
                            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
                            {
                                "application/json",
                                "application/json; charset=utf-8"
                            });
                        });
                        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
                        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

                        services.AddCors(options =>
                        {
                            options.AddPolicy("MobileLocalOnly", policy =>
                            {
                                policy.SetIsOriginAllowed(origin =>
                                        Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                                        (uri.IsLoopback || string.Equals(uri.Host, localIp, StringComparison.OrdinalIgnoreCase)))
                                      .WithHeaders("X-Api-Key", "X-Device-Id", "Content-Type")
                                      .WithMethods("GET", "POST");
                            });
                        });
                    });

                    webBuilder.Configure(app =>
                    {
                        app.UseResponseCompression();
                        app.UseCors("MobileLocalOnly");
                        app.UseRouting();

                        app.Use(async (context, next) =>
                        {
                            var path = context.Request.Path.Value ?? "";
                            string clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                            // Unauthenticated endpoints with Rate Limiting protection
                            if (path == "/api/ping")
                            {
                                if (!CheckRateLimit(clientIp, 60))
                                {
                                    context.Response.StatusCode = 429;
                                    await context.Response.WriteAsync("Rate limit exceeded");
                                    return;
                                }
                                await next();
                                return;
                            }

                            if (path == "/api/auth/pair")
                            {
                                if (!CheckRateLimit(clientIp, 15))
                                {
                                    context.Response.StatusCode = 429;
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Rate limit exceeded. Please wait a moment.\"}");
                                    return;
                                }
                                await next();
                                return;
                            }

                            if (path == "/api/health" || path == "/api/mobile/connect")
                            {
                                await next();
                                return;
                            }

                            var expectedSecret = DatabaseService.GetMobileSecret();
                            if (string.IsNullOrEmpty(expectedSecret) ||
                                !context.Request.Headers.TryGetValue("X-Api-Key", out var extractedApiKey) ||
                                !CryptographicOperations.FixedTimeEquals(
                                    Encoding.UTF8.GetBytes(extractedApiKey.ToString()),
                                    Encoding.UTF8.GetBytes(expectedSecret)))
                            {
                                context.Response.StatusCode = 401;
                                await context.Response.WriteAsync("Accès non autorisé. Clé API manquante ou incorrecte.");
                                return;
                            }

                            // Verify device authorization via 60s TTL cache + 60s debounced LastActivity update
                            if (context.Request.Headers.TryGetValue("X-Device-Id", out var deviceHeader))
                            {
                                string devId = deviceHeader.ToString().Trim();
                                if (!string.IsNullOrEmpty(devId))
                                {
                                    if (!IsDeviceAuthorizedCached(devId, out bool shouldFlushActivity))
                                    {
                                        context.Response.StatusCode = 403;
                                        await context.Response.WriteAsync("Appareil non autorisé ou déconnecté.");
                                        return;
                                    }

                                    if (shouldFlushActivity)
                                    {
                                        _ = Task.Run(() =>
                                        {
                                            try
                                            {
                                                DatabaseService.Execute(
                                                    "UPDATE MobileDevices SET LastActivity = @now WHERE DeviceID = @id",
                                                    new[] {
                                                        new FbParameter("@now", DateTime.Now),
                                                        new FbParameter("@id", devId)
                                                    },
                                                    suppressErrorDialog: true);
                                            }
                                            catch { }
                                        });
                                    }
                                }
                            }

                            await next();
                        });

                        app.UseEndpoints(endpoints =>
                        {
                            // ── Fast Ping Check (Public Health Endpoint) ──────────────────
                            endpoints.MapGet("/api/ping", async context =>
                            {
                                context.Response.ContentType = "application/json; charset=utf-8";
                                string timeStr = DateTime.UtcNow.ToString("o");
                                string shopId = TailscaleBridgeService.ShopId ?? "ditiria-shop";
                                await context.Response.WriteAsync($"{{\"ok\":true,\"shopId\":\"{EscapeJson(shopId)}\",\"utc\":\"{timeStr}\"}}");
                            });

                            // ── One-Time 5-Minute QR Pairing Endpoint ─────────────────────
                            endpoints.MapPost("/api/auth/pair", async context =>
                            {
                                context.Response.ContentType = "application/json; charset=utf-8";
                                try
                                {
                                    using var reader = new StreamReader(context.Request.Body);
                                    string body = await reader.ReadToEndAsync();
                                    using var doc = JsonDocument.Parse(body);
                                    var root = doc.RootElement;

                                    string code = root.TryGetProperty("code", out var pCode) ? pCode.GetString() ?? "" : "";
                                    string deviceId = root.TryGetProperty("deviceId", out var pDev) ? pDev.GetString() ?? "" : "";
                                    string deviceName = root.TryGetProperty("deviceName", out var pName) ? pName.GetString() ?? "" : "هاتف ذكي";

                                    if (string.IsNullOrWhiteSpace(code) || !OneTimePairingService.ValidateAndConsumeCode(code))
                                    {
                                        context.Response.StatusCode = 401;
                                        await context.Response.WriteAsync("{\"success\":false,\"error\":\"رمز الاقتران غير صالح أو انتهت صلاحيته (5 دقائق). يرجى مسح رمز جديد من شاشة الحاسوب.\"}");
                                        return;
                                    }

                                    var mobileSecret = DatabaseService.GetMobileSecret() ?? "";
                                    string shopId = TailscaleBridgeService.ShopId ?? "ditiria-shop";

                                    if (!string.IsNullOrEmpty(deviceId))
                                    {
                                        string ip = context.Connection.RemoteIpAddress?.ToString() ?? "Remote-Funnel";
                                        if (ip.Contains("::ffff:")) ip = ip.Replace("::ffff:", "");
                                        var now = DateTime.Now;

                                        DatabaseService.EnsureMobileDevicesTable();
                                        DatabaseService.Execute(
                                            "UPDATE OR INSERT INTO MobileDevices (DeviceID, DeviceName, IpAddress, ConnectedAt, LastActivity, IsAuthorized) " +
                                            "VALUES (@id, @name, @ip, @now, @now, 1) MATCHING (DeviceID)",
                                            new FbParameter[] {
                                                new FbParameter("@id", deviceId),
                                                new FbParameter("@name", deviceName),
                                                new FbParameter("@ip", ip),
                                                new FbParameter("@now", now)
                                            },
                                            suppressErrorDialog: true);
                                        InvalidateDeviceAuthCache(deviceId);
                                    }

                                    string effectiveServer = baseUrl;
                                    if (TailscaleBridgeService.IsFunnelActive && !string.IsNullOrEmpty(TailscaleBridgeService.PublicUrl))
                                    {
                                        effectiveServer = TailscaleBridgeService.PublicUrl.TrimEnd('/');
                                    }

                                    await context.Response.WriteAsync(JsonSerializer.Serialize(new
                                    {
                                        success = true,
                                        key = mobileSecret,
                                        shopId = shopId,
                                        server = effectiveServer,
                                        message = "تم الاقتران بنجاح مع الحاسوب"
                                    }));
                                }
                                catch (Exception ex)
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsync($"{{\"success\":false,\"error\":\"{EscapeJson(ex.Message)}\"}}");
                                }
                            });

                            endpoints.MapGet("/api/health", async context =>
                            {
                                context.Response.ContentType = "application/json; charset=utf-8";
                                string timeStr = DateTime.Now.ToString("o");
                                await context.Response.WriteAsync($"{{\"status\":\"OK\",\"time\":\"{timeStr}\",\"server\":\"{EscapeJson(baseUrl)}\"}}");
                            });

                            endpoints.MapGet("/api/mobile/connect", async context =>
                            {
                                var key = (context.Request.Query["key"].FirstOrDefault() ?? "").Trim();
                                var mobileSecret = (DatabaseService.GetMobileSecret() ?? "").Trim();
                                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(mobileSecret) ||
                                    !string.Equals(key, mobileSecret, StringComparison.OrdinalIgnoreCase))
                                {
                                    context.Response.StatusCode = 401;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Invalid key\"}");
                                    return;
                                }

                                string deviceId = context.Request.Query["deviceId"].FirstOrDefault() ?? "";
                                string deviceName = context.Request.Query["deviceName"].FirstOrDefault() ?? "";
                                if (!string.IsNullOrEmpty(deviceId))
                                {
                                    try
                                    {
                                        string ip = context.Connection.RemoteIpAddress?.ToString() ?? "";
                                        if (ip.Contains("::ffff:")) ip = ip.Replace("::ffff:", "");
                                        var now = DateTime.Now;
                                        DatabaseService.Execute(
                                            "UPDATE OR INSERT INTO MobileDevices (DeviceID, DeviceName, IpAddress, ConnectedAt, LastActivity, IsAuthorized) " +
                                            "VALUES (@id, @name, @ip, @now, @now, 1) MATCHING (DeviceID)",
                                            new FbParameter[] {
                                                new FbParameter("@id", deviceId),
                                                new FbParameter("@name", deviceName),
                                                new FbParameter("@ip", ip),
                                                new FbParameter("@now", now)
                                            },
                                            suppressErrorDialog: true);
                                        InvalidateDeviceAuthCache(deviceId);
                                    }
                                    catch { }
                                }

                                var (lanEndpoint, cloudEndpoint, shopId, _) = QrCodeService.GetUnifiedConnectionInfo();
                                bool viaCloudProxy =
                                    context.Request.Headers.ContainsKey("CF-Connecting-IP") ||
                                    context.Request.Headers.ContainsKey("cf-connecting-ip") ||
                                    context.Request.Query.ContainsKey("shop") ||
                                    context.Request.Host.Host.Contains(".ts.net", StringComparison.OrdinalIgnoreCase);

                                string effectiveServer = viaCloudProxy && !string.IsNullOrEmpty(cloudEndpoint)
                                    ? cloudEndpoint
                                    : lanEndpoint;

                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                                {
                                    success = true,
                                    message = "Connected successfully",
                                    server = effectiveServer,
                                    lan = lanEndpoint,
                                    cloud = cloudEndpoint,
                                    shop = shopId
                                }));
                            });

                            endpoints.MapPost("/api/rpc", async context =>
                            {
                                try
                                {
                                    var mobileSecret = DatabaseService.GetMobileSecret();
                                    if (string.IsNullOrEmpty(mobileSecret))
                                    {
                                        await WriteEncryptedResponse(context, new RpcResultDto { success = false, error = "MobileSecret not configured" }, mobileSecret);
                                        return;
                                    }

                                    string body;
                                    using (var reader = new StreamReader(context.Request.Body))
                                        body = await reader.ReadToEndAsync();
                                    RpcRequest? rpcRequest;

                                    var encryptedObj = TryDeserialize<EncryptedWrapper>(body);
                                    if (encryptedObj != null && !string.IsNullOrEmpty(encryptedObj.data))
                                    {
                                        var decryptedJson = EncryptionService.Decrypt(encryptedObj.data, mobileSecret);
                                        if (decryptedJson == null)
                                        {
                                            await WriteEncryptedResponse(context, new RpcResultDto { success = false, error = "Decryption failed" }, mobileSecret);
                                            return;
                                        }
                                        rpcRequest = DeserializeOrNull<RpcRequest>(decryptedJson);
                                    }
                                    else
                                    {
                                        rpcRequest = TryDeserialize<RpcRequest>(body);
                                    }

                                    if (rpcRequest == null || string.IsNullOrWhiteSpace(rpcRequest.Sql))
                                    {
                                        await WriteEncryptedResponse(context, new RpcResultDto { success = false, error = "Invalid request: SQL required" }, mobileSecret);
                                        return;
                                    }

                                    var validation = RpcSqlGuard.Validate(rpcRequest.Sql);
                                    if (!validation.IsAllowed)
                                    {
                                        AppLogger.Warn("ApiRpc", $"Blocked SQL RPC: {validation.Reason}");
                                        await WriteEncryptedResponse(context, new RpcResultDto { success = false, error = validation.Reason }, mobileSecret);
                                        return;
                                    }

                                    var sqlParams = BuildSqlParams(rpcRequest.Params);

                                    if (validation.Kind == RpcOperationKind.Query)
                                    {
                                        var dt = DatabaseService.Query(validation.NormalizedSql, sqlParams, suppressErrorDialog: true);
                                        var rows = new List<Dictionary<string, object?>>();
                                        foreach (DataRow row in dt.Rows)
                                        {
                                            var dict = new Dictionary<string, object?>(dt.Columns.Count);
                                            for (int i = 0; i < dt.Columns.Count; i++)
                                                dict[dt.Columns[i].ColumnName] = row[i] == DBNull.Value ? null : row[i];
                                            rows.Add(dict);
                                        }
                                        await WriteEncryptedResponse(context, new RpcResultDto { success = true, type = "query", rows = rows, count = rows.Count }, mobileSecret);
                                    }
                                    else
                                    {
                                        int rowsAffected = DatabaseService.Execute(validation.NormalizedSql, sqlParams, suppressErrorDialog: true);
                                        await WriteEncryptedResponse(context, new RpcResultDto { success = true, type = "execute", rowsAffected = rowsAffected }, mobileSecret);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    AppLogger.Error("ApiRpc", "RPC execution failed.", ex);
                                    await WriteEncryptedResponse(context, new RpcResultDto { success = false, error = "Query execution failed" }, DatabaseService.GetMobileSecret());
                                }
                            });

                            endpoints.MapPost("/api/scanner/scan", async context =>
                            {
                                string body;
                                using (var reader = new StreamReader(context.Request.Body))
                                    body = await reader.ReadToEndAsync();
                                var scanReq = TryDeserialize<ScannerScanRequest>(body);
                                if (scanReq == null || string.IsNullOrWhiteSpace(scanReq.Barcode))
                                {
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Missing barcode\"}");
                                    return;
                                }
                                Debug.WriteLine("Scanner received: " + scanReq.Barcode);
                                ScannerReceiver.FireBarcodeScanned(scanReq.Barcode);
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync($"{{\"success\":true,\"received\":\"{EscapeJson(scanReq.Barcode)}\"}}");
                            });

                            endpoints.MapGet("/api/reports/invoice-pdf", async context =>
                            {
                                string inv = (context.Request.Query["inv"].FirstOrDefault() ?? "").Trim();
                                string type = (context.Request.Query["type"].FirstOrDefault() ?? "a4").Trim();
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();

                                if (string.IsNullOrEmpty(inv))
                                {
                                    context.Response.StatusCode = 400;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Invoice number required\"}");
                                    return;
                                }

                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    ShowDebtSummary = context.Request.Query.ContainsKey("debt") ? context.Request.Query["debt"] == "1" : null,
                                    ShowPriceHt = context.Request.Query.ContainsKey("ht") ? context.Request.Query["ht"] == "1" : null,
                                    ShowTvaRate = context.Request.Query.ContainsKey("tva") ? context.Request.Query["tva"] == "1" : null,
                                    SaleTotalTtc = context.Request.Query.ContainsKey("ttc") ? context.Request.Query["ttc"] == "1" : null,
                                    ThermalPaperWidth = int.TryParse(context.Request.Query["width"], out var w) ? w : null,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };

                                byte[]? pdfBytes = await InvoiceReportApiService.GenerateInvoicePdfAsync(inv, type, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Invoice not found or generation failed\"}");
                                    return;
                                }

                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = $"inline; filename=\"Invoice_{inv}.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/purchase-pdf", async context =>
                            {
                                string inv = (context.Request.Query["inv"].FirstOrDefault() ?? "").Trim();
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();
                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    ShowDebtSummary = context.Request.Query.ContainsKey("debt") ? context.Request.Query["debt"] == "1" : null,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };
                                byte[]? pdfBytes = await InvoiceReportApiService.GeneratePurchasePdfAsync(inv, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Purchase invoice not found or generation failed\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = $"inline; filename=\"Purchase_{inv}.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/stock-pdf", async context =>
                            {
                                string mode = (context.Request.Query["mode"].FirstOrDefault() ?? "alert").Trim();
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();
                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };
                                byte[]? pdfBytes = await InvoiceReportApiService.GenerateStockReportPdfAsync(mode, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Stock report generation failed\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"StockReport.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/stock-alert-pdf", async context =>
                            {
                                string mode = (context.Request.Query["mode"].FirstOrDefault() ?? "alert").Trim();
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();
                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };
                                byte[]? pdfBytes = await InvoiceReportApiService.GenerateStockReportPdfAsync(mode, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"No stock alerts found or generation failed\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"StockAlerts.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/customer-statement-pdf", async context =>
                            {
                                int.TryParse(context.Request.Query["id"], out var cid);
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();
                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };
                                byte[]? pdfBytes = await InvoiceReportApiService.GenerateCustomerStatementPdfAsync(cid > 0 ? cid : null, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Customer statement not found or generation failed\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"CustomerStatement.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/supplier-statement-pdf", async context =>
                            {
                                int.TryParse(context.Request.Query["id"], out var sid);
                                string lang = (context.Request.Query["lang"].FirstOrDefault() ?? "").Trim();
                                var options = new InvoicePdfOptions
                                {
                                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                                    DisableLogo = context.Request.Query.ContainsKey("nologo") ? context.Request.Query["nologo"] == "1" : null
                                };
                                byte[]? pdfBytes = await InvoiceReportApiService.GenerateSupplierStatementPdfAsync(sid > 0 ? sid : null, options);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Supplier statement not found or generation failed\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"SupplierStatement.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/analytics", async context =>
                            {
                                var qsMap = context.Request.Query.ToDictionary(k => k.Key, v => v.Value.FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);
                                var (statusCode, json) = await HandleAnalyticsApiAsync(qsMap);
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });

                            endpoints.MapGet("/api/reports/sales-summary-pdf", async context =>
                            {
                                var qsMap = context.Request.Query.ToDictionary(k => k.Key, v => v.Value.FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);
                                var pdfBytes = await HandleSummaryPdfBytesAsync(isPurchase: false, qsMap);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"No sales found in range\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"SalesSummary.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/reports/purchase-summary-pdf", async context =>
                            {
                                var qsMap = context.Request.Query.ToDictionary(k => k.Key, v => v.Value.FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);
                                var pdfBytes = await HandleSummaryPdfBytesAsync(isPurchase: true, qsMap);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"No purchases found in range\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"PurchaseSummary.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });

                            endpoints.MapGet("/api/settings/print", async context =>
                            {
                                var settings = PrintSettingsManager.GetSettings();
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(JsonSerializer.Serialize(settings));
                            });

                            endpoints.MapPost("/api/settings/print", async context =>
                            {
                                using var reader = new StreamReader(context.Request.Body);
                                string body = await reader.ReadToEndAsync();
                                if (string.IsNullOrWhiteSpace(body))
                                {
                                    context.Response.StatusCode = 400;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Empty payload\"}");
                                    return;
                                }

                                try
                                {
                                    var settings = JsonSerializer.Deserialize<DatabaseService.PrintSettings>(body);
                                    if (settings != null)
                                    {
                                        PrintSettingsManager.SaveSettings(settings);
                                        context.Response.ContentType = "application/json; charset=utf-8";
                                        await context.Response.WriteAsync("{\"success\":true,\"message\":\"Settings saved successfully\"}");
                                        return;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    context.Response.StatusCode = 400;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync($"{{\"success\":false,\"error\":{JsonSerializer.Serialize(ex.Message)}}}");
                                    return;
                                }

                                context.Response.StatusCode = 400;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync("{\"success\":false,\"error\":\"Invalid payload\"}");
                            });

                            endpoints.MapGet("/api/settings/gemini", async context =>
                            {
                                var (statusCode, json) = HandleGeminiSettingsRequest("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });

                            MapJsonPost(endpoints, "/api/settings/gemini", body => Task.FromResult(HandleGeminiSettingsRequest("POST", body)));
                            endpoints.MapGet("/api/settings/store", async context =>
                            {
                                var (statusCode, json) = HandleStoreSettingsGet();
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/store", body => Task.FromResult(HandleStoreSettingsSave(body)));
                            endpoints.MapGet("/api/settings/finance", async context =>
                            {
                                var (statusCode, json) = HandleFinanceSettingsRequest("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/finance", body => Task.FromResult(HandleFinanceSettingsRequest("POST", body)));
                            MapJsonPost(endpoints, "/api/settings/apply-margins", body => HandleApplyProfitMarginsAsync(body));
                            MapJsonPost(endpoints, "/api/settings/backup", _ => HandleCentralBackupAsync());
                            MapJsonPost(endpoints, "/api/auth/login", body => Task.FromResult(HandleMobileLogin(body)));
                            MapJsonPost(endpoints, "/api/auth/change-password", body => Task.FromResult(HandleChangePassword(body)));
                            MapJsonPost(endpoints, "/api/users/manage", body => Task.FromResult(HandleManageUser(body)));
                            MapJsonPost(endpoints, "/api/email/send-invoice", HandleSendInvoiceEmailAsync);
                            MapJsonPost(endpoints, "/api/email/send-statement", HandleSendStatementEmailAsync);
                            MapJsonPost(endpoints, "/api/contacts/save", HandleSaveContactAsync);
                            MapJsonPost(endpoints, "/api/sales/record", HandleRecordSaleApiAsync);
                            MapJsonPost(endpoints, "/api/purchases/record", HandleRecordPurchaseApiAsync);
                            endpoints.MapGet("/api/settings/gmail", async context =>
                            {
                                var (statusCode, json) = await HandleGmailSettingsRequestAsync("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/gmail", body => HandleGmailSettingsRequestAsync("POST", body));
                            MapJsonPost(endpoints, "/api/settings/gmail/test", HandleTestGmailRequestAsync);
                            endpoints.MapGet("/api/settings/messaging-templates", async context =>
                            {
                                var (statusCode, json) = await HandleMessagingTemplatesRequestAsync("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/messaging-templates", body => HandleMessagingTemplatesRequestAsync("POST", body));
                            endpoints.MapGet("/api/settings/columns", async context =>
                            {
                                var (statusCode, json) = HandleColumnVisibilitySettingsRequest("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/columns", body => Task.FromResult(HandleColumnVisibilitySettingsRequest("POST", body)));
                            endpoints.MapGet("/api/settings/license", async context =>
                            {
                                var (statusCode, json) = HandleLicenseStatusGet();
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });

                            // Supplier Orders (Bon de Commande Fournisseur)
                            MapJsonGet(endpoints, "/api/orders/list", qs => HandleOrdersListAsync(qs));
                            MapJsonGet(endpoints, "/api/orders/details", qs => HandleOrderDetailsAsync(qs));
                            MapJsonGet(endpoints, "/api/orders/products", qs => HandleOrderProductsAsync(qs));
                            MapJsonGet(endpoints, "/api/orders/low-stock", qs => HandleOrderLowStockAsync(qs));
                            MapJsonGet(endpoints, "/api/dashboard/summary", qs => HandleDashboardSummaryAsync(qs));
                            MapJsonGet(endpoints, "/api/notifications/feed", qs => HandleNotificationsFeedAsync(qs));
                            MapJsonPost(endpoints, "/api/orders/save", HandleSaveOrderApiAsync);
                            MapJsonPost(endpoints, "/api/orders/status", HandleOrderStatusApiAsync);
                            MapJsonPost(endpoints, "/api/orders/delete", HandleDeleteOrderApiAsync);
                            MapJsonPost(endpoints, "/api/email/send-supplier-order", HandleSendSupplierOrderEmailAsync);

                            endpoints.MapGet("/api/settings/supplier-order-template", async context =>
                            {
                                var (statusCode, json) = await HandleSupplierOrderTemplateAsync("GET", "");
                                context.Response.StatusCode = statusCode;
                                context.Response.ContentType = "application/json; charset=utf-8";
                                await context.Response.WriteAsync(json);
                            });
                            MapJsonPost(endpoints, "/api/settings/supplier-order-template", body => HandleSupplierOrderTemplateAsync("POST", body));

                            endpoints.MapPost("/api/reports/supplier-order-pdf", async context =>
                            {
                                using var reader = new StreamReader(context.Request.Body);
                                string body = await reader.ReadToEndAsync();
                                var pdfBytes = await HandleSupplierOrderPdfBytesAsync(body);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    context.Response.StatusCode = 404;
                                    context.Response.ContentType = "application/json; charset=utf-8";
                                    await context.Response.WriteAsync("{\"success\":false,\"error\":\"Order PDF could not be generated\"}");
                                    return;
                                }
                                context.Response.ContentType = "application/pdf";
                                context.Response.Headers["Content-Disposition"] = "inline; filename=\"SupplierOrder.pdf\"";
                                await context.Response.Body.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                            });
                        });
                    });
                })
                .Build();
        }

        // ─────────────────────────────────────────────
        // Helpers & Cloud Dispatcher
        // ─────────────────────────────────────────────

        private static void MapJsonGet(IEndpointRouteBuilder endpoints, string route, Func<Dictionary<string, string>, Task<(int StatusCode, string Json)>> handler)
        {
            endpoints.MapGet(route, async context =>
            {
                var qs = context.Request.Query.ToDictionary(k => k.Key, v => v.Value.ToString(), StringComparer.OrdinalIgnoreCase);
                var (statusCode, json) = await handler(qs);
                context.Response.StatusCode = statusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(json);
            });
        }

        private static void MapJsonPost(IEndpointRouteBuilder endpoints, string route, Func<string, Task<(int StatusCode, string Json)>> handler)
        {
            endpoints.MapPost(route, async context =>
            {
                using var reader = new StreamReader(context.Request.Body);
                string body = await reader.ReadToEndAsync();
                var (statusCode, json) = await handler(body);
                context.Response.StatusCode = statusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(json);
            });
        }

        private static (int StatusCode, string Json) JsonError(int statusCode, string error) =>
            (statusCode, JsonSerializer.Serialize(new { success = false, error }));

        private static bool RowBool(DataRow r, string col)
        {
            if (!r.Table.Columns.Contains(col) || r[col] == DBNull.Value) return false;
            var val = r[col];
            if (val is bool b) return b;
            string s = val.ToString()?.Trim() ?? "";
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<(int statusCode, string responseBody)> ProcessCloudRequestAsync(string path, string method, string body, string query)
        {
            var mobileSecret = DatabaseService.GetMobileSecret();

            // 1. Health check
            if (path.Equals("/api/health", StringComparison.OrdinalIgnoreCase))
            {
                return (200, JsonSerializer.Serialize(new
                {
                    status = "OK",
                    time = DateTime.Now,
                    server = "Ditiria Cloud Gateway"
                }));
            }

            // 2. Mobile Connect Handshake
            if (path.Equals("/api/mobile/connect", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                string key = queryParams.GetValueOrDefault("key", "");
                string deviceId = queryParams.GetValueOrDefault("deviceId", "");
                string deviceName = queryParams.GetValueOrDefault("deviceName", "");

                key = key.Trim();
                mobileSecret = (mobileSecret ?? "").Trim();
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(mobileSecret) ||
                    !string.Equals(key, mobileSecret, StringComparison.OrdinalIgnoreCase))
                {
                    return (401, JsonSerializer.Serialize(new { success = false, error = "Invalid key" }));
                }

                if (!string.IsNullOrEmpty(deviceId))
                {
                    try
                    {
                        var now = DateTime.Now;
                        DatabaseService.Execute(
                            "UPDATE OR INSERT INTO MobileDevices (DeviceID, DeviceName, IpAddress, ConnectedAt, LastActivity, IsAuthorized) " +
                            "VALUES (@id, @name, @ip, @now, @now, 1) MATCHING (DeviceID)",
                            new FbParameter[] {
                                new FbParameter("@id", deviceId),
                                new FbParameter("@name", deviceName),
                                new FbParameter("@ip", "Cloud-WAN"),
                                new FbParameter("@now", now)
                            },
                            suppressErrorDialog: true);
                        InvalidateDeviceAuthCache(deviceId);
                    }
                    catch { }
                }

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    message = "Connected successfully via Cloud",
                    server = "Ditiria Cloud"
                }));
            }

            // 3. Scanner barcode scan
            if (path.Equals("/api/scanner/scan", StringComparison.OrdinalIgnoreCase))
            {
                var scanReq = TryDeserialize<ScannerScanRequest>(body);
                if (scanReq == null || string.IsNullOrWhiteSpace(scanReq.Barcode))
                {
                    return (400, JsonSerializer.Serialize(new { success = false, error = "Missing barcode" }));
                }

                ScannerReceiver.FireBarcodeScanned(scanReq.Barcode);
                return (200, JsonSerializer.Serialize(new { success = true, received = scanReq.Barcode }));
            }

            // 3.1 Invoice PDF Report Generation
            if (path.Equals("/api/reports/invoice-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                string inv = queryParams.GetValueOrDefault("inv", "");
                string type = queryParams.GetValueOrDefault("type", "a4");
                string lang = queryParams.GetValueOrDefault("lang", "");

                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                    ShowDebtSummary = queryParams.ContainsKey("debt") ? queryParams["debt"] == "1" : null,
                    ShowPriceHt = queryParams.ContainsKey("ht") ? queryParams["ht"] == "1" : null,
                    ShowTvaRate = queryParams.ContainsKey("tva") ? queryParams["tva"] == "1" : null,
                    SaleTotalTtc = queryParams.ContainsKey("ttc") ? queryParams["ttc"] == "1" : null,
                    ThermalPaperWidth = int.TryParse(queryParams.GetValueOrDefault("width", ""), out var w) ? w : null,
                    DisableLogo = queryParams.ContainsKey("nologo") ? queryParams["nologo"] == "1" : null
                };

                var pdfBytes = await InvoiceReportApiService.GenerateInvoicePdfAsync(inv, type, options);
                if (pdfBytes == null || pdfBytes.Length == 0)
                {
                    return (404, JsonSerializer.Serialize(new { success = false, error = "Invoice not found or generation failed" }));
                }

                string base64 = Convert.ToBase64String(pdfBytes);
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = base64 }));
            }

            if (path.Equals("/api/reports/purchase-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                string inv = queryParams.GetValueOrDefault("inv", "");
                string lang = queryParams.GetValueOrDefault("lang", "");
                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                    ShowDebtSummary = queryParams.ContainsKey("debt") ? queryParams["debt"] == "1" : null,
                    DisableLogo = queryParams.ContainsKey("nologo") ? queryParams["nologo"] == "1" : null
                };
                var pdfBytes = await InvoiceReportApiService.GeneratePurchasePdfAsync(inv, options);
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return (404, JsonSerializer.Serialize(new { success = false, error = "Purchase not found or generation failed" }));
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            if (path.Equals("/api/reports/stock-pdf", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/api/reports/stock-alert-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                string mode = queryParams.GetValueOrDefault("mode", "alert").Trim();
                string lang = queryParams.GetValueOrDefault("lang", "");
                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                    DisableLogo = queryParams.ContainsKey("nologo") ? queryParams["nologo"] == "1" : null
                };
                var pdfBytes = await InvoiceReportApiService.GenerateStockReportPdfAsync(mode, options);
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return (404, JsonSerializer.Serialize(new { success = false, error = "Stock report generation failed" }));
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            if (path.Equals("/api/reports/customer-statement-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                int.TryParse(queryParams.GetValueOrDefault("id", ""), out var cid);
                string lang = queryParams.GetValueOrDefault("lang", "");
                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                    DisableLogo = queryParams.ContainsKey("nologo") ? queryParams["nologo"] == "1" : null
                };
                var pdfBytes = await InvoiceReportApiService.GenerateCustomerStatementPdfAsync(cid > 0 ? cid : null, options);
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return (404, JsonSerializer.Serialize(new { success = false, error = "Customer statement not found" }));
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            if (path.Equals("/api/reports/supplier-statement-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var queryParams = ParseQueryString(query);
                int.TryParse(queryParams.GetValueOrDefault("id", ""), out var sid);
                string lang = queryParams.GetValueOrDefault("lang", "");
                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrEmpty(lang) ? null : lang,
                    DisableLogo = queryParams.ContainsKey("nologo") ? queryParams["nologo"] == "1" : null
                };
                var pdfBytes = await InvoiceReportApiService.GenerateSupplierStatementPdfAsync(sid > 0 ? sid : null, options);
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return (404, JsonSerializer.Serialize(new { success = false, error = "Supplier statement not found" }));
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            if (path.Equals("/api/reports/analytics", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleAnalyticsApiAsync(ParseQueryString(query));
            }

            if (path.Equals("/api/reports/sales-summary-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var pdfBytes = await HandleSummaryPdfBytesAsync(isPurchase: false, ParseQueryString(query));
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return JsonError(404, "No sales found in range");
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            if (path.Equals("/api/reports/purchase-summary-pdf", StringComparison.OrdinalIgnoreCase))
            {
                var pdfBytes = await HandleSummaryPdfBytesAsync(isPurchase: true, ParseQueryString(query));
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return JsonError(404, "No purchases found in range");
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            // 4. Remote Procedure Call (RPC)
            if (path.Equals("/api/rpc", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(mobileSecret))
                {
                    return (200, EncryptResponseString(new { success = false, error = "MobileSecret not configured" }, mobileSecret));
                }

                RpcRequest? rpcRequest;
                var encryptedObj = TryDeserialize<EncryptedWrapper>(body);
                if (encryptedObj != null && !string.IsNullOrEmpty(encryptedObj.data))
                {
                    var decryptedJson = EncryptionService.Decrypt(encryptedObj.data, mobileSecret);
                    if (decryptedJson == null)
                    {
                        return (200, EncryptResponseString(new { success = false, error = "Decryption failed" }, mobileSecret));
                    }
                    rpcRequest = DeserializeOrNull<RpcRequest>(decryptedJson);
                }
                else
                {
                    rpcRequest = TryDeserialize<RpcRequest>(body);
                }

                if (rpcRequest == null || string.IsNullOrWhiteSpace(rpcRequest.Sql))
                {
                    return (200, EncryptResponseString(new { success = false, error = "Invalid request: SQL required" }, mobileSecret));
                }

                var validation = RpcSqlGuard.Validate(rpcRequest.Sql);
                if (!validation.IsAllowed)
                {
                    AppLogger.Warn("ApiRpc", $"Blocked SQL RPC: {validation.Reason}");
                    return (200, EncryptResponseString(new { success = false, error = validation.Reason }, mobileSecret));
                }

                var sqlParams = BuildSqlParams(rpcRequest.Params);

                try
                {
                    if (validation.Kind == RpcOperationKind.Query)
                    {
                        var dt = DatabaseService.Query(validation.NormalizedSql, sqlParams, suppressErrorDialog: true);
                        var rows = new List<Dictionary<string, object?>>();
                        foreach (DataRow row in dt.Rows)
                        {
                            var dict = new Dictionary<string, object?>(dt.Columns.Count);
                            for (int i = 0; i < dt.Columns.Count; i++)
                                dict[dt.Columns[i].ColumnName] = row[i] == DBNull.Value ? null : row[i];
                            rows.Add(dict);
                        }
                        return (200, EncryptResponseString(new { success = true, type = "query", rows, count = rows.Count }, mobileSecret));
                    }
                    else
                    {
                        int rowsAffected = DatabaseService.Execute(validation.NormalizedSql, sqlParams, suppressErrorDialog: true);
                        return (200, EncryptResponseString(new { success = true, type = "execute", rowsAffected }, mobileSecret));
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ApiRpc", "Cloud RPC execution failed.", ex);
                    return (200, EncryptResponseString(new { success = false, error = "Query execution failed" }, mobileSecret));
                }
            }

            // 5. Print & Report Settings Sync
            if (path.Equals("/api/settings/print", StringComparison.OrdinalIgnoreCase))
            {
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var settings = JsonSerializer.Deserialize<DatabaseService.PrintSettings>(body);
                        if (settings != null)
                        {
                            PrintSettingsManager.SaveSettings(settings);
                            return (200, JsonSerializer.Serialize(new { success = true, message = "Settings saved successfully" }));
                        }
                    }
                    catch (Exception ex)
                    {
                        return (400, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
                    }
                    return (400, JsonSerializer.Serialize(new { success = false, error = "Invalid payload" }));
                }
                else
                {
                    var settings = PrintSettingsManager.GetSettings();
                    return (200, JsonSerializer.Serialize(settings));
                }
            }

            // 6. Gemini AI Settings Sync (AppSettings)
            if (path.Equals("/api/settings/gemini", StringComparison.OrdinalIgnoreCase))
            {
                return HandleGeminiSettingsRequest(method, body);
            }

            // 7. Store, Finance, Margins & Backup Settings (AppSettings)
            if (path.Equals("/api/settings/store", StringComparison.OrdinalIgnoreCase))
            {
                return method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                    ? HandleStoreSettingsSave(body)
                    : HandleStoreSettingsGet();
            }

            if (path.Equals("/api/settings/finance", StringComparison.OrdinalIgnoreCase))
            {
                return HandleFinanceSettingsRequest(method, body);
            }

            if (path.Equals("/api/settings/apply-margins", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleApplyProfitMarginsAsync(body);
            }

            if (path.Equals("/api/settings/backup", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleCentralBackupAsync();
            }

            if (path.Equals("/api/settings/columns", StringComparison.OrdinalIgnoreCase))
            {
                return HandleColumnVisibilitySettingsRequest(method, body);
            }

            if (path.Equals("/api/settings/license", StringComparison.OrdinalIgnoreCase))
            {
                return HandleLicenseStatusGet();
            }

            // 8. Mobile Authentication & Password Management
            if (path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return HandleMobileLogin(body);
            }

            if (path.Equals("/api/auth/change-password", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return HandleChangePassword(body);
            }

            // 9. User Management (Add / Update / Reset Password / Delete)
            if (path.Equals("/api/users/manage", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return HandleManageUser(body);
            }

            // 10. Email Invoice & Statement Delivery + Gmail/Template Settings
            if (path.Equals("/api/email/send-invoice", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleSendInvoiceEmailAsync(body);
            }

            if (path.Equals("/api/email/send-statement", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleSendStatementEmailAsync(body);
            }

            if (path.Equals("/api/contacts/save", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleSaveContactAsync(body);
            }

            if (path.Equals("/api/sales/record", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleRecordSaleApiAsync(body);
            }

            if (path.Equals("/api/purchases/record", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleRecordPurchaseApiAsync(body);
            }

            if (path.Equals("/api/settings/gmail", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleGmailSettingsRequestAsync(method, body);
            }

            if (path.Equals("/api/settings/gmail/test", StringComparison.OrdinalIgnoreCase) &&
                method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleTestGmailRequestAsync(body);
            }

            if (path.Equals("/api/settings/messaging-templates", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleMessagingTemplatesRequestAsync(method, body);
            }

            // 11. Dashboard, Notifications & Supplier Orders (Cloud Parity)
            var qsMap = ParseQueryString(query);
            if (path.Equals("/api/dashboard/summary", StringComparison.OrdinalIgnoreCase))
                return await HandleDashboardSummaryAsync(qsMap);
            if (path.Equals("/api/notifications/feed", StringComparison.OrdinalIgnoreCase))
                return await HandleNotificationsFeedAsync(qsMap);
            if (path.Equals("/api/orders/list", StringComparison.OrdinalIgnoreCase))
                return await HandleOrdersListAsync(qsMap);
            if (path.Equals("/api/orders/details", StringComparison.OrdinalIgnoreCase))
                return await HandleOrderDetailsAsync(qsMap);
            if (path.Equals("/api/orders/products", StringComparison.OrdinalIgnoreCase))
                return await HandleOrderProductsAsync(qsMap);
            if (path.Equals("/api/orders/low-stock", StringComparison.OrdinalIgnoreCase))
                return await HandleOrderLowStockAsync(qsMap);
            if (path.Equals("/api/orders/save", StringComparison.OrdinalIgnoreCase) && method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                return await HandleSaveOrderApiAsync(body);
            if (path.Equals("/api/orders/status", StringComparison.OrdinalIgnoreCase) && method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                return await HandleOrderStatusApiAsync(body);
            if (path.Equals("/api/orders/delete", StringComparison.OrdinalIgnoreCase) && method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                return await HandleDeleteOrderApiAsync(body);
            if (path.Equals("/api/settings/supplier-order-template", StringComparison.OrdinalIgnoreCase))
                return await HandleSupplierOrderTemplateAsync(method, body);
            if (path.Equals("/api/email/send-supplier-order", StringComparison.OrdinalIgnoreCase) && method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                return await HandleSendSupplierOrderEmailAsync(body);
            if (path.Equals("/api/reports/supplier-order-pdf", StringComparison.OrdinalIgnoreCase) && method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                var pdfBytes = await HandleSupplierOrderPdfBytesAsync(body);
                if (pdfBytes == null || pdfBytes.Length == 0)
                    return JsonError(404, "Order PDF could not be generated");
                return (200, JsonSerializer.Serialize(new { success = true, pdfBase64 = Convert.ToBase64String(pdfBytes) }));
            }

            return (404, JsonSerializer.Serialize(new { success = false, error = "Endpoint not found" }));
        }

        private static (int StatusCode, string Json) HandleGeminiSettingsRequest(string method, string body)
        {
            if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var dto = TryDeserialize<GeminiSettingsDto>(body);
                    if (dto == null)
                        return (400, JsonSerializer.Serialize(new { success = false, error = "Invalid payload" }));

                    DatabaseService.SaveGeminiSettings(dto.ApiKey?.Trim() ?? "", dto.ModelName?.Trim() ?? "");
                    return (200, JsonSerializer.Serialize(new { success = true, message = "Gemini settings saved successfully" }));
                }
                catch (Exception ex)
                {
                    return (400, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
                }
            }

            var (apiKey, modelName) = DatabaseService.GetGeminiSettings();
            return (200, JsonSerializer.Serialize(new { success = true, apiKey, modelName }));
        }

        private static (int StatusCode, string Json) HandleStoreSettingsGet()
        {
            try
            {
                DatabaseService.EnsureAlertSettingsColumns();
                var dt = DatabaseService.Query(
                    @"SELECT FIRST 1 ShopName, OwnerName, ShopPhone, ShopAddress, ShopEmail, ShopWebsite,
                             ShopTaxId, ShopICE, ShopRC, ShopNIS, FooterText, DebtReminderTemplate, LogoImage
                      FROM AppSettings ORDER BY ID",
                    suppressErrorDialog: true);

                if (dt.Rows.Count == 0)
                    return (200, JsonSerializer.Serialize(new { success = true }));

                var r = dt.Rows[0];
                string logoBase64 = "";
                if (dt.Columns.Contains("LogoImage") && r["LogoImage"] != DBNull.Value && r["LogoImage"] is byte[] bytes && bytes.Length > 0)
                    logoBase64 = Convert.ToBase64String(bytes);

                static string ColStr(DataRow row, DataTable tbl, string col)
                    => tbl.Columns.Contains(col) && row[col] != DBNull.Value ? (row[col]?.ToString() ?? "") : "";

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    shopName = ColStr(r, dt, "ShopName"),
                    ownerName = ColStr(r, dt, "OwnerName"),
                    shopPhone = ColStr(r, dt, "ShopPhone"),
                    shopAddress = ColStr(r, dt, "ShopAddress"),
                    shopEmail = ColStr(r, dt, "ShopEmail"),
                    shopWebsite = ColStr(r, dt, "ShopWebsite"),
                    shopTaxId = ColStr(r, dt, "ShopTaxId"),
                    shopICE = ColStr(r, dt, "ShopICE"),
                    shopRC = ColStr(r, dt, "ShopRC"),
                    shopNIS = ColStr(r, dt, "ShopNIS"),
                    footerText = ColStr(r, dt, "FooterText"),
                    debtReminderTemplate = ColStr(r, dt, "DebtReminderTemplate"),
                    logoBase64
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiStoreSettings", "Failed reading store settings.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static (int StatusCode, string Json) HandleStoreSettingsSave(string body)
        {
            var req = TryDeserialize<StoreSettingsDto>(body);
            if (req == null) return JsonError(400, "Invalid store settings payload");

            try
            {
                DatabaseService.EnsureAlertSettingsColumns();
                var dt = DatabaseService.Query("SELECT FIRST 1 ID FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                int id;
                if (dt.Rows.Count > 0)
                {
                    id = Convert.ToInt32(dt.Rows[0]["ID"]);
                }
                else
                {
                    id = 1;
                    DatabaseService.Execute(
                        "INSERT INTO AppSettings (ID, ShopName, ShopPhone, ShopAddress, ShopRC, ShopTaxId) VALUES (1, '', '', '', '', '')",
                        null, suppressErrorDialog: true);
                }

                var sets = new List<string>();
                var p = new List<FbParameter>();

                void AddStr(string col, string? val)
                {
                    if (val == null) return;
                    string paramName = "@p_" + col.ToLowerInvariant();
                    sets.Add($"{col}={paramName}");
                    p.Add(new FbParameter(paramName, val.Trim()));
                }

                AddStr("ShopName", req.ShopName);
                AddStr("ShopPhone", req.ShopPhone);
                AddStr("ShopAddress", req.ShopAddress);
                AddStr("ShopRC", req.ShopRC);
                AddStr("ShopTaxId", req.ShopTaxId);
                AddStr("OwnerName", req.OwnerName);
                AddStr("ShopEmail", req.ShopEmail);
                AddStr("ShopWebsite", req.ShopWebsite);
                AddStr("ShopICE", req.ShopICE);
                AddStr("ShopNIS", req.ShopNIS);
                AddStr("FooterText", req.FooterText);
                AddStr("DebtReminderTemplate", req.DebtReminderTemplate);

                if (req.ClearLogo == true)
                {
                    sets.Add("LogoImage=NULL");
                }
                else if (!string.IsNullOrWhiteSpace(req.LogoBase64))
                {
                    byte[] logoBytes = Convert.FromBase64String(req.LogoBase64.Trim());
                    sets.Add("LogoImage=@p_logo");
                    p.Add(new FbParameter("@p_logo", FbDbType.Binary) { Value = logoBytes });
                }

                if (sets.Count > 0)
                {
                    p.Add(new FbParameter("@id", id));
                    DatabaseService.Execute(
                        $"UPDATE AppSettings SET {string.Join(", ", sets)} WHERE ID=@id",
                        p.ToArray(), suppressErrorDialog: true);
                }

                return (200, JsonSerializer.Serialize(new { success = true }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiStoreSettings", "Failed saving store settings.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static (int StatusCode, string Json) HandleFinanceSettingsRequest(string method, string body)
        {
            try
            {
                DatabaseService.EnsureAlertSettingsColumns();
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var req = TryDeserialize<FinanceSettingsDto>(body);
                    if (req == null) return JsonError(400, "Invalid finance settings payload");

                    var dt = DatabaseService.Query("SELECT FIRST 1 ID FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                    int id = dt.Rows.Count > 0 ? Convert.ToInt32(dt.Rows[0]["ID"]) : 1;
                    if (dt.Rows.Count == 0)
                        DatabaseService.Execute("INSERT INTO AppSettings (ID, ShopName) VALUES (1, '')", null, suppressErrorDialog: true);

                    var sets = new List<string>();
                    var p = new List<FbParameter>();

                    if (req.CreditCeiling.HasValue) { sets.Add("CreditCeiling=@cc"); p.Add(new FbParameter("@cc", req.CreditCeiling.Value)); }
                    if (req.SupplierCreditCeiling.HasValue) { sets.Add("SupplierCreditCeiling=@sc"); p.Add(new FbParameter("@sc", req.SupplierCreditCeiling.Value)); }
                    if (req.CustomerCreditAlert.HasValue) { sets.Add("CustomerCreditAlert=@ca"); p.Add(new FbParameter("@ca", req.CustomerCreditAlert.Value)); }
                    if (req.SupplierCreditAlert.HasValue) { sets.Add("SupplierCreditAlert=@sa"); p.Add(new FbParameter("@sa", req.SupplierCreditAlert.Value)); }
                    if (req.CreditBlockPolicy.HasValue) { sets.Add("CreditBlockPolicy=@cbp"); p.Add(new FbParameter("@cbp", req.CreditBlockPolicy.Value)); }
                    if (req.DebtReminderTemplate != null)
                    {
                        sets.Add("DebtReminderTemplate=@drt");
                        p.Add(new FbParameter("@drt", string.IsNullOrWhiteSpace(req.DebtReminderTemplate) ? (object)DBNull.Value : req.DebtReminderTemplate));
                    }
                    if (req.ShowClientDialogTaxFields.HasValue) { sets.Add("ShowClientDialogTaxFields=@ctax"); p.Add(new FbParameter("@ctax", req.ShowClientDialogTaxFields.Value)); }
                    if (req.ShowSuppDialogTaxFields.HasValue) { sets.Add("ShowSuppDialogTaxFields=@stax"); p.Add(new FbParameter("@stax", req.ShowSuppDialogTaxFields.Value)); }
                    if (req.ShowPrice3.HasValue) { sets.Add("ShowPrice3=@sp3"); p.Add(new FbParameter("@sp3", req.ShowPrice3.Value)); }
                    if (req.ShowPrice4.HasValue) { sets.Add("ShowPrice4=@sp4"); p.Add(new FbParameter("@sp4", req.ShowPrice4.Value)); }
                    if (req.EnableDiscount.HasValue) { sets.Add("EnableDiscount=@ed"); p.Add(new FbParameter("@ed", req.EnableDiscount.Value ? 1 : 0)); }

                    if (sets.Count > 0)
                    {
                        p.Add(new FbParameter("@id", id));
                        DatabaseService.Execute($"UPDATE AppSettings SET {string.Join(", ", sets)} WHERE ID=@id", p.ToArray(), suppressErrorDialog: true);
                        DatabaseService.InvalidateDiscountEnabledCache();
                    }

                    return (200, JsonSerializer.Serialize(new { success = true }));
                }

                var dtRead = DatabaseService.Query(
                    @"SELECT FIRST 1 CreditCeiling, SupplierCreditCeiling, CustomerCreditAlert, SupplierCreditAlert,
                             CreditBlockPolicy, DebtReminderTemplate, ShowClientDialogTaxFields, ShowSuppDialogTaxFields,
                             ShowPrice3, ShowPrice4, EnableDiscount
                      FROM AppSettings ORDER BY ID",
                    suppressErrorDialog: true);

                if (dtRead.Rows.Count == 0)
                    return (200, JsonSerializer.Serialize(new { success = true }));

                var row = dtRead.Rows[0];
                decimal ColDec(string col) => dtRead.Columns.Contains(col) && row[col] != DBNull.Value ? Convert.ToDecimal(row[col]) : 0m;
                bool ColBool(string col, bool def = false) => dtRead.Columns.Contains(col) && row[col] != DBNull.Value ? RowBool(row, col) : def;
                int ColInt(string col) => dtRead.Columns.Contains(col) && row[col] != DBNull.Value ? Convert.ToInt32(row[col]) : 0;
                string ColText(string col) => dtRead.Columns.Contains(col) && row[col] != DBNull.Value ? (row[col]?.ToString() ?? "") : "";

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    creditCeiling = ColDec("CreditCeiling"),
                    supplierCreditCeiling = ColDec("SupplierCreditCeiling"),
                    customerCreditAlert = ColBool("CustomerCreditAlert"),
                    supplierCreditAlert = ColBool("SupplierCreditAlert"),
                    creditBlockPolicy = ColInt("CreditBlockPolicy"),
                    debtReminderTemplate = ColText("DebtReminderTemplate"),
                    showClientDialogTaxFields = ColBool("ShowClientDialogTaxFields", true),
                    showSuppDialogTaxFields = ColBool("ShowSuppDialogTaxFields", true),
                    showPrice3 = ColBool("ShowPrice3", true),
                    showPrice4 = ColBool("ShowPrice4", true),
                    enableDiscount = ColBool("EnableDiscount", true)
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiFinanceSettings", "Finance settings request failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleApplyProfitMarginsAsync(string body)
        {
            var req = TryDeserialize<ApplyMarginsDto>(body);
            if (req == null) return JsonError(400, "Invalid margin payload");

            try
            {
                decimal grosFactor = 1m + (req.WholesaleMargin / 100m);
                decimal detailFactor = 1m + (req.RetailMargin / 100m);
                decimal p3Factor = 1m + (req.Price3Margin / 100m);
                decimal p4Factor = 1m + (req.Price4Margin / 100m);

                string where = req.OnlyUnset
                    ? "WHERE (Prix_Gros IS NULL OR Prix_Gros = 0 OR Prix_Detail IS NULL OR Prix_Detail = 0) AND Prix_Achat > 0"
                    : "WHERE Prix_Achat > 0";

                string sql = $@"
                    UPDATE Stock
                    SET Prix_Gros = ROUND(Prix_Achat * @grosFactor, 2),
                        Prix_Detail = ROUND(Prix_Achat * @detailFactor, 2),
                        Prix_3 = ROUND(Prix_Achat * @p3Factor, 2),
                        Prix_4 = ROUND(Prix_Achat * @p4Factor, 2)
                    {where}";

                int updated = await DatabaseService.ExecuteAsync(sql, new FbParameter[]
                {
                    new("@grosFactor", grosFactor),
                    new("@detailFactor", detailFactor),
                    new("@p3Factor", p3Factor),
                    new("@p4Factor", p4Factor)
                });

                return (200, JsonSerializer.Serialize(new { success = true, updatedCount = updated }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiMargins", "Failed applying profit margins.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static string NormalizeUserRole(string? role)
        {
            return (role ?? "").Trim() switch
            {
                var r when r.Equals("Admin", StringComparison.OrdinalIgnoreCase) => "Admin",
                var r when r.Equals("Seller", StringComparison.OrdinalIgnoreCase) => "Seller",
                var r when r.Equals("StockManager", StringComparison.OrdinalIgnoreCase) => "StockManager",
                var r when r.Equals("Accountant", StringComparison.OrdinalIgnoreCase) => "Accountant",
                _ => "User"
            };
        }

        private static (int StatusCode, string Json) HandleColumnVisibilitySettingsRequest(string method, string body)
        {
            try
            {
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var req = TryDeserialize<ColumnVisibilityApiDto>(body);
                    if (req == null) return JsonError(400, "Invalid column visibility payload");

                    var hiddenSet = new HashSet<string>(
                        (req.HiddenColumns ?? new List<string>()).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()),
                        StringComparer.OrdinalIgnoreCase);

                    // Enforce same Desktop invariants: Designation/PrixAchat/Quant always visible;
                    // Reference and CodeBarres cannot both be hidden; Stock_Expiry visible if ExpiryAlertsEnabled.
                    hiddenSet.Remove("Stock_Designation");
                    hiddenSet.Remove("Stock_PrixAchat");
                    hiddenSet.Remove("Stock_Quant");
                    if (hiddenSet.Contains("Stock_Reference") && hiddenSet.Contains("Stock_CodeBarres"))
                        hiddenSet.Remove("Stock_Reference");
                    if (!hiddenSet.Contains("ExpiryAlertsEnabled"))
                        hiddenSet.Remove("Stock_Expiry");

                    string[] allKeys =
                    {
                        "Stock_Reference", "Stock_CodeBarres", "Stock_Designation", "Stock_Marque",
                        "Stock_Category", "Stock_PrixAchat", "Stock_PrixGros", "Stock_PrixDetail",
                        "Stock_StockMin", "Stock_Unit", "Stock_Quant", "Stock_TVA",
                        "Stock_Expiry", "ExpiryAlertsEnabled"
                    };

                    var prefs = new Dictionary<string, bool>(allKeys.Length);
                    foreach (string k in allKeys)
                        prefs[k] = !hiddenSet.Contains(k);

                    DatabaseService.SaveColumnVisibility(prefs);

                    if (req.ExpiryAlertDays.HasValue && req.ExpiryAlertDays.Value > 0)
                    {
                        DatabaseService.Execute(
                            "UPDATE AppSettings SET ExpiryAlertDays = @days WHERE ID = 1",
                            new[] { new FbParameter("@days", req.ExpiryAlertDays.Value) },
                            suppressErrorDialog: true);
                    }

                    return (200, JsonSerializer.Serialize(new { success = true }));
                }

                var currentHidden = DatabaseService.LoadColumnVisibility();
                var hiddenList = currentHidden
                    .Where(kv => !kv.Value && !string.IsNullOrWhiteSpace(kv.Key))
                    .Select(kv => kv.Key)
                    .ToList();

                int alertDays = 7;
                try
                {
                    var expDt = DatabaseService.Query("SELECT FIRST 1 ExpiryAlertDays FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                    if (expDt.Rows.Count > 0 && expDt.Columns.Contains("ExpiryAlertDays") && expDt.Rows[0]["ExpiryAlertDays"] != DBNull.Value)
                    {
                        int parsed = Convert.ToInt32(expDt.Rows[0]["ExpiryAlertDays"]);
                        if (parsed > 0) alertDays = parsed;
                    }
                }
                catch { }

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    hiddenColumns = hiddenList,
                    expiryAlertDays = alertDays
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiColumnSettings", "Column visibility request failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static (int StatusCode, string Json) HandleLicenseStatusGet()
        {
            try
            {
                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    status = LicenseService.Status.ToString(),
                    isActivated = LicenseService.IsActivated,
                    daysRemaining = LicenseService.DaysRemaining,
                    licenseType = LicenseService.LicenseType,
                    hwid = LicenseService.HWID
                }));
            }
            catch (Exception ex)
            {
                return JsonError(500, ex.Message);
            }
        }

        private static decimal SafeRowDecimal(DataRow r, string col)
            => r.Table.Columns.Contains(col) && r[col] != DBNull.Value && decimal.TryParse(r[col].ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0m;

        private static int SafeRowInt(DataRow r, string col)
            => r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? Convert.ToInt32(r[col]) : 0;

        private static long SafeRowLong(DataRow r, string col)
            => r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? Convert.ToInt64(Math.Floor(Convert.ToDouble(r[col]))) : 0L;

        private static string SafeRowStr(DataRow r, string col)
            => r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? (r[col]?.ToString() ?? "") : "";

        private sealed class FeedTransactionItemDto
        {
            public int id { get; set; }
            public string actionType { get; set; } = "";
            public string operationType { get; set; } = "";
            public string affectedId { get; set; } = "";
            public string newValue { get; set; } = "";
            public string createdAtIso { get; set; } = "";
            public string userName { get; set; } = "";
            public string invNo { get; set; } = "";
            public string refName { get; set; } = "";
            public string amountStr { get; set; } = "";
            public string status { get; set; } = "";
            public decimal systemQty { get; set; }
            public decimal physicalQty { get; set; }
            public DateTime SortUtc { get; set; }
        }

        private static List<FeedTransactionItemDto> BuildRecentTransactionsFeed(int top)
        {
            var items = new List<FeedTransactionItemDto>(top * 4);
            static DateTime ParseDate(object? v)
                => v != null && v != DBNull.Value && DateTime.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt)
                    ? dt : DateTime.Now;

            void AddLogRows(string sql, string actionType)
            {
                try
                {
                    var dt = DatabaseService.Query(sql, suppressErrorDialog: true);
                    foreach (DataRow r in dt.Rows)
                    {
                        var created = ParseDate(r.Table.Columns.Contains("LogDate") ? r["LogDate"] : null);
                        items.Add(new FeedTransactionItemDto
                        {
                            id = SafeRowInt(r, "ID_Log"),
                            actionType = actionType,
                            operationType = SafeRowStr(r, "OperationType"),
                            affectedId = SafeRowStr(r, "AffectedID"),
                            newValue = SafeRowStr(r, "NewValue"),
                            createdAtIso = created.ToString("yyyy-MM-ddTHH:mm:ss"),
                            userName = SafeRowStr(r, "UserName"),
                            invNo = SafeRowStr(r, "InvNo"),
                            refName = SafeRowStr(r, "RefName"),
                            SortUtc = created
                        });
                    }
                }
                catch { }
            }

            AddLogRows($@"
                SELECT FIRST {top} s.ID_Log, s.OperationType, s.AffectedID, s.NewValue, s.LogDate, u.FullName AS UserName,
                       ad.N_Facture AS InvNo, f.Nom AS RefName
                FROM SystemLogs s
                LEFT JOIN Users u ON s.UserID = u.UserID
                LEFT JOIN AchatDetails ad ON ad.IdDetail = s.AffectedID
                LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                WHERE s.TableName = 'AchatDetails'
                ORDER BY s.ID_Log DESC", "Achats");

            AddLogRows($@"
                SELECT FIRST {top} s.ID_Log, s.OperationType, s.AffectedID, s.NewValue, s.LogDate, u.FullName AS UserName,
                       vd.N_Facture AS InvNo, c.Nom_Client AS RefName
                FROM SystemLogs s
                LEFT JOIN Users u ON s.UserID = u.UserID
                LEFT JOIN VenteDetails vd ON vd.ID_Detail = s.AffectedID
                LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                WHERE s.TableName = 'VenteDetails'
                ORDER BY s.ID_Log DESC", "Ventes");

            AddLogRows($@"
                SELECT FIRST {top} s.ID_Log, s.OperationType, s.AffectedID, s.NewValue, s.LogDate, u.FullName AS UserName,
                       c.Nom_Client AS RefName
                FROM SystemLogs s
                LEFT JOIN Users u ON s.UserID = u.UserID
                LEFT JOIN Clients c ON c.ID_Client = s.AffectedID
                WHERE s.TableName = 'Clients'
                ORDER BY s.ID_Log DESC", "Clients");

            AddLogRows($@"
                SELECT FIRST {top} s.ID_Log, s.OperationType, s.AffectedID, s.NewValue, s.LogDate, u.FullName AS UserName,
                       f.Nom AS RefName
                FROM SystemLogs s
                LEFT JOIN Users u ON s.UserID = u.UserID
                LEFT JOIN Fournisseurs f ON f.ID_Fournisseurs = s.AffectedID
                WHERE s.TableName = 'Fournisseurs'
                ORDER BY s.ID_Log DESC", "Fournisseurs");

            AddLogRows($@"
                SELECT FIRST {top} s.ID_Log, s.OperationType, s.AffectedID, s.NewValue, s.LogDate, u.FullName AS UserName,
                       st.Designation AS RefName
                FROM SystemLogs s
                LEFT JOIN Users u ON s.UserID = u.UserID
                LEFT JOIN Stock st ON st.ID_Article = s.AffectedID
                WHERE s.TableName = 'Stock'
                ORDER BY s.ID_Log DESC", "Stock");

            void AddPaymentRows(string sql, bool isCustomer)
            {
                try
                {
                    var dt = DatabaseService.Query(sql, suppressErrorDialog: true);
                    foreach (DataRow r in dt.Rows)
                    {
                        var created = ParseDate(r["Date_Versement"]);
                        items.Add(new FeedTransactionItemDto
                        {
                            id = SafeRowInt(r, "PaymentId"),
                            actionType = isCustomer ? "CustomerPayment" : "SupplierPayment",
                            refName = SafeRowStr(r, isCustomer ? "ClientName" : "FournisseurName"),
                            amountStr = SafeRowStr(r, "Versement"),
                            createdAtIso = created.ToString("yyyy-MM-ddTHH:mm:ss"),
                            userName = SafeRowStr(r, "UserName"),
                            SortUtc = created
                        });
                    }
                }
                catch { }
            }

            AddPaymentRows($@"
                SELECT FIRST {top} cp.PaymentId, cp.Versement, cp.Date_Versement, c.Nom_Client AS ClientName, u.FullName AS UserName
                FROM CustomerPayments cp
                LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client
                LEFT JOIN Users u ON cp.UserID = u.UserID
                ORDER BY cp.Date_Versement DESC", isCustomer: true);

            AddPaymentRows($@"
                SELECT FIRST {top} fp.PaymentId, fp.Versement, fp.Date_Versement, f.Nom AS FournisseurName, u.FullName AS UserName
                FROM FournisseurPayments fp
                LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs
                LEFT JOIN Users u ON fp.UserID = u.UserID
                ORDER BY fp.Date_Versement DESC", isCustomer: false);

            try
            {
                var dtInv = DatabaseService.Query($@"
                    SELECT FIRST {top} i.Id_Inventaire, i.Status, i.Date_Inventaire, i.Systeme, i.Physique, u.FullName AS UserName
                    FROM Inventaire i
                    LEFT JOIN Users u ON i.UserID = u.UserID
                    WHERE i.Status = 'Pending' OR i.Status IS NULL OR i.Status = ''
                    ORDER BY i.Id_Inventaire DESC", suppressErrorDialog: true);
                foreach (DataRow r in dtInv.Rows)
                {
                    var created = ParseDate(r["Date_Inventaire"]);
                    string status = SafeRowStr(r, "Status");
                    if (string.IsNullOrWhiteSpace(status)) status = "Pending";
                    items.Add(new FeedTransactionItemDto
                    {
                        id = SafeRowInt(r, "Id_Inventaire"),
                        actionType = "Inventaire",
                        status = status,
                        systemQty = SafeRowDecimal(r, "Systeme"),
                        physicalQty = SafeRowDecimal(r, "Physique"),
                        createdAtIso = created.ToString("yyyy-MM-ddTHH:mm:ss"),
                        userName = SafeRowStr(r, "UserName"),
                        SortUtc = created
                    });
                }
            }
            catch { }

            return items.OrderByDescending(x => x.SortUtc).Take(top).ToList();
        }

        private static Task<(int StatusCode, string Json)> HandleDashboardSummaryAsync(Dictionary<string, string> qs)
        {
            return Task.Run(() =>
            {
                try
                {
                    string fromDay = DateTime.Today.ToString("yyyy-MM-dd HH:mm:ss");
                    string toDay = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss");
                    string fromWeek = DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd HH:mm:ss");
                    string fromMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).ToString("yyyy-MM-dd HH:mm:ss");

                    decimal todaySales = 0m, monthSales = 0m, monthPurchases = 0m;
                    var chartData = new List<float>();

                    try
                    {
                        var dt = DatabaseService.Query(
                            "SELECT COALESCE(SUM(Montant), 0) AS TotalG FROM VentesG WHERE Date_Vente IS NULL OR (Date_Vente >= @fromDay AND Date_Vente < @toDay)",
                            new[] { new FbParameter("@fromDay", fromDay), new FbParameter("@toDay", toDay) },
                            suppressErrorDialog: true);
                        if (dt.Rows.Count > 0) todaySales = SafeRowDecimal(dt.Rows[0], "TotalG");
                    }
                    catch { }

                    try
                    {
                        var dtChart = DatabaseService.Query(
                            "SELECT FIRST 6 Montant FROM VentesG WHERE Date_Vente IS NULL OR (Date_Vente >= @fromWeek AND Date_Vente < @toDay) ORDER BY Date_Vente DESC",
                            new[] { new FbParameter("@fromWeek", fromWeek), new FbParameter("@toDay", toDay) },
                            suppressErrorDialog: true);
                        foreach (DataRow r in dtChart.Rows)
                            chartData.Add((float)SafeRowDecimal(r, "Montant"));
                        chartData.Reverse();
                    }
                    catch { }

                    try
                    {
                        var dtM = DatabaseService.Query(
                            "SELECT COALESCE(SUM(Montant), 0) AS MonthTotal FROM VentesG WHERE Date_Vente >= @fromMonth",
                            new[] { new FbParameter("@fromMonth", fromMonth) },
                            suppressErrorDialog: true);
                        if (dtM.Rows.Count > 0) monthSales = SafeRowDecimal(dtM.Rows[0], "MonthTotal");
                    }
                    catch { }

                    int invoicesCount = 0;
                    decimal cashSales = 0m, creditSales = 0m;
                    try
                    {
                        var dtVd = DatabaseService.Query(
                            "SELECT COUNT(*) AS InvCount, COALESCE(SUM(MONTANT_PAYE), 0) AS CashPart, COALESCE(SUM(MONTANT_RESTANT), 0) AS CreditPart FROM VenteDetails WHERE Date_Vente >= @fromDay AND Date_Vente < @toDay",
                            new[] { new FbParameter("@fromDay", fromDay), new FbParameter("@toDay", toDay) },
                            suppressErrorDialog: true);
                        if (dtVd.Rows.Count > 0 && SafeRowInt(dtVd.Rows[0], "InvCount") > 0)
                        {
                            invoicesCount = SafeRowInt(dtVd.Rows[0], "InvCount");
                            cashSales = SafeRowDecimal(dtVd.Rows[0], "CashPart");
                            creditSales = SafeRowDecimal(dtVd.Rows[0], "CreditPart");
                        }
                    }
                    catch { }

                    if (invoicesCount == 0)
                    {
                        try
                        {
                            var dtVg = DatabaseService.Query(
                                "SELECT COUNT(DISTINCT N_Facture) AS InvCount, COALESCE(SUM(Montant), 0) AS DayTotal FROM VentesG WHERE Date_Vente >= @fromDay AND Date_Vente < @toDay",
                                new[] { new FbParameter("@fromDay", fromDay), new FbParameter("@toDay", toDay) },
                                suppressErrorDialog: true);
                            if (dtVg.Rows.Count > 0)
                            {
                                invoicesCount = SafeRowInt(dtVg.Rows[0], "InvCount");
                                cashSales = SafeRowDecimal(dtVg.Rows[0], "DayTotal");
                            }
                        }
                        catch { }
                    }
                    if (invoicesCount > 0 && cashSales == 0m && creditSales == 0m && todaySales > 0m)
                        cashSales = todaySales;

                    int totalStockItems = 0, zeroStockCount = 0, lowStockCount = 0;
                    decimal totalStockBuyValue = 0m, totalStockSellValue = 0m;
                    try
                    {
                        var dtSt = DatabaseService.Query(
                            @"SELECT COUNT(*) AS TotalItems,
                                     COALESCE(SUM(Quant * Prix_Achat), 0) AS BuyVal,
                                     COALESCE(SUM(Quant * Prix_Detail), 0) AS SellVal,
                                     COALESCE(SUM(CASE WHEN Quant <= 0 THEN 1 ELSE 0 END), 0) AS ZeroCount,
                                     COALESCE(SUM(CASE WHEN Quant <= Stock_Min THEN 1 ELSE 0 END), 0) AS LowCount
                              FROM Stock",
                            suppressErrorDialog: true);
                        if (dtSt.Rows.Count > 0)
                        {
                            var r = dtSt.Rows[0];
                            totalStockItems = SafeRowInt(r, "TotalItems");
                            totalStockBuyValue = SafeRowDecimal(r, "BuyVal");
                            totalStockSellValue = SafeRowDecimal(r, "SellVal");
                            zeroStockCount = SafeRowInt(r, "ZeroCount");
                            lowStockCount = SafeRowInt(r, "LowCount");
                        }
                    }
                    catch { }

                    var topLowStock = new List<object>();
                    try
                    {
                        var dtLow = DatabaseService.Query(
                            "SELECT FIRST 4 Designation, Reference, Quant, Stock_Min FROM Stock WHERE Quant <= Stock_Min ORDER BY Quant ASC",
                            suppressErrorDialog: true);
                        foreach (DataRow r in dtLow.Rows)
                        {
                            topLowStock.Add(new
                            {
                                designation = SafeRowStr(r, "Designation"),
                                reference = SafeRowStr(r, "Reference"),
                                quant = SafeRowDecimal(r, "Quant"),
                                stockMin = SafeRowDecimal(r, "Stock_Min")
                            });
                        }
                    }
                    catch { }

                    int totalClients = 0;
                    decimal totalClientDebts = 0m;
                    try
                    {
                        var dtCl = DatabaseService.Query(
                            "SELECT COUNT(*) AS TotalClients, COALESCE(SUM(COALESCE(Remise, 0)), 0) AS TotalDebts FROM Clients WHERE (IsActive IS NULL OR IsActive = 1)",
                            suppressErrorDialog: true);
                        if (dtCl.Rows.Count > 0)
                        {
                            totalClients = SafeRowInt(dtCl.Rows[0], "TotalClients");
                            totalClientDebts = SafeRowDecimal(dtCl.Rows[0], "TotalDebts");
                        }
                    }
                    catch { }

                    var topDebtors = new List<object>();
                    try
                    {
                        var dtDeb = DatabaseService.Query(
                            "SELECT FIRST 3 ID_Client, Nom_Client, Telephone, COALESCE(Remise, 0) AS Debt FROM Clients WHERE (IsActive IS NULL OR IsActive = 1) AND Remise > 0 ORDER BY Remise DESC",
                            suppressErrorDialog: true);
                        foreach (DataRow r in dtDeb.Rows)
                        {
                            topDebtors.Add(new
                            {
                                id = SafeRowInt(r, "ID_Client"),
                                name = SafeRowStr(r, "Nom_Client"),
                                phone = SafeRowStr(r, "Telephone"),
                                debt = SafeRowDecimal(r, "Debt")
                            });
                        }
                    }
                    catch { }

                    int totalSuppliers = 0;
                    decimal totalSupplierDebts = 0m;
                    try
                    {
                        var dtSup = DatabaseService.Query(
                            "SELECT COUNT(*) AS TotalSuppliers, COALESCE(SUM(COALESCE(Remise, CASE WHEN Credit > Versement THEN (Credit - Versement) ELSE 0 END)), 0) AS TotalSupplierDebts FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1)",
                            suppressErrorDialog: true);
                        if (dtSup.Rows.Count > 0)
                        {
                            totalSuppliers = SafeRowInt(dtSup.Rows[0], "TotalSuppliers");
                            totalSupplierDebts = SafeRowDecimal(dtSup.Rows[0], "TotalSupplierDebts");
                        }
                    }
                    catch { }

                    try
                    {
                        var dtPur = DatabaseService.Query(
                            "SELECT COALESCE(SUM(Quant * Prix_Achat), 0) AS MonthPurchases FROM Achats WHERE Date_Achat >= @fromMonth",
                            new[] { new FbParameter("@fromMonth", fromMonth) },
                            suppressErrorDialog: true);
                        if (dtPur.Rows.Count > 0) monthPurchases = SafeRowDecimal(dtPur.Rows[0], "MonthPurchases");
                    }
                    catch { }

                    int topRecent = qs.TryGetValue("top", out var topStr) && int.TryParse(topStr, out int tVal) && tVal > 0 ? Math.Min(tVal, 30) : 10;
                    var recent = BuildRecentTransactionsFeed(topRecent);

                    return (200, JsonSerializer.Serialize(new
                    {
                        success = true,
                        todaySales,
                        chartData,
                        monthSales,
                        invoicesCount,
                        cashSales,
                        creditSales,
                        totalStockItems,
                        totalStockBuyValue,
                        totalStockSellValue,
                        zeroStockCount,
                        lowStockCount,
                        topLowStockProducts = topLowStock,
                        totalClients,
                        totalClientDebts,
                        topDebtors,
                        totalSuppliers,
                        totalSupplierDebts,
                        monthPurchases,
                        recentTransactions = recent
                    }));
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ApiDashboard", "Dashboard summary query failed.", ex);
                    return JsonError(500, ex.Message);
                }
            });
        }

        private static Task<(int StatusCode, string Json)> HandleNotificationsFeedAsync(Dictionary<string, string> qs)
        {
            return Task.Run(() =>
            {
                try
                {
                    string txWm = "0|0|0|0";
                    string alertWm = "0|0";
                    try
                    {
                        var dtWm = DatabaseService.Query(@"
                            SELECT
                                (SELECT COALESCE(MAX(ID_Log), 0) FROM SystemLogs) AS LogMax,
                                (SELECT COALESCE(MAX(PaymentId), 0) FROM CustomerPayments) AS CPMax,
                                (SELECT COALESCE(MAX(PaymentId), 0) FROM FournisseurPayments) AS FPMax,
                                (SELECT COALESCE(MAX(Id_Inventaire), 0) FROM Inventaire) AS InvMax,
                                (SELECT COUNT(*) FROM Stock WHERE Quant <= 0) AS OutCnt,
                                (SELECT COUNT(*) FROM Stock WHERE Quant > 0 AND Quant <= COALESCE(Stock_Min, 0)) AS LowCnt
                            FROM RDB$DATABASE", suppressErrorDialog: true);
                        if (dtWm.Rows.Count > 0)
                        {
                            var r = dtWm.Rows[0];
                            txWm = $"{SafeRowLong(r, "LogMax")}|{SafeRowLong(r, "CPMax")}|{SafeRowLong(r, "FPMax")}|{SafeRowLong(r, "InvMax")}";
                            alertWm = $"{SafeRowLong(r, "OutCnt")}|{SafeRowLong(r, "LowCnt")}";
                        }
                    }
                    catch { }

                    bool force = qs.TryGetValue("force", out var fVal) && fVal == "1";
                    bool wantTx = force || !qs.TryGetValue("tx", out var prevTx) || string.IsNullOrEmpty(prevTx) || !string.Equals(prevTx, txWm, StringComparison.Ordinal);
                    bool wantAlerts = force || !qs.TryGetValue("alert", out var prevAl) || string.IsNullOrEmpty(prevAl) || !string.Equals(prevAl, alertWm, StringComparison.Ordinal);

                    List<FeedTransactionItemDto>? transactions = wantTx ? BuildRecentTransactionsFeed(15) : null;
                    object? alertsPayload = null;

                    if (wantAlerts)
                    {
                        var stockAlerts = new List<object>();
                        try
                        {
                            var dtStock = DatabaseService.Query(
                                @"SELECT FIRST 40 Reference, Designation, Quant, Stock_Min
                                  FROM Stock
                                  WHERE Quant <= 0 OR Quant <= COALESCE(Stock_Min, 0)
                                  ORDER BY Quant ASC, Designation ASC",
                                suppressErrorDialog: true);
                            foreach (DataRow r in dtStock.Rows)
                            {
                                stockAlerts.Add(new
                                {
                                    reference = SafeRowStr(r, "Reference"),
                                    designation = SafeRowStr(r, "Designation"),
                                    quant = SafeRowDecimal(r, "Quant"),
                                    stockMin = SafeRowDecimal(r, "Stock_Min")
                                });
                            }
                        }
                        catch { }

                        int expDays = 14;
                        decimal creditCeiling = 0m;
                        try
                        {
                            var dtSet = DatabaseService.Query("SELECT FIRST 1 ExpiryAlertDays, CreditCeiling FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                            if (dtSet.Rows.Count > 0)
                            {
                                int d = SafeRowInt(dtSet.Rows[0], "ExpiryAlertDays");
                                if (d > 0) expDays = d;
                                decimal cc = SafeRowDecimal(dtSet.Rows[0], "CreditCeiling");
                                if (cc > 0) creditCeiling = cc;
                            }
                        }
                        catch { }

                        var expiryAlerts = new List<object>();
                        try
                        {
                            var dtExp = DatabaseService.Query(
                                @"SELECT FIRST 25 Reference, Designation, Quant, DATE_PEREMPTION
                                  FROM Stock
                                  WHERE DATE_PEREMPTION IS NOT NULL AND Quant > 0 AND DATE_PEREMPTION <= @lim
                                  ORDER BY DATE_PEREMPTION ASC",
                                new[] { new FbParameter("@lim", DateTime.Today.AddDays(expDays)) },
                                suppressErrorDialog: true);
                            foreach (DataRow r in dtExp.Rows)
                            {
                                string expIso = r["DATE_PEREMPTION"] != DBNull.Value && DateTime.TryParse(r["DATE_PEREMPTION"].ToString(), out var dExp)
                                    ? dExp.ToString("yyyy-MM-dd")
                                    : DateTime.Today.ToString("yyyy-MM-dd");
                                expiryAlerts.Add(new
                                {
                                    reference = SafeRowStr(r, "Reference"),
                                    designation = SafeRowStr(r, "Designation"),
                                    quant = SafeRowDecimal(r, "Quant"),
                                    expiryDate = expIso
                                });
                            }
                        }
                        catch { }

                        var debtorAlerts = new List<object>();
                        try
                        {
                            var dtDeb = DatabaseService.Query(
                                @"SELECT FIRST 20 ID_Client, Nom_Client, Telephone, Credit, Versement
                                  FROM Clients
                                  WHERE (IsActive IS NULL OR IsActive = 1) AND (Credit - COALESCE(Versement, 0)) > 0
                                  ORDER BY (Credit - COALESCE(Versement, 0)) DESC",
                                suppressErrorDialog: true);
                            foreach (DataRow r in dtDeb.Rows)
                            {
                                decimal rem = SafeRowDecimal(r, "Credit") - SafeRowDecimal(r, "Versement");
                                if (creditCeiling > 0 && rem < creditCeiling) continue;
                                debtorAlerts.Add(new
                                {
                                    id = SafeRowInt(r, "ID_Client"),
                                    name = SafeRowStr(r, "Nom_Client"),
                                    phone = SafeRowStr(r, "Telephone"),
                                    debt = rem
                                });
                            }
                        }
                        catch { }

                        alertsPayload = new { stockAlerts, expiryAlerts, debtorAlerts };
                    }

                    return (200, JsonSerializer.Serialize(new
                    {
                        success = true,
                        txWatermark = txWm,
                        alertWatermark = alertWm,
                        txChanged = wantTx,
                        alertsChanged = wantAlerts,
                        transactions,
                        alerts = alertsPayload
                    }));
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ApiNotifications", "Notification feed query failed.", ex);
                    return JsonError(500, ex.Message);
                }
            });
        }

        private static async Task<(int StatusCode, string Json)> HandleCentralBackupAsync()
        {
            try
            {
                string backupDir = Path.Combine(DatabaseService.DataDir, "Backups");
                try
                {
                    var dt = DatabaseService.Query("SELECT FIRST 1 DefaultBackupPath FROM AppSettings ORDER BY ID", suppressErrorDialog: true);
                    if (dt.Rows.Count > 0 && dt.Columns.Contains("DefaultBackupPath"))
                    {
                        string custom = dt.Rows[0]["DefaultBackupPath"]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(custom))
                            backupDir = custom;
                    }
                }
                catch { }

                Directory.CreateDirectory(backupDir);
                string destPath = Path.Combine(backupDir, $"Ditiria_MobileBackup_{DateTime.Now:yyyyMMdd_HHmmss}.fbk");
                await BackupService.CreateBackupAsync(destPath);

                try
                {
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO ActivityLogs (Action, Details) VALUES (@a, @d)",
                        new[]
                        {
                            new FbParameter("@a", "Maintenance"),
                            new FbParameter("@d", $"Mobile Backup: {Path.GetFileName(destPath)}")
                        });
                }
                catch { }

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    path = destPath,
                    message = $"Backup created: {Path.GetFileName(destPath)}"
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiBackup", "Central backup from mobile failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static (int StatusCode, string Json) HandleMobileLogin(string body)
        {
            var req = TryDeserialize<MobileLoginDto>(body);
            if (req == null || string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
                return JsonError(400, "Username and password are required");

            try
            {
                string cleanUser = req.Username.Trim();
                var dt = DatabaseService.Query(
                    @"SELECT FIRST 1 UserID, FullName, UserRole, PasswordHash,
                             CanSell, CanBuy, CanAccessStock, CanManageClients, CanManageSuppliers
                      FROM Users
                      WHERE UserName = @u AND (IsActive IS NULL OR IsActive = 1)",
                    new[] { new FbParameter("@u", cleanUser) },
                    suppressErrorDialog: true);

                if (dt.Rows.Count == 0)
                    return JsonError(401, "Invalid username or password");

                var row = dt.Rows[0];
                string storedHash = row["PasswordHash"]?.ToString() ?? "";
                if (!PasswordHasher.Verify(req.Password, storedHash))
                    return JsonError(401, "Invalid username or password");

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    user = new
                    {
                        UserID = Convert.ToInt32(row["UserID"]),
                        FullName = row["FullName"]?.ToString() ?? "",
                        UserRole = row["UserRole"]?.ToString() ?? "User",
                        CanSell = RowBool(row, "CanSell"),
                        CanBuy = RowBool(row, "CanBuy"),
                        CanAccessStock = RowBool(row, "CanAccessStock"),
                        CanManageClients = RowBool(row, "CanManageClients"),
                        CanManageSuppliers = RowBool(row, "CanManageSuppliers")
                    }
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiAuth", "Mobile login failed.", ex);
                return JsonError(500, "Authentication failed");
            }
        }

        private static (int StatusCode, string Json) HandleChangePassword(string body)
        {
            var req = TryDeserialize<ChangePasswordDto>(body);
            if (req == null || req.UserId <= 0 || string.IsNullOrEmpty(req.CurrentPassword) || string.IsNullOrWhiteSpace(req.NewPassword))
                return JsonError(400, "Invalid password change payload");

            try
            {
                var dt = DatabaseService.Query(
                    "SELECT FIRST 1 PasswordHash FROM Users WHERE UserID = @id",
                    new[] { new FbParameter("@id", req.UserId) },
                    suppressErrorDialog: true);

                if (dt.Rows.Count == 0)
                    return JsonError(404, "User not found");

                string storedHash = dt.Rows[0]["PasswordHash"]?.ToString() ?? "";
                if (!PasswordHasher.Verify(req.CurrentPassword, storedHash))
                    return JsonError(401, "Current password is incorrect");

                string newHash = PasswordHasher.Hash(req.NewPassword);
                int affected = DatabaseService.Execute(
                    "UPDATE Users SET PasswordHash = @p WHERE UserID = @id",
                    new[] { new FbParameter("@p", newHash), new FbParameter("@id", req.UserId) },
                    suppressErrorDialog: true);

                return affected >= 0
                    ? (200, JsonSerializer.Serialize(new { success = true }))
                    : JsonError(500, "Failed to update password");
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiAuth", "Password change failed.", ex);
                return JsonError(500, "Failed to update password");
            }
        }

        private static (int StatusCode, string Json) HandleManageUser(string body)
        {
            var req = TryDeserialize<ManageUserDto>(body);
            if (req == null || string.IsNullOrWhiteSpace(req.Action))
                return JsonError(400, "Invalid user management request");

            try
            {
                switch (req.Action.Trim().ToLowerInvariant())
                {
                    case "add":
                    {
                        string userName = (req.UserName ?? "").Trim();
                        string fullName = (req.FullName ?? "").Trim();
                        if (string.IsNullOrEmpty(userName) || string.IsNullOrEmpty(fullName) || string.IsNullOrEmpty(req.Password))
                            return JsonError(400, "Missing user fields");
                        if (userName.Equals("admin", StringComparison.OrdinalIgnoreCase))
                            return JsonError(400, "Reserved username");

                        var exists = DatabaseService.Query("SELECT FIRST 1 1 FROM Users WHERE LOWER(UserName) = LOWER(@u)",
                            new[] { new FbParameter("@u", userName) }, suppressErrorDialog: true);
                        if (exists.Rows.Count > 0)
                            return JsonError(409, "Username already exists");

                        string hashed = PasswordHasher.Hash(req.Password);
                        string assignedRole = NormalizeUserRole(req.UserRole);
                        int res = DatabaseService.Execute(
                            @"INSERT INTO Users (FullName, UserName, PasswordHash, UserRole, IsActive, CanSell, CanBuy, CanAccessStock, CanManageClients, CanManageSuppliers)
                              VALUES (@f, @u, @p, @role, 1, @cs, @cb, @cst, @cc, @csup)",
                            new[]
                            {
                                new FbParameter("@f", fullName),
                                new FbParameter("@u", userName),
                                new FbParameter("@p", hashed),
                                new FbParameter("@role", assignedRole),
                                new FbParameter("@cs", req.CanSell),
                                new FbParameter("@cb", req.CanBuy),
                                new FbParameter("@cst", req.CanAccessStock),
                                new FbParameter("@cc", req.CanManageClients),
                                new FbParameter("@csup", req.CanManageSuppliers)
                            }, suppressErrorDialog: true);

                        return res > 0 ? (200, JsonSerializer.Serialize(new { success = true })) : JsonError(500, "Failed to create user");
                    }

                    case "update-perms":
                    {
                        if (req.UserId <= 0) return JsonError(400, "Invalid user ID");
                        int res = DatabaseService.Execute(
                            @"UPDATE Users SET CanSell=@cs, CanBuy=@cb, CanAccessStock=@cst, CanManageClients=@cc, CanManageSuppliers=@csup WHERE UserID=@id",
                            new[]
                            {
                                new FbParameter("@id", req.UserId),
                                new FbParameter("@cs", req.CanSell),
                                new FbParameter("@cb", req.CanBuy),
                                new FbParameter("@cst", req.CanAccessStock),
                                new FbParameter("@cc", req.CanManageClients),
                                new FbParameter("@csup", req.CanManageSuppliers)
                            }, suppressErrorDialog: true);

                        return res >= 0 ? (200, JsonSerializer.Serialize(new { success = true })) : JsonError(500, "Failed to update permissions");
                    }

                    case "update":
                    {
                        if (req.UserId <= 0) return JsonError(400, "Invalid user ID");
                        string fullName = (req.FullName ?? "").Trim();
                        var p = new List<FbParameter>
                        {
                            new("@id", req.UserId),
                            new("@cs", req.CanSell),
                            new("@cb", req.CanBuy),
                            new("@cst", req.CanAccessStock),
                            new("@cc", req.CanManageClients),
                            new("@csup", req.CanManageSuppliers)
                        };
                        var setParts = new List<string>
                        {
                            "CanSell=@cs", "CanBuy=@cb", "CanAccessStock=@cst",
                            "CanManageClients=@cc", "CanManageSuppliers=@csup"
                        };
                        if (!string.IsNullOrWhiteSpace(fullName))
                        {
                            setParts.Add("FullName=@fn");
                            p.Add(new FbParameter("@fn", fullName));
                        }
                        if (!string.IsNullOrWhiteSpace(req.UserRole))
                        {
                            var dtRoleCheck = DatabaseService.Query("SELECT FIRST 1 UserName, IsMainAdmin FROM Users WHERE UserID = @id",
                                new[] { new FbParameter("@id", req.UserId) }, suppressErrorDialog: true);
                            bool isProtectedMain = dtRoleCheck.Rows.Count > 0 &&
                                ((dtRoleCheck.Rows[0]["UserName"]?.ToString()?.Trim().Equals("admin", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 RowBool(dtRoleCheck.Rows[0], "IsMainAdmin"));
                            if (!isProtectedMain)
                            {
                                setParts.Add("UserRole=@role");
                                p.Add(new FbParameter("@role", NormalizeUserRole(req.UserRole)));
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(req.Password))
                        {
                            setParts.Add("PasswordHash=@pw");
                            p.Add(new FbParameter("@pw", PasswordHasher.Hash(req.Password)));
                        }
                        int res = DatabaseService.Execute(
                            $"UPDATE Users SET {string.Join(", ", setParts)} WHERE UserID=@id",
                            p.ToArray(), suppressErrorDialog: true);
                        return res >= 0 ? (200, JsonSerializer.Serialize(new { success = true })) : JsonError(500, "Failed to update user");
                    }

                    case "reset-pass":
                    {
                        if (req.UserId <= 0 || string.IsNullOrWhiteSpace(req.Password))
                            return JsonError(400, "User ID and new password are required");
                        int res = DatabaseService.Execute(
                            "UPDATE Users SET PasswordHash=@pw WHERE UserID=@id",
                            new[]
                            {
                                new FbParameter("@id", req.UserId),
                                new FbParameter("@pw", PasswordHasher.Hash(req.Password))
                            }, suppressErrorDialog: true);
                        return res >= 0 ? (200, JsonSerializer.Serialize(new { success = true })) : JsonError(500, "Failed to update password");
                    }

                    case "delete":
                    {
                        if (req.UserId <= 0) return JsonError(400, "Invalid user ID");
                        var dtCheck = DatabaseService.Query("SELECT FIRST 1 UserName, IsMainAdmin FROM Users WHERE UserID = @id",
                            new[] { new FbParameter("@id", req.UserId) }, suppressErrorDialog: true);
                        if (dtCheck.Rows.Count == 0) return JsonError(404, "User not found");

                        string targetUser = dtCheck.Rows[0]["UserName"]?.ToString()?.Trim() ?? "";
                        if (targetUser.Equals("admin", StringComparison.OrdinalIgnoreCase) || RowBool(dtCheck.Rows[0], "IsMainAdmin"))
                            return JsonError(403, "Cannot delete main administrator");

                        int res = DatabaseService.Execute("DELETE FROM Users WHERE UserID = @id",
                            new[] { new FbParameter("@id", req.UserId) }, suppressErrorDialog: true);
                        return res >= 0 ? (200, JsonSerializer.Serialize(new { success = true })) : JsonError(500, "Failed to delete user");
                    }

                    default:
                        return JsonError(400, "Unsupported user management action");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiUsers", "User management operation failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleSendInvoiceEmailAsync(string body)
        {
            try
            {
                var req = TryDeserialize<SendInvoiceEmailDto>(body);
                if (req == null || string.IsNullOrWhiteSpace(req.ToEmail) || string.IsNullOrWhiteSpace(req.InvoiceNo))
                    return JsonError(400, "Recipient email and invoice number are required");

                var options = new InvoicePdfOptions
                {
                    Language = string.IsNullOrWhiteSpace(req.Language) ? null : req.Language.Trim(),
                    ShowDebtSummary = req.ShowDebtSummary,
                    ShowPriceHt = req.ShowPriceHt,
                    ShowTvaRate = req.ShowTvaRate,
                    SaleTotalTtc = req.SaleTotalTtc,
                    ThermalPaperWidth = req.ThermalPaperWidth,
                    DisableLogo = req.DisableLogo
                };

                byte[]? pdfBytes = await InvoiceReportApiService.GenerateInvoicePdfAsync(
                    req.InvoiceNo,
                    string.IsNullOrWhiteSpace(req.ReportType) ? "a4" : req.ReportType.Trim(),
                    options);

                if (pdfBytes == null || pdfBytes.Length == 0)
                    return JsonError(404, "Invoice PDF generation failed or invoice not found");

                return await SendPdfAttachmentEmailAsync(
                    req.ToEmail.Trim(),
                    req.InvoiceNo.Trim(),
                    req.CustomerName ?? "",
                    pdfBytes,
                    req.Total,
                    req.Paid,
                    req.Remaining,
                    req.CustomMessage);
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiEmail", "Failed sending invoice email.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> SendPdfAttachmentEmailAsync(
            string toEmail,
            string docNo,
            string contactName,
            byte[] pdfBytes,
            decimal total,
            decimal paid,
            decimal remaining,
            string? customMessage)
        {
            string? tempPdfPath = null;
            try
            {
                string safeDoc = string.Concat(docNo.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
                if (string.IsNullOrEmpty(safeDoc)) safeDoc = "Document";
                tempPdfPath = Path.Combine(Path.GetTempPath(), $"Ditiria_{safeDoc}_{Guid.NewGuid():N}.pdf");
                await File.WriteAllBytesAsync(tempPdfPath, pdfBytes);

                var shop = await DatabaseService.GetShopInfoAsync();
                var (ok, msg) = await InvoiceDeliveryService.SendInvoiceEmailAsync(
                    toEmail, docNo, tempPdfPath, contactName, shop, total, paid, remaining, customMessage);

                return ok
                    ? (200, JsonSerializer.Serialize(new { success = true, message = msg }))
                    : JsonError(400, msg);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPdfPath) && File.Exists(tempPdfPath))
                {
                    try { File.Delete(tempPdfPath); } catch { }
                }
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleGmailSettingsRequestAsync(string method, string body)
        {
            try
            {
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var req = TryDeserialize<GmailSettingsApiDto>(body);
                    if (req == null) return JsonError(400, "Invalid Gmail settings payload");

                    var existing = await DatabaseService.GetGmailSettingsAsync();
                    string user = req.GmailUser?.Trim() ?? existing.GmailUser ?? "";
                    string sender = req.GmailSenderName?.Trim() ?? existing.SenderName ?? "";
                    string rawPass = req.GmailAppPassword?.Trim() ?? "";
                    string pass = (string.IsNullOrEmpty(rawPass) || rawPass.Contains('•')) && !(req.ClearPassword ?? false)
                        ? existing.GmailAppPassword
                        : rawPass;

                    await DatabaseService.SaveGmailSettingsAsync(user, pass, sender);
                    var updated = await DatabaseService.GetGmailSettingsAsync();
                    return (200, JsonSerializer.Serialize(new
                    {
                        success = true,
                        gmailUser = updated.GmailUser,
                        senderName = updated.SenderName,
                        hasPassword = !string.IsNullOrWhiteSpace(updated.GmailAppPassword),
                        isConfigured = updated.IsConfigured
                    }));
                }

                var current = await DatabaseService.GetGmailSettingsAsync();
                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    gmailUser = current.GmailUser,
                    senderName = current.SenderName,
                    hasPassword = !string.IsNullOrWhiteSpace(current.GmailAppPassword),
                    isConfigured = current.IsConfigured
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiGmailSettings", "Gmail settings request failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleTestGmailRequestAsync(string body)
        {
            try
            {
                var req = TryDeserialize<GmailSettingsApiDto>(body);
                var existing = await DatabaseService.GetGmailSettingsAsync();
                string user = !string.IsNullOrWhiteSpace(req?.GmailUser) ? req!.GmailUser!.Trim() : existing.GmailUser;
                string sender = !string.IsNullOrWhiteSpace(req?.GmailSenderName) ? req!.GmailSenderName!.Trim() : existing.SenderName;
                string rawPass = req?.GmailAppPassword?.Trim() ?? "";
                string pass = string.IsNullOrEmpty(rawPass) || rawPass.Contains('•')
                    ? existing.GmailAppPassword
                    : rawPass;

                var (ok, msg) = await InvoiceDeliveryService.TestGmailConnectionAsync(user, pass, sender);
                return ok
                    ? (200, JsonSerializer.Serialize(new { success = true, message = msg }))
                    : JsonError(400, msg);
            }
            catch (Exception ex)
            {
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleMessagingTemplatesRequestAsync(string method, string body)
        {
            try
            {
                DatabaseService.EnsureGmailSettingsColumns();
                DatabaseService.EnsureAlertSettingsColumns();
                DatabaseService.EnsureSupplierSettingsColumns();

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var req = TryDeserialize<MessagingTemplatesApiDto>(body);
                    if (req == null) return JsonError(400, "Invalid templates payload");

                    if (req.InvoiceMsgTemplate != null)
                        await DatabaseService.SaveInvoiceMessageTemplateAsync(req.InvoiceMsgTemplate);
                    if (req.DebtReminderTemplate != null)
                        await DatabaseService.SaveDebtReminderTemplateAsync(req.DebtReminderTemplate);
                    if (req.SupplierOrderTemplate != null)
                        await DatabaseService.SaveSupplierOrderTemplateAsync(req.SupplierOrderTemplate);
                    if (req.SupplierStatementTemplate != null)
                        await DatabaseService.SaveSupplierStatementTemplateAsync(req.SupplierStatementTemplate);

                    return (200, JsonSerializer.Serialize(new { success = true }));
                }

                string inv = await DatabaseService.GetInvoiceMessageTemplateAsync();
                string debt = await DatabaseService.GetDebtReminderTemplateAsync();
                string ord = await DatabaseService.GetSupplierOrderTemplateAsync();
                string stmt = await DatabaseService.GetSupplierStatementTemplateAsync();

                return (200, JsonSerializer.Serialize(new
                {
                    success = true,
                    invoiceMsgTemplate = string.IsNullOrWhiteSpace(inv) ? InvoiceDeliveryService.GetDefaultTemplate() : inv,
                    debtReminderTemplate = string.IsNullOrWhiteSpace(debt) ? InvoiceDeliveryService.GetDefaultDebtReminderTemplate() : debt,
                    supplierOrderTemplate = string.IsNullOrWhiteSpace(ord) ? InvoiceDeliveryService.GetDefaultSupplierOrderTemplate() : ord,
                    supplierStatementTemplate = string.IsNullOrWhiteSpace(stmt) ? InvoiceDeliveryService.GetDefaultSupplierStatementTemplate() : stmt,
                    defaultInvoiceTemplate = InvoiceDeliveryService.GetDefaultTemplate(),
                    defaultDebtTemplate = InvoiceDeliveryService.GetDefaultDebtReminderTemplate(),
                    defaultSupplierOrderTemplate = InvoiceDeliveryService.GetDefaultSupplierOrderTemplate(),
                    defaultSupplierStatementTemplate = InvoiceDeliveryService.GetDefaultSupplierStatementTemplate()
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiTemplates", "Messaging templates request failed.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleSendStatementEmailAsync(string body)
        {
            string? tempPdfPath = null;
            try
            {
                var req = TryDeserialize<SendStatementEmailDto>(body);
                if (req == null || req.EntityId <= 0 || string.IsNullOrWhiteSpace(req.ToEmail))
                    return JsonError(400, "EntityId and recipient email are required");

                bool isSupplier = string.Equals(req.Type?.Trim(), "Supplier", StringComparison.OrdinalIgnoreCase);
                string entityName = req.EntityName?.Trim() ?? "";
                decimal totalCredit = 0m, paid = 0m, debt = 0m;

                if (isSupplier)
                {
                    var dt = await DatabaseService.QueryAsync(
                        "SELECT FIRST 1 Nom, Credit, Versement, Remise FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                        new[] { new FbParameter("@id", req.EntityId) });
                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        if (string.IsNullOrWhiteSpace(entityName)) entityName = r["Nom"]?.ToString() ?? "";
                        totalCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;
                        paid = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m;
                        debt = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : Math.Max(0m, totalCredit - paid);
                    }
                    tempPdfPath = await InvoiceDeliveryService.GenerateSupplierStatementPdfAsync(req.EntityId, entityName);
                }
                else
                {
                    var dt = await DatabaseService.QueryAsync(
                        "SELECT FIRST 1 Nom_Client, Credit, Versement, Remise FROM Clients WHERE ID_Client = @id",
                        new[] { new FbParameter("@id", req.EntityId) });
                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        if (string.IsNullOrWhiteSpace(entityName)) entityName = r["Nom_Client"]?.ToString() ?? "";
                        totalCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;
                        paid = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m;
                        debt = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : Math.Max(0m, totalCredit - paid);
                    }
                    tempPdfPath = await InvoiceDeliveryService.GenerateCustomerStatementPdfAsync(req.EntityId, entityName);
                }

                if (string.IsNullOrWhiteSpace(tempPdfPath) || !File.Exists(tempPdfPath))
                    return JsonError(500, "Statement PDF generation failed");

                var shop = await DatabaseService.GetShopInfoAsync();
                string customMsg = req.CustomMessage ?? "";
                if (string.IsNullOrWhiteSpace(customMsg))
                {
                    if (isSupplier)
                    {
                        string tmpl = await DatabaseService.GetSupplierStatementTemplateAsync();
                        customMsg = InvoiceDeliveryService.FormatSupplierStatementTemplate(tmpl, entityName, totalCredit, paid, debt, shop);
                    }
                    else
                    {
                        string tmpl = await DatabaseService.GetDebtReminderTemplateAsync();
                        customMsg = InvoiceDeliveryService.FormatDebtReminderTemplate(tmpl, entityName, debt, totalCredit, paid, shop);
                    }
                }

                var docNo = isSupplier ? $"STMT-SUP-{req.EntityId}" : $"STMT-{req.EntityId}";
                var (ok, msg) = await InvoiceDeliveryService.SendInvoiceEmailAsync(
                    req.ToEmail.Trim(), docNo, tempPdfPath, entityName, shop, totalCredit, paid, debt, customMsg);

                if (ok && (req.SaveContact ?? true))
                {
                    if (isSupplier)
                        await DatabaseService.SaveSupplierContactAsync(req.EntityId, req.Phone ?? "", req.ToEmail.Trim());
                    else
                        await DatabaseService.SaveCustomerContactAsync(req.EntityId, req.Phone ?? "", req.ToEmail.Trim());
                }

                return ok
                    ? (200, JsonSerializer.Serialize(new { success = true, message = msg }))
                    : JsonError(400, msg);
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiEmail", "Failed sending statement email.", ex);
                return JsonError(500, ex.Message);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPdfPath) && File.Exists(tempPdfPath))
                {
                    try { File.Delete(tempPdfPath); } catch { }
                }
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleSaveContactAsync(string body)
        {
            try
            {
                var req = TryDeserialize<SaveContactApiDto>(body);
                if (req == null || req.EntityId <= 0)
                    return JsonError(400, "EntityId is required");

                if (string.Equals(req.Type?.Trim(), "Supplier", StringComparison.OrdinalIgnoreCase))
                    await DatabaseService.SaveSupplierContactAsync(req.EntityId, req.Phone?.Trim() ?? "", req.Email?.Trim() ?? "");
                else
                    await DatabaseService.SaveCustomerContactAsync(req.EntityId, req.Phone?.Trim() ?? "", req.Email?.Trim() ?? "");

                return (200, JsonSerializer.Serialize(new { success = true }));
            }
            catch (Exception ex)
            {
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleRecordSaleApiAsync(string body)
        {
            try
            {
                var req = TryDeserialize<RecordSaleApiDto>(body);
                if (req == null || string.IsNullOrWhiteSpace(req.InvoiceNo) || req.Lines == null || req.Lines.Count == 0)
                    return JsonError(400, "InvoiceNo and sale lines are required");

                var lineInputs = new List<SaleLineInput>(req.Lines.Count);
                foreach (var l in req.Lines)
                {
                    if (l.ArticleId <= 0 || l.Quant <= 0)
                        return JsonError(400, "Each sale line requires ArticleId > 0 and Quant > 0");
                    decimal netUnitPrice = Math.Max(0m, l.UnitPrice);
                    decimal catalogPrice = l.CatalogUnitPrice > 0m ? l.CatalogUnitPrice : netUnitPrice;
                    decimal discPct = Math.Clamp(l.DiscountPercent, 0m, 100m);
                    lineInputs.Add(new SaleLineInput(
                        l.ArticleId,
                        l.Quant,
                        string.IsNullOrWhiteSpace(l.Unit) ? "Pcs" : l.Unit.Trim(),
                        netUnitPrice,
                        catalogPrice,
                        discPct));
                }

                int clientId = req.ClientId.GetValueOrDefault() > 0 ? req.ClientId!.Value : 0;
                decimal discount = Math.Max(0m, req.Discount);
                decimal paidAmount = clientId > 0 ? Math.Max(0m, req.PaidAmount) : 0m;

                await SalesService.RecordSaleWithPaymentAsync(
                    req.InvoiceNo.Trim(),
                    clientId,
                    req.UserId,
                    lineInputs,
                    discount,
                    paidAmount,
                    req.PaymentNotes);

                return (200, JsonSerializer.Serialize(new { success = true, invoiceNo = req.InvoiceNo.Trim() }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiSales", "Failed to record mobile POS sale.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<(int StatusCode, string Json)> HandleRecordPurchaseApiAsync(string body)
        {
            try
            {
                var req = TryDeserialize<RecordPurchaseApiDto>(body);
                if (req == null || string.IsNullOrWhiteSpace(req.InvoiceNo) || req.Lines == null || req.Lines.Count == 0)
                    return JsonError(400, "InvoiceNo and purchase lines are required");

                var items = new List<Nexus.Models.PurchaseItem>(req.Lines.Count);
                foreach (var l in req.Lines)
                {
                    if (l.Qty <= 0)
                        return JsonError(400, "Each purchase line requires Qty > 0");

                    DateTime? expDate = null;
                    if (!string.IsNullOrWhiteSpace(l.DatePeremption) && DateTime.TryParse(l.DatePeremption, out var dt))
                        expDate = dt;

                    items.Add(new Nexus.Models.PurchaseItem
                    {
                        Reference = l.Reference ?? "",
                        CodeBarres = l.CodeBarres ?? "",
                        Designation = l.Designation ?? "",
                        Marque = l.Marque ?? "",
                        Category = l.Category ?? "",
                        Unit = string.IsNullOrWhiteSpace(l.Unit) ? "Pcs" : l.Unit.Trim(),
                        Qty = l.Qty,
                        Price = Math.Max(0m, l.Price),
                        PrixGros = Math.Max(0m, l.PrixGros),
                        PrixDetail = Math.Max(0m, l.PrixDetail),
                        StockMin = l.StockMin,
                        Tva = l.Tva,
                        DatePeremption = expDate
                    });
                }

                int? supplierId = req.SupplierId.GetValueOrDefault() > 0 ? req.SupplierId!.Value : null;
                decimal paidAmount = supplierId.HasValue ? Math.Max(0m, req.PaidAmount) : 0m;

                await PurchaseService.RecordPurchaseWithPaymentAsync(
                    req.InvoiceNo.Trim(),
                    supplierId,
                    req.UserId,
                    items,
                    paidAmount,
                    req.PaymentNotes);

                return (200, JsonSerializer.Serialize(new { success = true, invoiceNo = req.InvoiceNo.Trim() }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiPurchases", "Failed to record atomic purchase.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static (DateTime From, DateTime To) ParseDateRangeQuery(Dictionary<string, string> qs)
        {
            DateTime to = DateTime.Today;
            DateTime from = DateTime.Today.AddDays(-7);
            if (qs.TryGetValue("from", out var fs) && DateTime.TryParse(fs, out var parsedFrom))
                from = parsedFrom.Date;
            if (qs.TryGetValue("to", out var ts) && DateTime.TryParse(ts, out var parsedTo))
                to = parsedTo.Date;
            if (to < from) to = from;
            return (from, to);
        }

        private static async Task<(int StatusCode, string Json)> HandleAnalyticsApiAsync(Dictionary<string, string> qs)
        {
            try
            {
                string mode = qs.TryGetValue("type", out var t) ? t : "sales";
                var (from, to) = ParseDateRangeQuery(qs);
                var data = await InvoiceReportApiService.GetAnalyticsReportAsync(mode, from, to);
                return (200, JsonSerializer.Serialize(new { success = true, data }));
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiReports", "Failed loading analytics report.", ex);
                return JsonError(500, ex.Message);
            }
        }

        private static async Task<byte[]?> HandleSummaryPdfBytesAsync(bool isPurchase, Dictionary<string, string> qs)
        {
            var (from, to) = ParseDateRangeQuery(qs);
            string? search = qs.TryGetValue("q", out var q) && !string.IsNullOrWhiteSpace(q) ? q : null;
            string lang = qs.TryGetValue("lang", out var l) ? l : "";
            var options = new InvoicePdfOptions
            {
                Language = string.IsNullOrEmpty(lang) ? null : lang,
                DisableLogo = qs.TryGetValue("nologo", out var nl) && nl == "1" ? true : null
            };

            string idKey = isPurchase ? "supplierId" : "clientId";
            int? entityId = qs.TryGetValue(idKey, out var idStr) && int.TryParse(idStr, out int parsedId) ? parsedId : null;

            return isPurchase
                ? await InvoiceReportApiService.GeneratePurchaseSummaryPdfAsync(from, to, entityId, search, options)
                : await InvoiceReportApiService.GenerateSalesSummaryPdfAsync(from, to, entityId, search, options);
        }

        private static async Task<(int StatusCode, string Json)> HandleOrdersListAsync(Dictionary<string, string> qs)
        {
            try
            {
                string? status = qs.TryGetValue("status", out var st) ? st : null;
                int? supplierId = qs.TryGetValue("supplierId", out var sidStr) && int.TryParse(sidStr, out int sid) && sid > 0 ? sid : null;
                string? search = qs.TryGetValue("q", out var q) ? q : null;
                int limit = qs.TryGetValue("limit", out var lStr) && int.TryParse(lStr, out int lim) ? lim : 150;

                var list = await SupplierOrderService.GetOrdersAsync(status, supplierId, search, limit);
                return (200, JsonSerializer.Serialize(new { success = true, orders = list }));
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleOrderDetailsAsync(Dictionary<string, string> qs)
        {
            try
            {
                if (!qs.TryGetValue("id", out var idStr) || !int.TryParse(idStr, out int orderId) || orderId <= 0)
                    return JsonError(400, "Order id is required");

                var order = await SupplierOrderService.GetOrderByIdAsync(orderId);
                if (order == null) return JsonError(404, "Order not found");
                return (200, JsonSerializer.Serialize(new { success = true, order }));
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleOrderProductsAsync(Dictionary<string, string> qs)
        {
            try
            {
                string? q = qs.TryGetValue("q", out var qVal) ? qVal : null;
                int? supplierId = qs.TryGetValue("supplierId", out var sidStr) && int.TryParse(sidStr, out int sid) && sid > 0 ? sid : null;
                int limit = qs.TryGetValue("limit", out var lStr) && int.TryParse(lStr, out int lim) ? lim : 80;

                var products = await SupplierOrderService.SearchCatalogProductsAsync(q, supplierId, limit);
                return (200, JsonSerializer.Serialize(new { success = true, items = SupplierOrderService.ToLineDtos(products) }));
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleOrderLowStockAsync(Dictionary<string, string> qs)
        {
            try
            {
                int? supplierId = qs.TryGetValue("supplierId", out var sidStr) && int.TryParse(sidStr, out int sid) && sid > 0 ? sid : null;
                var products = await SupplierOrderService.GetLowStockCandidatesAsync(supplierId);
                return (200, JsonSerializer.Serialize(new { success = true, items = SupplierOrderService.ToLineDtos(products) }));
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleSaveOrderApiAsync(string body)
        {
            try
            {
                var req = TryDeserialize<SupplierOrderRecordDto>(body);
                if (req == null) return JsonError(400, "Invalid order payload");

                var (ok, orderId, orderNo, err) = await SupplierOrderService.SaveOrderAsync(req, req.UserID);
                if (!ok) return JsonError(400, err);
                return (200, JsonSerializer.Serialize(new { success = true, orderId, orderNo, message = "Order saved" }));
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleOrderStatusApiAsync(string body)
        {
            try
            {
                var req = TryDeserialize<OrderStatusUpdateDto>(body);
                if (req == null || req.OrderId <= 0 || string.IsNullOrWhiteSpace(req.Status))
                    return JsonError(400, "OrderId and Status are required");

                bool ok = await SupplierOrderService.UpdateOrderStatusAsync(req.OrderId, req.Status, req.ConvertedInvoiceNo);
                return ok
                    ? (200, JsonSerializer.Serialize(new { success = true, message = "Status updated" }))
                    : JsonError(400, "Failed to update order status");
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleDeleteOrderApiAsync(string body)
        {
            try
            {
                var req = TryDeserialize<OrderIdDto>(body);
                if (req == null || req.OrderId <= 0)
                    return JsonError(400, "OrderId is required");

                bool ok = await SupplierOrderService.DeleteOrderAsync(req.OrderId);
                return ok
                    ? (200, JsonSerializer.Serialize(new { success = true, message = "Order deleted" }))
                    : JsonError(400, "Failed to delete order");
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<(int StatusCode, string Json)> HandleSupplierOrderTemplateAsync(string method, string body)
        {
            try
            {
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var req = TryDeserialize<SupplierOrderTemplateDto>(body);
                    if (req == null) return JsonError(400, "Invalid template payload");
                    await DatabaseService.SaveSupplierOrderTemplateAsync(req.Template ?? "");
                    return (200, JsonSerializer.Serialize(new { success = true, message = "Template saved" }));
                }
                else
                {
                    string tmpl = await DatabaseService.GetSupplierOrderTemplateAsync();
                    return (200, JsonSerializer.Serialize(new { success = true, template = tmpl }));
                }
            }
            catch (Exception ex) { return JsonError(500, ex.Message); }
        }

        private static async Task<byte[]?> HandleSupplierOrderPdfBytesAsync(string body)
        {
            var req = TryDeserialize<SupplierOrderRecordDto>(body);
            if (req == null) return null;
            return await SupplierOrderService.GeneratePdfBytesAsync(
                inlineOrder: req,
                orderId: req.OrderID,
                hidePricesOverride: req.HidePrices,
                langOverride: req.Language);
        }

        private static async Task<(int StatusCode, string Json)> HandleSendSupplierOrderEmailAsync(string body)
        {
            try
            {
                var req = TryDeserialize<SendSupplierOrderEmailDto>(body);
                if (req == null || string.IsNullOrWhiteSpace(req.ToEmail))
                    return JsonError(400, "Recipient email is required");

                var orderData = req.Order;
                if ((orderData == null || orderData.Items.Count == 0) && req.OrderId > 0)
                    orderData = await SupplierOrderService.GetOrderByIdAsync(req.OrderId);

                if (orderData == null || orderData.Items.Count == 0)
                    return JsonError(400, "Order items are required");

                bool hidePrices = req.HidePrices ?? orderData.HidePrices;
                byte[]? pdfBytes = await SupplierOrderService.GeneratePdfBytesAsync(
                    inlineOrder: orderData,
                    orderId: orderData.OrderID > 0 ? orderData.OrderID : req.OrderId,
                    hidePricesOverride: hidePrices,
                    langOverride: req.Language);

                if (pdfBytes == null || pdfBytes.Length == 0)
                    return JsonError(500, "Failed to generate supplier order PDF");

                string orderNo = string.IsNullOrWhiteSpace(orderData.OrderNo) ? SupplierOrderService.GenerateOrderNumber() : orderData.OrderNo;
                string docTitle = orderNo.StartsWith("BC-", StringComparison.OrdinalIgnoreCase) ? orderNo : $"BC-{orderNo}";
                string msg = req.CustomMessage ?? "";
                if (string.IsNullOrWhiteSpace(msg))
                {
                    var shop = await DatabaseService.GetShopInfoAsync();
                    string tmpl = await DatabaseService.GetSupplierOrderTemplateAsync();
                    msg = InvoiceDeliveryService.FormatSupplierOrderTemplate(
                        tmpl,
                        orderData.SupplierName,
                        orderNo,
                        orderData.Items.Count,
                        hidePrices ? 0 : orderData.Items.Sum(x => x.TotalEstimated),
                        shop);
                }

                var res = await SendPdfAttachmentEmailAsync(
                    req.ToEmail.Trim(),
                    docTitle,
                    orderData.SupplierName ?? "",
                    pdfBytes,
                    hidePrices ? 0 : orderData.Items.Sum(x => x.TotalEstimated),
                    0,
                    0,
                    msg);

                if (res.StatusCode == 200 && (orderData.OrderID > 0 || req.OrderId > 0))
                    await SupplierOrderService.UpdateOrderStatusAsync(orderData.OrderID > 0 ? orderData.OrderID : req.OrderId, "Sent");

                return res;
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiEmail", "Failed sending supplier order email.", ex);
                return JsonError(500, ex.Message);
            }
        }

        public static string EncryptResponseString(object responseObj, string secret)
        {
            var json = JsonSerializer.Serialize(responseObj);
            if (!string.IsNullOrEmpty(secret))
            {
                var encrypted = EncryptionService.Encrypt(json, secret);
                return JsonSerializer.Serialize(new EncryptedWrapper { data = encrypted });
            }
            return json;
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(query)) return result;

            string clean = query.TrimStart('?');
            foreach (var part in clean.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                string key = Uri.UnescapeDataString(kv[0]);
                string val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
                result[key] = val;
            }
            return result;
        }

        private static string EscapeJson(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(value);
        }

        private static async Task WriteEncryptedResponse(HttpContext context, object responseObj, string secret)
        {
            var json = JsonSerializer.Serialize(responseObj);
            context.Response.ContentType = "application/json; charset=utf-8";
            if (!string.IsNullOrEmpty(secret))
            {
                var encrypted = EncryptionService.Encrypt(json, secret);
                await context.Response.WriteAsync($"{{\"data\":\"{EscapeJson(encrypted)}\"}}");
            }
            else
            {
                await context.Response.WriteAsync(json);
            }
        }

        private static T? TryDeserialize<T>(string json) where T : class
        {
            try { return JsonSerializer.Deserialize<T>(json, _caseInsensitiveJsonOpts); }
            catch { return null; }
        }

        private static T? DeserializeOrNull<T>(string json) where T : class
        {
            try { return JsonSerializer.Deserialize<T>(json, _caseInsensitiveJsonOpts); }
            catch { return null; }
        }

        private static FbParameter[]? BuildSqlParams(List<DbParamDto>? dtoList)
        {
            if (dtoList == null || dtoList.Count == 0) return null;
            return dtoList.Select(p => {
                object sqlVal = DBNull.Value;
                if (p.Value.HasValue) {
                    var el = p.Value.Value;
                        sqlVal = el.ValueKind switch {
                            JsonValueKind.True => true, JsonValueKind.False => false,
                            JsonValueKind.Number => el.GetDecimal(),
                            JsonValueKind.Null => DBNull.Value, _ => el.GetString() ?? (object)DBNull.Value
                        };
                }
                return new FbParameter(p.Name, sqlVal);
            }).ToArray();
        }
    }

    // ─────────────────────────────────────────────
    // DTOs
    // ─────────────────────────────────────────────

    public class RpcResultDto
    {
        public bool success { get; set; }
        public string? error { get; set; }
        public string? type { get; set; }
        public List<Dictionary<string, object?>>? rows { get; set; }
        public int? count { get; set; }
        public int? rowsAffected { get; set; }
    }

    public class RpcRequest
    {
        public string Sql { get; set; } = "";
        public List<DbParamDto>? Params { get; set; }
    }

    public class DbParamDto { public string Name { get; set; } = ""; public JsonElement? Value { get; set; } }

    public class EncryptedWrapper
    {
        public string data { get; set; } = "";
    }

    public class ScannerScanRequest
    {
        public string Barcode { get; set; } = "";
    }

    public class GeminiSettingsDto
    {
        public string ApiKey { get; set; } = "";
        public string ModelName { get; set; } = "";
    }

    public class StoreSettingsDto
    {
        public string? ShopName { get; set; }
        public string? ShopPhone { get; set; }
        public string? ShopAddress { get; set; }
        public string? ShopRC { get; set; }
        public string? ShopTaxId { get; set; }
        public string? OwnerName { get; set; }
        public string? ShopEmail { get; set; }
        public string? ShopWebsite { get; set; }
        public string? ShopICE { get; set; }
        public string? ShopNIS { get; set; }
        public string? FooterText { get; set; }
        public string? DebtReminderTemplate { get; set; }
        public string? LogoBase64 { get; set; }
        public bool? ClearLogo { get; set; }
    }

    public class FinanceSettingsDto
    {
        public decimal? CreditCeiling { get; set; }
        public decimal? SupplierCreditCeiling { get; set; }
        public bool? CustomerCreditAlert { get; set; }
        public bool? SupplierCreditAlert { get; set; }
        public int? CreditBlockPolicy { get; set; }
        public string? DebtReminderTemplate { get; set; }
        public bool? ShowClientDialogTaxFields { get; set; }
        public bool? ShowSuppDialogTaxFields { get; set; }
        public bool? ShowPrice3 { get; set; }
        public bool? ShowPrice4 { get; set; }
        public bool? EnableDiscount { get; set; }
    }

    public class ApplyMarginsDto
    {
        public decimal WholesaleMargin { get; set; }
        public decimal RetailMargin { get; set; }
        public decimal Price3Margin { get; set; }
        public decimal Price4Margin { get; set; }
        public bool OnlyUnset { get; set; } = true;
    }

    public class MobileLoginDto
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
    }

    public class ChangePasswordDto
    {
        public int UserId { get; set; }
        public string CurrentPassword { get; set; } = "";
        public string NewPassword { get; set; } = "";
    }

    public class ManageUserDto
    {
        public string Action { get; set; } = "";
        public int UserId { get; set; }
        public string FullName { get; set; } = "";
        public string UserName { get; set; } = "";
        public string Password { get; set; } = "";
        public string? UserRole { get; set; }
        public bool CanSell { get; set; }
        public bool CanBuy { get; set; }
        public bool CanAccessStock { get; set; }
        public bool CanManageClients { get; set; }
        public bool CanManageSuppliers { get; set; }
    }

    public class SendInvoiceEmailDto
    {
        public string ToEmail { get; set; } = "";
        public string InvoiceNo { get; set; } = "";
        public string ReportType { get; set; } = "a4";
        public string? Language { get; set; }
        public string CustomerName { get; set; } = "";
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        public decimal Remaining { get; set; }
        public string? CustomMessage { get; set; }
        public bool? ShowDebtSummary { get; set; }
        public bool? ShowPriceHt { get; set; }
        public bool? ShowTvaRate { get; set; }
        public bool? SaleTotalTtc { get; set; }
        public int? ThermalPaperWidth { get; set; }
        public bool? DisableLogo { get; set; }
    }

    public class OrderStatusUpdateDto
    {
        public int OrderId { get; set; }
        public string Status { get; set; } = "";
        public string? ConvertedInvoiceNo { get; set; }
    }

    public class OrderIdDto
    {
        public int OrderId { get; set; }
    }

    public class SupplierOrderTemplateDto
    {
        public string Template { get; set; } = "";
    }

    public class SendSupplierOrderEmailDto
    {
        public string ToEmail { get; set; } = "";
        public int OrderId { get; set; }
        public SupplierOrderRecordDto? Order { get; set; }
        public string? CustomMessage { get; set; }
        public bool? HidePrices { get; set; }
        public string? Language { get; set; }
    }

    public class GmailSettingsApiDto
    {
        public string? GmailUser { get; set; }
        public string? GmailAppPassword { get; set; }
        public string? GmailSenderName { get; set; }
        public bool? ClearPassword { get; set; }
    }

    public class MessagingTemplatesApiDto
    {
        public string? InvoiceMsgTemplate { get; set; }
        public string? DebtReminderTemplate { get; set; }
        public string? SupplierOrderTemplate { get; set; }
        public string? SupplierStatementTemplate { get; set; }
    }

    public class SendStatementEmailDto
    {
        public string Type { get; set; } = "Customer";
        public int EntityId { get; set; }
        public string? EntityName { get; set; }
        public string ToEmail { get; set; } = "";
        public string? Phone { get; set; }
        public string? CustomMessage { get; set; }
        public bool? SaveContact { get; set; }
    }

    public class SaveContactApiDto
    {
        public string Type { get; set; } = "Customer";
        public int EntityId { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
    }

    public class RecordSaleApiDto
    {
        public string InvoiceNo { get; set; } = "";
        public int? ClientId { get; set; }
        public int UserId { get; set; }
        public decimal Discount { get; set; }
        public decimal PaidAmount { get; set; }
        public string? PaymentNotes { get; set; }
        public List<RecordSaleLineDto> Lines { get; set; } = new();
    }

    public class RecordSaleLineDto
    {
        public int ArticleId { get; set; }
        public decimal Quant { get; set; }
        public string Unit { get; set; } = "Pcs";
        public decimal UnitPrice { get; set; }
        public decimal CatalogUnitPrice { get; set; }
        public decimal DiscountPercent { get; set; }
    }

    public class RecordPurchaseApiDto
    {
        public string InvoiceNo { get; set; } = "";
        public int? SupplierId { get; set; }
        public int UserId { get; set; }
        public decimal PaidAmount { get; set; }
        public string? PaymentNotes { get; set; }
        public List<RecordPurchaseLineDto> Lines { get; set; } = new();
    }

    public class RecordPurchaseLineDto
    {
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public string Unit { get; set; } = "Pcs";
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal PrixGros { get; set; }
        public decimal PrixDetail { get; set; }
        public decimal? StockMin { get; set; }
        public decimal? Tva { get; set; }
        public string? DatePeremption { get; set; }
    }

    public class ColumnVisibilityApiDto
    {
        public List<string>? HiddenColumns { get; set; }
        public int? ExpiryAlertDays { get; set; }
    }
}
