using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MahApps.Metro.IconPacks;
using Nexus.Models;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class RemoteSupportDialog : Window
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private const int SW_HIDE = 0;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_HIDEWINDOW = 0x0080;

        private string _rawId = "";
        private string? _rustExe;
        private CancellationTokenSource? _suppressCts;
        private CancellationTokenSource? _downloadCts;

        public RemoteSupportDialog()
        {
            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
            {
                FlowDirection = dir;
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            StartWindowSuppressor();
            await InitializeSessionAsync();
        }

        private void StartWindowSuppressor()
        {
            _suppressCts = new CancellationTokenSource();
            var token = _suppressCts.Token;

            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var procs = Process.GetProcessesByName("rustdesk");
                        foreach (var p in procs)
                        {
                            try
                            {
                                if (p.MainWindowHandle != IntPtr.Zero)
                                {
                                    SetWindowPos(p.MainWindowHandle, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_HIDEWINDOW);
                                    ShowWindow(p.MainWindowHandle, SW_HIDE);
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }

                    try
                    {
                        await Task.Delay(30, token);
                    }
                    catch { break; }
                }
            }, token);
        }

        private string? FindRustDeskExe()
        {
            if (_rustExe != null) return _rustExe;

            // 1. Direct installed/extracted binary in AppData (fastest, no sfx extraction overhead)
            string localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustdesk", "rustdesk.exe");
            if (File.Exists(localAppData)) return _rustExe = localAppData;

            // 2. Prerequisites folder next to Nexus.exe
            string path = Path.Combine(AppContext.BaseDirectory, "Prerequisites", "rustdesk-1.4.9-x86_64.exe");
            if (File.Exists(path)) return _rustExe = path;

            // 3. Dev environment fallback
            string alt = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Prerequisites\rustdesk-1.4.9-x86_64.exe");
            if (File.Exists(alt)) return _rustExe = Path.GetFullPath(alt);

            return null;
        }

        private string? FindPrerequisiteSfxExe()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Prerequisites", "rustdesk-1.4.9-x86_64.exe");
            if (File.Exists(path)) return path;

            string alt = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Prerequisites\rustdesk-1.4.9-x86_64.exe");
            if (File.Exists(alt)) return Path.GetFullPath(alt);

            return null;
        }

        private async Task InitializeSessionAsync()
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                pnlContent.Visibility = Visibility.Collapsed;

                string? sfxExe = FindPrerequisiteSfxExe();
                string? exe = FindRustDeskExe();

                if (exe == null && sfxExe == null)
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                    pnlDownload.Visibility = Visibility.Visible;
                    txtDownloadTitle.Text = Strings.contact_rustdesk;

                    _downloadCts = new CancellationTokenSource();
                    var downloadProgress = new Progress<DownloadProgressReport>(report =>
                    {
                        prgDownload.Value = report.ProgressPercentage;
                        txtDownloadStatus.Text = report.FormattedProgress;
                        txtDownloadSpeed.Text = report.SpeedBytesPerSec > 0 ? $"{report.SpeedBytesPerSec / 1048576.0:F1} MB/s" : "";
                    });

                    var (success, downloadedPath, error) = await DependencyDownloadService.DownloadRustDeskAsync(downloadProgress, _downloadCts.Token);
                    pnlDownload.Visibility = Visibility.Collapsed;

                    if (!success || !File.Exists(downloadedPath))
                    {
                        MessageBox.Show(error ?? Strings.contact_rustdesk_missing, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                        Close();
                        return;
                    }

                    sfxExe = FindPrerequisiteSfxExe();
                    exe = FindRustDeskExe();
                    pnlLoading.Visibility = Visibility.Visible;
                }

                // 1. Ensure RustDesk is running in the background (hidden)
                var existing = Process.GetProcessesByName("rustdesk");
                if (existing.Length == 0)
                {
                    try
                    {
                        string launchExe = sfxExe ?? exe!;
                        Process.Start(new ProcessStartInfo(launchExe)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = Path.GetDirectoryName(launchExe),
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                    }
                    catch { }
                }

                // 2. Poll for the 9-digit Support ID via --get-id
                string? id = await Task.Run(async () =>
                {
                    for (int attempt = 0; attempt < 15; attempt++)
                    {
                        try
                        {
                            string localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustdesk", "rustdesk.exe");
                            string queryExe = File.Exists(localAppData) ? localAppData : (exe ?? sfxExe!);

                            var psi = new ProcessStartInfo(queryExe, "--get-id")
                            {
                                RedirectStandardOutput = true,
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WorkingDirectory = Path.GetDirectoryName(queryExe)
                            };

                            using var proc = Process.Start(psi);
                            if (proc != null)
                            {
                                string stdout = proc.StandardOutput.ReadToEnd();
                                proc.WaitForExit(3000);

                                var match = Regex.Match(stdout, @"\b(\d{9,10})\b");
                                if (match.Success) return match.Value;
                            }
                        }
                        catch { }

                        await Task.Delay(300);
                    }
                    return null;
                });

                if (!string.IsNullOrEmpty(id))
                {
                    _rawId = id;
                    if (id.Length == 9)
                        txtSupportId.Text = $"{id.Substring(0, 3)} {id.Substring(3, 3)} {id.Substring(6, 3)}";
                    else
                        txtSupportId.Text = id;

                    pnlLoading.Visibility = Visibility.Collapsed;
                    pnlContent.Visibility = Visibility.Visible;
                }
                else
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                    pnlContent.Visibility = Visibility.Visible;
                    txtSupportId.Text = Strings.login_connected;
                }
            }
            catch (Exception ex)
            {
                pnlLoading.Visibility = Visibility.Collapsed;
                MessageBox.Show(string.Format(Strings.contact_rustdesk_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string textToCopy = !string.IsNullOrEmpty(_rawId) ? _rawId : txtSupportId.Text;
                Clipboard.SetText(textToCopy);

                lblCopy.Text = Strings.settings_copied;
                iconCopy.Kind = PackIconFontAwesomeKind.CheckSolid;

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (s, args) =>
                {
                    timer.Stop();
                    lblCopy.Text = Strings.login_copy;
                    iconCopy.Kind = PackIconFontAwesomeKind.CopyRegular;
                };
                timer.Start();
            }
            catch { }
        }

        private void BtnWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string waNumber = new string(DeveloperInfo.DevWhatsApp.Where(char.IsDigit).ToArray());
                string idText = !string.IsNullOrEmpty(_rawId) ? _rawId : txtSupportId.Text;
                string message = $"{Strings.settings_whatsapp_help_msg} [ID: {idText}]";

                string url = $"https://wa.me/{waNumber}?text={Uri.EscapeDataString(message)}";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
            _suppressCts?.Cancel();
            _suppressCts?.Dispose();
        }
    }
}
