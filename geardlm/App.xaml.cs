using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.Hosting;
using Nexus.Resources;
using Nexus.Services;
using System.Text.Json;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        public static IHost? ApiHost { get; private set; }
        private static DateTime _lastBackupTime = DateTime.MinValue;
        private static System.Threading.Timer? _backupTimer;
        private static readonly string BackupStatePath = System.IO.Path.Combine(
            DatabaseService.DataDir, "backup_state.json");
        private static readonly string SoftwareRenderFlagPath = System.IO.Path.Combine(
            DatabaseService.DataDir, "render_software.flag");
        private static bool _renderFailureHandled;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private sealed class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() => dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        private static void ConfigureRenderMode()
        {
            try
            {
                if (File.Exists(SoftwareRenderFlagPath))
                {
                    RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                    AppLogger.Info("Render", "Using SoftwareOnly render mode (flag present).");
                    return;
                }

                // Low-RAM or low-free-commit systems (e.g. 4GB + integrated Intel GPU) frequently hit
                // UCEERR_RENDERTHREADFAILURE (0x88980406) when allocating D3D9 WPF composition surfaces.
                var mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem))
                {
                    const ulong sixGb = 6UL * 1024 * 1024 * 1024;
                    const ulong lowCommitBytes = 1024UL * 1024 * 1024;
                    if (mem.ullTotalPhys <= sixGb || mem.ullAvailPageFile < lowCommitBytes)
                    {
                        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                        AppLogger.Info("Render", $"Using SoftwareOnly render mode (TotalPhys={mem.ullTotalPhys / (1024 * 1024)}MB, AvailCommit={mem.ullAvailPageFile / (1024 * 1024)}MB).");
                    }
                }
            }
            catch { }
        }

        private static bool IsRenderThreadFailure(Exception? ex)
        {
            for (var cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is COMException com && (uint)com.ErrorCode == 0x88980406)
                    return true;
                if (cur.Message.Contains("UCEERR_RENDERTHREADFAILURE", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void PersistSoftwareRenderFallback()
        {
            try
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                Directory.CreateDirectory(DatabaseService.DataDir);
                File.WriteAllText(SoftwareRenderFlagPath, DateTime.UtcNow.ToString("O"));
            }
            catch { }
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            ConfigureRenderMode();
            base.OnStartup(e);

            ApplyLanguage();

            var splash = new Nexus.Views.SplashWindow();
            splash.SetStatus("Starting Ditiria ERP...");
            splash.Show();
            var splashStopwatch = System.Diagnostics.Stopwatch.StartNew();

            // Activate QuestPDF License
            try
            {
                QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
            }
            catch { }

            // Register bundled Tajawal fonts (Arabic + Latin) for PDF reports.
            // Registered explicitly so printing never depends on folder scanning.
            try
            {
                string fontDir = AppContext.BaseDirectory;
                foreach (string fontFile in new[] { "Tajawal-Regular.ttf", "Tajawal-Bold.ttf" })
                {
                    string fontPath = Path.Combine(fontDir, fontFile);
                    if (File.Exists(fontPath))
                    {
                        QuestPDF.Drawing.FontManager.RegisterFontFromFile(fontPath);
                    }
                }
            }
            catch { }

            // Initialize Licensing System (activation handled inside LoginWindow wizard)
            splash.SetStatus("Verifying license & security...");
            try
            {
                LicenseService.Initialize();
                ReportLicenseStateToServer();
            }
            catch (Exception ex)
            {
                AppLogger.Error("License", "License initialization failed at startup.", ex);
                MainWindow = null;
                splash.Close();
                MessageBox.Show(string.Format(Nexus.Resources.Strings.app_error_license_critical, ex.Message));
                Application.Current.Shutdown();
                return;
            }

            // Start Mobile API in background
            splash.SetStatus("Starting local services...");
            try
            {
                int port = ApiHostService.FindAvailablePort(5001, 10);
                ApiHostService.SetActivePort(port);
                ApiHostService.EnsureFirewallPortOpen(port);

                string localIp = ApiHostService.GetLocalIpAddress();
                var cert = ApiHostService.GenerateSelfSignedCertificate(localIp);

                ApiHost = ApiHostService.BuildApiHost(port, cert);

                await ApiHost.StartAsync();

                var hostname = QrCodeService.GetDeviceHostname();
                var ip = QrCodeService.GetLocalIpAddress();
                System.Diagnostics.Debug.WriteLine($"Mobile API started on:");
                System.Diagnostics.Debug.WriteLine($"  - Hostname: http://{hostname}:5000");
                System.Diagnostics.Debug.WriteLine($"  - IP: http://{ip}:5000");
            }
            catch (Exception ex)
            {
                AppLogger.Error("ApiHost", "Failed to start Mobile API.", ex);
            }

            // AppMode selection is handled inside LoginWindow wizard (Step 1)

            // Catch unhandled exceptions
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            DispatcherUnhandledException += App_DispatcherUnhandledException;

            // Auto-backup timer (checks every 60s, runs every 3h)
            LoadBackupState();
            _backupTimer = new System.Threading.Timer(_ => BackupTimerCallback(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));

            splash.SetStatus("Loading workspace...");
            const int minSplashMs = 1800;
            int remainingMs = minSplashMs - (int)splashStopwatch.ElapsedMilliseconds;
            if (remainingMs > 0)
            {
                await Task.Delay(remainingMs);
            }

            // First-run / repair setup (Firebird install + service + password)
            // is hosted inside the LoginWindow as an overlay, so the login
            // window is the single entry point.
            var login = new Nexus.Views.LoginWindow();
            MainWindow = login;
            MainWindow.Show();
            splash.Close();
        }

        private static void ApplyLanguage()
        {
            try
            {
                string prefPath = System.IO.Path.Combine(DatabaseService.DataDir, "lang_prefs.json");
                string culture = "en";
                if (System.IO.File.Exists(prefPath))
                {
                    var json = System.IO.File.ReadAllText(prefPath);
                    var doc = System.Text.Json.JsonDocument.Parse(json);
                    culture = doc.RootElement.GetProperty("culture").GetString() ?? "en";
                }
                var ci = new CultureInfo(culture);
                Thread.CurrentThread.CurrentUICulture = ci;
                Strings.Culture = ci;
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);

            try
            {
                _backupTimer?.Dispose();
            }
            catch { }

            StopApiHost();
            StopRustDeskProcesses();
        }

        private static void ShutdownApp()
        {
            try
            {
                var app = Current;
                if (app == null) return;

                // Stop the backup timer
                _backupTimer?.Dispose();

                // Stop the API host before shutdown
                StopApiHost();
                StopRustDeskProcesses();

                app.Shutdown();
            }
            catch { }
        }

        private static void StopRustDeskProcesses()
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("rustdesk"))
                {
                    try { p.Kill(); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Stops background timers and the embedded Mobile API host so Firebird releases
        /// all file locks before an atomic database restore swap.
        /// </summary>
        public static async Task PauseServicesForRestoreAsync()
        {
            try
            {
                _backupTimer?.Dispose();
                _backupTimer = null;
            }
            catch { }

            try
            {
                if (ApiHost != null)
                {
                    await ApiHost.StopAsync();
                    ApiHost.Dispose();
                    ApiHost = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error pausing API host: {ex.Message}");
            }
        }

        private static void StopApiHost()
        {
            try
            {
                if (ApiHost != null)
                {
                    System.Threading.Tasks.Task.Run(() => ApiHost.StopAsync()).GetAwaiter().GetResult();
                    ApiHost.Dispose();
                    ApiHost = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error stopping API: {ex.Message}");
            }
        }

        /// <summary>
        /// Sends the current license state to the Nexus Soft monitoring server
        /// in the background (first open / trial / purchase / expired / tampered).
        /// Silently fails; never blocks startup.
        /// </summary>
        private static void ReportLicenseStateToServer()
        {
            try
            {
                _ = Task.Run(async () => await Services.LicenseClient.ReportStartupAsync());
            }
            catch
            {
                // Best-effort only.
            }
        }

        private static void LoadBackupState()
        {
            try
            {
                if (System.IO.File.Exists(BackupStatePath))
                {
                    var json = System.IO.File.ReadAllText(BackupStatePath);
                    var doc = System.Text.Json.JsonDocument.Parse(json);
                    var dt = doc.RootElement.GetProperty("lastBackupTime").GetDateTime();
                    _lastBackupTime = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
                }
            }
            catch { }
        }

        private static void SaveBackupState()
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(BackupStatePath);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);
                var json = System.Text.Json.JsonSerializer.Serialize(new { lastBackupTime = _lastBackupTime });
                System.IO.File.WriteAllText(BackupStatePath, json);
            }
            catch { }
        }

        private async void BackupTimerCallback()
        {
            try
            {
                if (BackupService.IsMaintenanceInProgress) return;
                if (!LicenseService.IsActivated) return;
                if (DateTime.UtcNow - _lastBackupTime < TimeSpan.FromHours(4)) return;
                await PerformAutoBackupAsync();
            }
            catch { }
        }

        private async Task PerformAutoBackupAsync()
        {
            if (!LicenseService.IsActivated)
            {
                System.Diagnostics.Debug.WriteLine("[Backup] Skipped: license not activated");
                return;
            }
            if (DateTime.UtcNow - _lastBackupTime < TimeSpan.FromHours(4))
            {
                System.Diagnostics.Debug.WriteLine("[Backup] Skipped: less than 4h since last backup");
                return;
            }

            string path = "";
            try
            {
                var dt = DatabaseService.Query("SELECT AutoBackup, DefaultBackupPath FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count == 0) return;
                var r = dt.Rows[0];
                if (r["AutoBackup"] == DBNull.Value || !Convert.ToBoolean(r["AutoBackup"])) return;
                path = r["DefaultBackupPath"]?.ToString() ?? "";
            }
            catch { return; }
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;

            string cs = DatabaseService.ConnStr;
            if (string.IsNullOrEmpty(cs)) return;

            string fileName = $"Ditiria_Daily_{DateTime.Now:yyyyMMdd_HHmmss}.fbk";
            string fullPath = System.IO.Path.Combine(path, fileName);
            AppLogger.Info("Backup", $"Starting auto-backup to {fullPath}");

            try
            {
                await BackupService.CreateBackupAsync(fullPath, cs);
                _lastBackupTime = DateTime.UtcNow;
                SaveBackupState();
                AppLogger.Info("Backup", $"Auto-backup completed: {fullPath}");
                CleanupOldBackups(path, 10, "Ditiria_Daily_*.fbk");
            }
            catch (Exception ex)
            {
                AppLogger.Error("Backup", "Auto-backup failed.", ex);
            }
        }

        private static void CleanupOldBackups(string backupDir, int keepCount, string pattern = "Ditiria_Daily_*.fbk")
        {
            try
            {
                var files = new System.IO.DirectoryInfo(backupDir)
                    .GetFiles(pattern)
                    .OrderByDescending(f => f.CreationTime)
                    .Skip(keepCount)
                    .ToList();
                foreach (var f in files)
                {
                    try { f.Delete(); System.Diagnostics.Debug.WriteLine("[Backup] Deleted old: " + f.FullName); } catch { }
                }
            }
            catch { }
        }

        private static string GetDatabaseName(string connectionString)
        {
            try
            {
                var builder = new FirebirdSql.Data.FirebirdClient.FbConnectionStringBuilder(connectionString);
                if (!string.IsNullOrEmpty(builder.Database))
                    return System.IO.Path.GetFileNameWithoutExtension(builder.Database);
            }
            catch { }
            string? mdf = DatabaseService.FirebirdDbPath;
            if (!string.IsNullOrEmpty(mdf))
                return System.IO.Path.GetFileNameWithoutExtension(mdf);
            return "Ditiria";
        }
        
        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception? ex = e.ExceptionObject as Exception;
            AppLogger.Error("Fatal", "Unhandled AppDomain exception.", ex);
            if (IsRenderThreadFailure(ex))
            {
                PersistSoftwareRenderFallback();
                return;
            }
            MessageBox.Show(string.Format(Nexus.Resources.Strings.app_fatal_error_msg, ex?.Message, ex?.StackTrace),
                Nexus.Resources.Strings.app_fatal_error_title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        
        private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            if (IsRenderThreadFailure(e.Exception))
            {
                PersistSoftwareRenderFallback();
                if (!_renderFailureHandled)
                {
                    _renderFailureHandled = true;
                    AppLogger.Warn("UI", "Render thread failure detected; switched to software rendering fallback.", e.Exception);
                }
                e.Handled = true;
                return;
            }

            AppLogger.Error("UI", "Unhandled Dispatcher exception.", e.Exception);
            string msg = e.Exception.InnerException != null 
                ? $"{e.Exception.Message}\n\n-> {e.Exception.InnerException.Message}" 
                : e.Exception.Message;
            MessageBox.Show(string.Format(Nexus.Resources.Strings.app_error_msg, msg, e.Exception.StackTrace),
                Nexus.Resources.Strings.app_error_title, MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }

    }
}
