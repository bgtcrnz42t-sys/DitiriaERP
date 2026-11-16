using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Nexus.Resources;

namespace Nexus.Services
{
    public sealed record DownloadProgressReport(
        long BytesReceived,
        long? TotalBytesToReceive,
        double ProgressPercentage,
        string FormattedStatus,
        double SpeedBytesPerSec)
    {
        public string FormattedProgress => TotalBytesToReceive.HasValue && TotalBytesToReceive.Value > 0
            ? $"{ProgressPercentage:F0}% ({BytesReceived / 1048576.0:F1} MB / {TotalBytesToReceive.Value / 1048576.0:F1} MB)"
            : $"{BytesReceived / 1048576.0:F1} MB";
    }

    /// <summary>
    /// Thread-safe service for checking and on-demand downloading of external dependencies
    /// (Firebird 5 Database Engine, RustDesk Remote Support, and Cloudflare Tunnel) with progress reporting.
    /// </summary>
    public static class DependencyDownloadService
    {
        public const string FirebirdDownloadUrl = "https://github.com/bgtcrnz42t-sys/Requairment/releases/download/v5.0.4/Firebird-5.0.4.1812-0-windows-x64.exe";
        public const string RustDeskDownloadUrl = "https://github.com/bgtcrnz42t-sys/Requairment/releases/download/v5.0.4/rustdesk-1.4.9-x86_64.exe";
        public const string CloudflaredDownloadUrl = "https://github.com/bgtcrnz42t-sys/Requairment/releases/download/v5.0.4/cloudflared.exe";

        public const string FirebirdFileName = "Firebird-5.0.4.1812-0-windows-x64.exe";
        public const string RustDeskFileName = "rustdesk-1.4.9-x86_64.exe";
        public const string CloudflaredFileName = "cloudflared.exe";

        private static readonly HttpClient HttpClient = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15)
        })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        public static string GetToolsDirectory()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "tools");
            if (!Directory.Exists(dir))
            {
                try { Directory.CreateDirectory(dir); } catch { }
            }
            return dir;
        }

        public static string GetPrerequisitesDirectory()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Prerequisites");
            if (!Directory.Exists(dir))
            {
                try { Directory.CreateDirectory(dir); } catch { }
            }
            return dir;
        }

        public static string GetFirebirdInstallerPath()
        {
            // 1. Direct tools path
            string toolsPath = Path.Combine(GetToolsDirectory(), FirebirdFileName);
            if (File.Exists(toolsPath)) return toolsPath;

            // 2. Direct Prerequisites path
            string path = Path.Combine(GetPrerequisitesDirectory(), FirebirdFileName);
            if (File.Exists(path)) return path;

            // 3. Dev environment fallback
            string devTools = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\tools", FirebirdFileName);
            if (File.Exists(devTools)) return Path.GetFullPath(devTools);

            string devAlt = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Prerequisites", FirebirdFileName);
            if (File.Exists(devAlt)) return Path.GetFullPath(devAlt);

            return toolsPath;
        }

        public static string GetRustDeskPath()
        {
            // 1. AppData installed/extracted binary
            string localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustdesk", "rustdesk.exe");
            if (File.Exists(localAppData)) return localAppData;

            // 2. Direct tools path
            string toolsPath = Path.Combine(GetToolsDirectory(), RustDeskFileName);
            if (File.Exists(toolsPath)) return toolsPath;

            string toolsExe = Path.Combine(GetToolsDirectory(), "rustdesk.exe");
            if (File.Exists(toolsExe)) return toolsExe;

            // 3. Direct Prerequisites path
            string path = Path.Combine(GetPrerequisitesDirectory(), RustDeskFileName);
            if (File.Exists(path)) return path;

            // 4. Dev environment fallback
            string devTools = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\tools", RustDeskFileName);
            if (File.Exists(devTools)) return Path.GetFullPath(devTools);

            string devAlt = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Prerequisites", RustDeskFileName);
            if (File.Exists(devAlt)) return Path.GetFullPath(devAlt);

            return toolsPath;
        }

        public static string GetCloudflaredPath()
        {
            // 1. Direct tools path
            string toolsPath = Path.Combine(GetToolsDirectory(), CloudflaredFileName);
            if (File.Exists(toolsPath)) return toolsPath;

            // 2. Direct Prerequisites path
            string path = Path.Combine(GetPrerequisitesDirectory(), CloudflaredFileName);
            if (File.Exists(path)) return path;

            // 3. LocalApplicationData fallback
            string appDataTools = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Nexus", "tools", CloudflaredFileName);
            if (File.Exists(appDataTools)) return appDataTools;

            string dbDataTools = Path.Combine(DatabaseService.DataDir, "tools", CloudflaredFileName);
            if (File.Exists(dbDataTools)) return dbDataTools;

            // 4. Dev environment fallback
            string devTools = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\tools", CloudflaredFileName);
            if (File.Exists(devTools)) return Path.GetFullPath(devTools);

            return toolsPath;
        }

        public static bool IsFirebirdInstallerAvailable()
        {
            string path = GetFirebirdInstallerPath();
            return File.Exists(path) && new FileInfo(path).Length > 1024 * 1024; // > 1MB
        }

        public static bool IsRustDeskAvailable()
        {
            string path = GetRustDeskPath();
            return File.Exists(path) && new FileInfo(path).Length > 1024 * 1024; // > 1MB
        }

        public static bool IsCloudflaredAvailable()
        {
            string path = GetCloudflaredPath();
            return File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024; // > 10MB
        }

        public static async Task<(bool success, string filePath, string? errorMessage)> DownloadFirebirdAsync(
            IProgress<DownloadProgressReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string destination = Path.Combine(GetToolsDirectory(), FirebirdFileName);
            if (IsFirebirdInstallerAvailable())
            {
                return (true, destination, null);
            }

            return await DownloadFileWithProgressAsync(
                FirebirdDownloadUrl,
                destination,
                "Firebird 5",
                progress,
                cancellationToken);
        }

        public static async Task<(bool success, string filePath, string? errorMessage)> DownloadRustDeskAsync(
            IProgress<DownloadProgressReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string destination = Path.Combine(GetToolsDirectory(), RustDeskFileName);
            if (IsRustDeskAvailable())
            {
                return (true, destination, null);
            }

            return await DownloadFileWithProgressAsync(
                RustDeskDownloadUrl,
                destination,
                "RustDesk",
                progress,
                cancellationToken);
        }

        public static async Task<(bool success, string filePath, string? errorMessage)> DownloadCloudflaredAsync(
            IProgress<DownloadProgressReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string destination = Path.Combine(GetToolsDirectory(), CloudflaredFileName);
            if (IsCloudflaredAvailable())
            {
                return (true, destination, null);
            }

            return await DownloadFileWithProgressAsync(
                CloudflaredDownloadUrl,
                destination,
                "Cloudflare Tunnel",
                progress,
                cancellationToken);
        }

        public static async Task<(bool success, string filePath, string? errorMessage)> DownloadFileWithProgressAsync(
            string url,
            string destinationPath,
            string displayName,
            IProgress<DownloadProgressReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string tempPath = destinationPath + ".downloading";
            try
            {
                string? parentDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }

                using var response = await HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                byte[] buffer = new byte[81920];
                long totalBytesRead = 0;
                int bytesRead;
                var stopwatch = Stopwatch.StartNew();
                long lastReportBytes = 0;
                var lastReportTime = stopwatch.Elapsed;

                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    totalBytesRead += bytesRead;

                    if (stopwatch.Elapsed - lastReportTime > TimeSpan.FromMilliseconds(200) || totalBytesRead == totalBytes)
                    {
                        double elapsedSec = (stopwatch.Elapsed - lastReportTime).TotalSeconds;
                        double speed = elapsedSec > 0 ? (totalBytesRead - lastReportBytes) / elapsedSec : 0;
                        lastReportBytes = totalBytesRead;
                        lastReportTime = stopwatch.Elapsed;

                        double percentage = totalBytes.HasValue && totalBytes.Value > 0
                            ? Math.Min(100.0, (totalBytesRead / (double)totalBytes.Value) * 100.0)
                            : 0;

                        string status = $"{displayName}: {totalBytesRead / 1048576.0:F1} MB" +
                                        (totalBytes.HasValue ? $" / {totalBytes.Value / 1048576.0:F1} MB ({percentage:F0}%)" : "");

                        progress?.Report(new DownloadProgressReport(totalBytesRead, totalBytes, percentage, status, speed));
                    }
                }

                await fileStream.FlushAsync(cancellationToken);
                fileStream.Close();

                if (totalBytes.HasValue && totalBytes.Value > 0 && totalBytesRead < totalBytes.Value)
                {
                    try { File.Delete(tempPath); } catch { }
                    return (false, destinationPath, $"{displayName} download was incomplete ({totalBytesRead}/{totalBytes.Value} bytes).");
                }

                if (File.Exists(destinationPath))
                {
                    try { File.Delete(destinationPath); } catch { }
                }

                File.Move(tempPath, destinationPath, true);
                AppLogger.Info("DependencyDownload", $"Successfully downloaded {displayName} to {destinationPath} ({totalBytesRead} bytes).");
                return (true, destinationPath, null);
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return (false, destinationPath, "Download was cancelled.");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                AppLogger.Error("DependencyDownload", $"Failed to download {displayName} from {url}", ex);
                return (false, destinationPath, ex.Message);
            }
        }
    }
}
