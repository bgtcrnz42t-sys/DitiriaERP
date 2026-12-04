using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Nexus.Resources;

namespace Nexus.Services
{
    public enum FirstRunResult
    {
        Pending,
        Completed,
        CompletedWithWarning,
        Cancelled,
        Failed
    }

    /// <summary>
    /// One-time / first-run infrastructure setup: Firebird detection & install,
    /// service startup and SYSDBA password reset. The database connection itself
    /// is handled by the LoginWindow. All methods are synchronous helpers meant
    /// to be awaited via Task.Run by the FirstRunSetupControl so the UI thread
    /// stays responsive.
    /// </summary>
    public static class FirstRunService
    {
        public const string DefaultSysdbaPassword = "Imadev9954";
        public const string FirebirdServiceName = "FirebirdServerDefaultInstance";
        private const string FirebirdInstallerFileName = "Firebird-5.0.4.1812-0-windows-x64.exe";

        private static readonly string ServerPrefsFile = Path.Combine(
            DatabaseService.DataDir, "server_prefs.json");

        private static readonly string SetupDoneFile = Path.Combine(
            DatabaseService.DataDir, "setup_done.json");


        private static string S(string key)
        {
            return Strings.ResourceManager.GetString(key, Strings.Culture) ?? key;
        }

        private static string SF(string key, params object[] args)
        {
            try { return string.Format(S(key), args); }
            catch { return S(key); }
        }

        /// <summary>
        /// The setup runs exactly once after installation. "Done" is marked only
        /// after a successful DB connect test + saved server_prefs, so a genuine
        /// failure (e.g. Firebird missing) still lets the wizard run again.
        /// </summary>
        public static bool IsWizardRequired()
        {
            if (IsSetupDone()) return false;
            if (!File.Exists(ServerPrefsFile)) return true;
            return !IsFirebirdInstalled();
        }

        private static bool IsSetupDone()
        {
            try { return File.Exists(SetupDoneFile); }
            catch { return false; }
        }

        public static void MarkSetupDone()
        {
            try { File.WriteAllText(SetupDoneFile, JsonSerializer.Serialize(new { done = true, date = DateTime.UtcNow })); }
            catch { }
        }

        public static bool IsFirebirdInstalled()
        {
            try
            {
                using var sc = new ServiceController(FirebirdServiceName);
                return sc.Status == ServiceControllerStatus.Running ||
                       sc.Status == ServiceControllerStatus.Stopped ||
                       sc.Status == ServiceControllerStatus.PausePending ||
                       sc.Status == ServiceControllerStatus.ContinuePending;
            }
            catch
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Firebird Project\Firebird Server");
                    if (key != null) return true;
                    using var key32 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Firebird Project\Firebird Server");
                    return key32 != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>Runs the Firebird silent installer (elevated), downloading it on-demand if not found locally. Returns null on success.</summary>
        public static async System.Threading.Tasks.Task<string?> InstallFirebirdAsync(IProgress<string> progress, System.Threading.CancellationToken cancellationToken = default)
        {
            string installer = DependencyDownloadService.GetFirebirdInstallerPath();

            progress?.Report(S("wizard_sv_locating"));

            if (!File.Exists(installer) || new FileInfo(installer).Length < 1024 * 1024)
            {
                progress?.Report(S("wizard_install_preparing"));
                var downloadProgress = new Progress<DownloadProgressReport>(report =>
                {
                    progress?.Report($"Firebird 5: {report.FormattedProgress}");
                });

                var (success, downloadedPath, error) = await DependencyDownloadService.DownloadFirebirdAsync(downloadProgress, cancellationToken);
                if (!success || !File.Exists(downloadedPath))
                {
                    return error ?? S("wizard_sv_install_missing");
                }
                installer = downloadedPath;
            }

            progress?.Report(S("wizard_sv_install_start"));

            var psi = new ProcessStartInfo
            {
                FileName = installer,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            try
            {
                using var process = Process.Start(psi);
                if (process == null)
                    return S("wizard_sv_install_cant_start");
                if (!await System.Threading.Tasks.Task.Run(() => process.WaitForExit(5 * 60 * 1000), cancellationToken))
                {
                    try { process.Kill(); } catch { }
                    return S("wizard_sv_install_timeout");
                }
            }
            catch (Exception ex)
            {
                return SF("wizard_sv_install_cancelled", ex.Message);
            }

            progress?.Report(S("wizard_sv_wait_service"));
            for (int i = 0; i < 60; i++)
            {
                if (IsFirebirdInstalled()) return null;
                await System.Threading.Tasks.Task.Delay(1000, cancellationToken);
            }

            return S("wizard_sv_no_service");
        }

        /// <summary>Runs the bundled Firebird silent installer (elevated). Returns null on success.</summary>
        public static string? InstallFirebird(IProgress<string> progress)
        {
            return InstallFirebirdAsync(progress).GetAwaiter().GetResult();
        }

        /// <summary>Ensures the Firebird service is running (starts it if stopped). Returns null on success.</summary>
        public static string? EnsureFirebirdServiceRunning(IProgress<string> progress)
        {
            ServiceController? sc = null;
            try { sc = new ServiceController(FirebirdServiceName); }
            catch { }
            if (sc == null)
                return S("wizard_sv_service_notfound");

            try
            {
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    progress?.Report(S("wizard_sv_service_already"));
                    return null;
                }

                if (sc.Status == ServiceControllerStatus.Stopped || sc.Status == ServiceControllerStatus.StopPending)
                {
                    progress?.Report(S("wizard_sv_service_starting"));
                    try
                    {
                        sc.Start();
                    }
                    catch
                    {
                        // ServiceController start may require elevation; retry via sc.exe with a UAC prompt.
                        if (!RunElevated("sc", $"start \"{FirebirdServiceName}\""))
                            return S("wizard_sv_service_cant_start");
                    }
                }
            }
            catch (Exception ex)
            {
                return SF("wizard_sv_service_error", ex.Message);
            }

            for (int i = 0; i < 90; i++)
            {
                try
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Running)
                    {
                        progress?.Report(S("wizard_sv_service_running"));
                        return null;
                    }
                }
                catch { }
                System.Threading.Thread.Sleep(1000);
            }

            return S("wizard_sv_service_timeout");
        }

        /// <summary>
        /// Resets the SYSDBA password from the Firebird default ("masterkey") to the
        /// application known value. Succeeds silently on our own install; if Firebird
        /// was already present with a custom password, <paramref name="warned"/> is set.
        /// </summary>
        public static string? ResetSysdbaPassword(IProgress<string> progress, out bool warned)
        {
            warned = false;

            string? isql = FindFirebirdIsql();
            if (isql == null)
            {
                warned = true;
                progress?.Report(S("wizard_sv_secure_no_isql"));
                return null;
            }

            progress?.Report(S("wizard_sv_secure_working"));

            string sqlScript = $"ALTER USER SYSDBA PASSWORD '{DefaultSysdbaPassword}';\nCOMMIT;\n";
            string tempScriptFile = Path.Combine(Path.GetTempPath(), "ditiria_fb_setup.sql");
            try
            {
                File.WriteAllText(tempScriptFile, sqlScript);

                var psi = new ProcessStartInfo
                {
                    FileName = isql,
                    Arguments = BuildIsqlArgs(tempScriptFile),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    warned = true;
                    return null;
                }

                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode == 0)
                {
                    progress?.Report(S("wizard_sv_secure_done"));
                    return null;
                }

                warned = true;
                progress?.Report(S("wizard_sv_secure_warn"));
                System.Diagnostics.Debug.WriteLine($"[Setup] isql output: {output} {error}");
                return null;
            }
            catch (Exception ex)
            {
                warned = true;
                System.Diagnostics.Debug.WriteLine($"[Setup] password change error: {ex.Message}");
                return null;
            }
            finally
            {
                try { if (File.Exists(tempScriptFile)) File.Delete(tempScriptFile); } catch { }
            }
        }

        /// <summary>
        /// isql needs a target database to run statements against. Use the local
        /// Nexus DB file when available (localhost service protocol), otherwise
        /// pass only the script so isql still opens its default console target.
        /// </summary>
        private static string BuildIsqlArgs(string tempScriptFile)
        {
            string? db = DatabaseService.FirebirdDbPath;
            if (!string.IsNullOrEmpty(db) && File.Exists(db))
                return $"-user SYSDBA -password masterkey localhost:\"{db}\" -i \"{tempScriptFile}\"";
            return $"-user SYSDBA -password masterkey -i \"{tempScriptFile}\"";
        }

        /// <summary>
        /// Builds the embedded Nexus DB connection string (localhost, SYSDBA).
        /// Used by the setup so a working connection is persisted for the
        /// LoginWindow to reuse.
        /// </summary>
        public static string? GetLocalConnectionString()
        {
            string? db = DatabaseService.FirebirdDbPath;
            if (string.IsNullOrEmpty(db) || !File.Exists(db)) return null;
            return $"Database={db};DataSource=localhost;User=SYSDBA;Password={DefaultSysdbaPassword};Charset=UTF8;ServerType=0;Pooling=true;Connection Lifetime=300;";
        }

        private static string? FindFirebirdIsql()
        {
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            string[] candidates =
            {
                Path.Combine("Firebird", "Firebird_5_0", "isql.exe"),
                Path.Combine("Firebird", "Firebird_5_0", "bin", "isql.exe"),
                Path.Combine("Firebird", "Firebird_5_0", "bin", "isql.exe")
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                foreach (string c in candidates)
                {
                    string path = Path.Combine(root, c);
                    if (File.Exists(path)) return path;
                }

                string fbRoot = Path.Combine(root, "Firebird");
                if (!Directory.Exists(fbRoot)) continue;
                foreach (string dir in Directory.GetDirectories(fbRoot))
                {
                    foreach (string sub in new[] { dir, Path.Combine(dir, "bin") })
                    {
                        string p = Path.Combine(sub, "isql.exe");
                        if (File.Exists(p)) return p;
                    }
                }
            }

            return null;
        }

        private static bool RunElevated(string file, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = file,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var process = Process.Start(psi);
                process?.WaitForExit();
                return process != null && process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}