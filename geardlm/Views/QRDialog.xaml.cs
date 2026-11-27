using Nexus.Resources;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class QRDialog : Window
    {
        private bool _isContactMode;
        private bool _isCloudMode;
        private string _currentQrUrl = "";
        private DispatcherTimer? _countdownTimer;
        private CancellationTokenSource? _downloadCts;

        public QRDialog()
        {
            InitializeComponent();
            Loaded += QRDialog_Loaded;
            Closed += QRDialog_Closed;
            ShowMobileUI();
        }

        private void QRDialog_Closed(object? sender, EventArgs e)
        {
            _countdownTimer?.Stop();
            _downloadCts?.Cancel();
            TailscaleBridgeService.StateChanged -= OnTailscaleStateChanged;
        }

        public void LoadContact(string title, string accountName, string url)
        {
            _isContactMode = true;
            lblHeaderTitle.Text = title;
            lblHeaderSubtitle.Text = string.Format(Strings.contact_qr_scan_format, title);
            txtAccountName.Text = accountName;
            ShowContactUI();
            GenerateQR(url);
        }

        private void ShowMobileUI()
        {
            pnlModeSelector.Visibility = Visibility.Visible;
            pnlStatus.Visibility = Visibility.Visible;
            pnlContactInfo.Visibility = Visibility.Collapsed;
            lblFooterDesc.Visibility = Visibility.Collapsed;
            btnRefresh.Visibility = Visibility.Visible;
            iconHeader.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.QrcodeSolid;

            // Default active preference in unified QR: LAN if user didn't switch to Cloud setup
            _isCloudMode = false;
            UpdateModeButtonsUI();
        }

        private void ShowContactUI()
        {
            pnlModeSelector.Visibility = Visibility.Collapsed;
            pnlStatus.Visibility = Visibility.Collapsed;
            pnlContactInfo.Visibility = Visibility.Visible;
            lblFooterDesc.Visibility = Visibility.Visible;
            btnRefresh.Visibility = Visibility.Collapsed;
        }

        private async void QRDialog_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isContactMode) return;

            TailscaleBridgeService.StateChanged += OnTailscaleStateChanged;

            DatabaseService.EnsureMobileDevicesTable();

            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdownTimer.Tick += CountdownTimer_Tick;

            await Dispatcher.BeginInvoke(new Action(async () =>
            {
                await RefreshCurrentModeUIAsync();
            }), DispatcherPriority.Background);
        }

        private void OnTailscaleStateChanged()
        {
            Dispatcher.Invoke(() =>
            {
                if (_isCloudMode)
                {
                    _ = RefreshCurrentModeUIAsync();
                }
            });
        }

        private async void BtnModeLocal_Click(object sender, RoutedEventArgs e)
        {
            if (!_isCloudMode) return;
            _isCloudMode = false;
            UpdateModeButtonsUI();
            await RefreshCurrentModeUIAsync();
        }

        private async void BtnModeCloud_Click(object sender, RoutedEventArgs e)
        {
            if (_isCloudMode) return;
            _isCloudMode = true;
            UpdateModeButtonsUI();
            await RefreshCurrentModeUIAsync();
        }

        private void UpdateModeButtonsUI()
        {
            if (_isCloudMode)
            {
                btnModeCloud.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
                btnModeCloud.Foreground = System.Windows.Media.Brushes.White;
                btnModeLocal.Background = System.Windows.Media.Brushes.Transparent;
                btnModeLocal.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
            }
            else
            {
                btnModeLocal.Background = System.Windows.Media.Brushes.White;
                btnModeLocal.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
                btnModeCloud.Background = System.Windows.Media.Brushes.Transparent;
                btnModeCloud.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
            }
        }

        private async Task RefreshCurrentModeUIAsync()
        {
            var (lanEndpoint, cloudEndpoint, _, _) = QrCodeService.GetUnifiedConnectionInfo();
            if (txtUnifiedLanUrl != null) txtUnifiedLanUrl.Text = lanEndpoint;
            if (txtPermanentDomain != null) txtPermanentDomain.Text = !string.IsNullOrEmpty(cloudEndpoint) ? cloudEndpoint : "—";

            if (!_isCloudMode)
            {
                // Unified 1-QR view (LAN + Cloud endpoints embedded together; LAN default)
                pnlInstallEngine.Visibility = Visibility.Collapsed;
                pnlActivation.Visibility = Visibility.Collapsed;
                pnlQrActive.Visibility = Visibility.Visible;
                pnlPermanentUrl.Visibility = Visibility.Visible;
                btnPingCheck.Visibility = TailscaleBridgeService.IsActivated ? Visibility.Visible : Visibility.Collapsed;
                pnlFunnelPending.Visibility = Visibility.Collapsed;

                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(240, 253, 244));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(187, 247, 208));
                txtStatus.Text = !string.IsNullOrEmpty(cloudEndpoint)
                    ? $"{Strings.qr_status_local_ready} + Cloud (1 QR)"
                    : Strings.qr_status_local_ready;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
                txtStatusIcon.Text = "✓";

                await GenerateUnifiedQrAsync("LAN");
                RefreshPairedDevicesList();
                return;
            }

            // Cloud preference / Tailscale setup check
            if (!TailscaleBridgeService.IsInstalled && string.IsNullOrEmpty(cloudEndpoint))
            {
                // State 1: Neither Tailscale nor Cloud Gateway available -> prompt engine install
                pnlInstallEngine.Visibility = Visibility.Visible;
                pnlActivation.Visibility = Visibility.Collapsed;
                pnlQrActive.Visibility = Visibility.Collapsed;
                pnlPermanentUrl.Visibility = Visibility.Collapsed;
                btnPingCheck.Visibility = Visibility.Collapsed;
                pnlFunnelPending.Visibility = Visibility.Collapsed;

                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 242, 242));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 202, 202));
                txtStatus.Text = Strings.qr_status_not_installed;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 38, 38));
                txtStatusIcon.Text = "✕";
                return;
            }

            if (TailscaleBridgeService.IsInstalled && !TailscaleBridgeService.IsActivated && string.IsNullOrEmpty(cloudEndpoint))
            {
                // State 2: Installed but not activated
                pnlInstallEngine.Visibility = Visibility.Collapsed;
                pnlActivation.Visibility = Visibility.Visible;
                pnlQrActive.Visibility = Visibility.Collapsed;
                pnlPermanentUrl.Visibility = Visibility.Collapsed;
                btnPingCheck.Visibility = Visibility.Collapsed;
                pnlFunnelPending.Visibility = Visibility.Collapsed;

                txtActivationShopId.Text = !string.IsNullOrEmpty(TailscaleBridgeService.ShopId)
                    ? TailscaleBridgeService.ShopId
                    : "nexus-shop-" + Environment.MachineName.ToLowerInvariant();

                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 243, 199));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(253, 230, 138));
                txtStatus.Text = Strings.qr_status_awaiting_activation;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                txtStatusIcon.Text = "⚠️";
                return;
            }

            // State 3: Unified QR Active (with Cloud preferred)
            pnlInstallEngine.Visibility = Visibility.Collapsed;
            pnlActivation.Visibility = Visibility.Collapsed;
            pnlQrActive.Visibility = Visibility.Visible;
            pnlPermanentUrl.Visibility = Visibility.Visible;
            btnPingCheck.Visibility = TailscaleBridgeService.IsActivated ? Visibility.Visible : Visibility.Collapsed;

            if (TailscaleBridgeService.IsActivated)
            {
                if (string.IsNullOrEmpty(TailscaleBridgeService.PublicUrl))
                    await TailscaleBridgeService.EnsurePublicUrlAsync();
                await TailscaleBridgeService.CheckAndUpdateFunnelStatusAsync();
                (_, cloudEndpoint, _, _) = QrCodeService.GetUnifiedConnectionInfo();
                if (txtPermanentDomain != null) txtPermanentDomain.Text = !string.IsNullOrEmpty(cloudEndpoint) ? cloudEndpoint : "—";
            }

            if (TailscaleBridgeService.IsFunnelActive || !string.IsNullOrEmpty(cloudEndpoint))
            {
                pnlFunnelPending.Visibility = Visibility.Collapsed;
                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 246, 255));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(191, 219, 254));
                txtStatus.Text = $"{Strings.qr_status_cloud_active} + LAN (1 QR)";
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
                txtStatusIcon.Text = "✓";
            }
            else
            {
                pnlFunnelPending.Visibility = Visibility.Visible;
                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 243, 199));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(253, 230, 138));
                txtStatus.Text = Strings.qr_status_funnel_pending;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                txtStatusIcon.Text = "⚠️";
            }

            await GenerateUnifiedQrAsync("Cloud");
            RefreshPairedDevicesList();
        }

        private async Task GenerateUnifiedQrAsync(string preferredMode)
        {
            _countdownTimer?.Stop();
            pnlCountdown.Visibility = Visibility.Collapsed;

            ShowLoading();
            try
            {
                var pngBytes = await Task.Run(() =>
                {
                    _currentQrUrl = QrCodeService.GenerateUnifiedQrPayload(preferredMode);
                    return QrCodeService.GenerateQrCodePng(_currentQrUrl, 16);
                });

                if (pngBytes != null)
                {
                    SetQrImage(pngBytes);
                    ShowQRCode();
                }
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void CountdownTimer_Tick(object? sender, EventArgs e)
        {
            int remaining = OneTimePairingService.RemainingSeconds;
            if (remaining <= 0)
            {
                _countdownTimer?.Stop();
                lblCountdown.Text = Strings.qr_expired_hint;
                pnlCountdown.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 226, 226));
            }
            else
            {
                UpdateCountdownDisplay();
            }
        }

        private void UpdateCountdownDisplay()
        {
            int secs = OneTimePairingService.RemainingSeconds;
            int m = secs / 60;
            int s = secs % 60;
            lblCountdown.Text = string.Format(Strings.qr_valid_countdown_format, $"{m:D2}:{s:D2}");
        }

        private void SetQrImage(byte[] pngBytes)
        {
            var bitmapImage = new BitmapImage();
            bitmapImage.BeginInit();
            using (var ms = new MemoryStream(pngBytes))
            {
                bitmapImage.StreamSource = ms;
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                bitmapImage.EndInit();
            }
            bitmapImage.Freeze();
            imgQRCode.Source = bitmapImage;
        }

        private void RefreshPairedDevicesList()
        {
            try
            {
                var devices = DatabaseService.GetMobileDevicesList();
                lstPairedDevices.ItemsSource = devices;
                lblNoDevices.Visibility = (devices == null || devices.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private async void BtnDownloadInstallEngine_Click(object sender, RoutedEventArgs e)
        {
            btnDownloadInstallEngine.IsEnabled = false;
            pnlDownloadProgress.Visibility = Visibility.Visible;
            _downloadCts = new CancellationTokenSource();

            var progress = new Progress<(double Percent, long DownloadedBytes, long TotalBytes)>(p =>
            {
                progressDownload.Value = p.Percent;
                lblDownloadPercent.Text = $"{p.Percent}%";
                lblDownloadBytes.Text = $"{p.DownloadedBytes / (1024.0 * 1024.0):F1} MB / {p.TotalBytes / (1024.0 * 1024.0):F1} MB";
            });

            try
            {
                lblDownloadStatus.Text = "جاري تنزيل المحرك السحابي...";
                var (success, msg, msiPath) = await TailscaleBridgeService.DownloadInstallerAsync(null, progress, _downloadCts.Token);

                if (!success || string.IsNullOrEmpty(msiPath))
                {
                    MessageBox.Show(msg, "فشل التنزيل", MessageBoxButton.OK, MessageBoxImage.Warning);
                    btnDownloadInstallEngine.IsEnabled = true;
                    return;
                }

                lblDownloadStatus.Text = "جاري تثبيت المحرك بصمت (يرجى قبول إذن المسؤول إن ظهر)...";
                progressDownload.IsIndeterminate = true;

                var (installOk, installMsg) = await TailscaleBridgeService.InstallAsync(msiPath);
                progressDownload.IsIndeterminate = false;

                if (installOk)
                {
                    MessageBox.Show(installMsg, "نجاح التثبيت", MessageBoxButton.OK, MessageBoxImage.Information);
                    await RefreshCurrentModeUIAsync();
                }
                else
                {
                    MessageBox.Show(installMsg, "فشل التثبيت", MessageBoxButton.OK, MessageBoxImage.Error);
                    btnDownloadInstallEngine.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("خطأ أثناء العملية: " + ex.Message, "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                btnDownloadInstallEngine.IsEnabled = true;
            }
            finally
            {
                pnlDownloadProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnActivateCloud_Click(object sender, RoutedEventArgs e)
        {
            string key = txtActivationKey.Text.Trim();
            string shopId = txtActivationShopId.Text.Trim();

            if (string.IsNullOrWhiteSpace(key))
            {
                MessageBox.Show("يرجى إدخال مفتاح التفعيل السحابي (Auth Key).", "مفتاح مفقود", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            btnActivateCloud.IsEnabled = false;
            try
            {
                txtStatus.Text = "جاري تفعيل السحاب والربط بالخادم...";
                var (actOk, actMsg) = await TailscaleBridgeService.ActivateAsync(key, shopId);
                if (!actOk)
                {
                    MessageBox.Show(actMsg, "فشل التفعيل", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                txtStatus.Text = "جاري تفعيل الرابط السحابي الدائم (Funnel)...";
                var (funnelOk, funnelMsg, url) = await TailscaleBridgeService.EnableFunnelAsync(ApiHostService.ActivePort);
                if (!funnelOk)
                {
                    MessageBox.Show(funnelMsg, "تنبيه الفانل", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show("تم تفعيل الاتصال السحابي الدائم بنجاح!\nالرابط الدائم: " + url, "تم التفعيل بنجاح", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                await RefreshCurrentModeUIAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("خطأ غير متوقع: " + ex.Message, "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnActivateCloud.IsEnabled = true;
            }
        }

        private async void BtnPingCheck_Click(object sender, RoutedEventArgs e)
        {
            btnPingCheck.IsEnabled = false;
            btnPingCheck.Content = "...";
            try
            {
                if (!TailscaleBridgeService.IsFunnelActive)
                {
                    await TailscaleBridgeService.EnableFunnelAsync(ApiHostService.ActivePort);
                }

                var (reachable, msg) = await TailscaleBridgeService.VerifyHealthAsync();
                MessageBox.Show(msg, Strings.qr_btn_ping_check, MessageBoxButton.OK, reachable ? MessageBoxImage.Information : MessageBoxImage.Warning);
                await RefreshCurrentModeUIAsync();
            }
            finally
            {
                btnPingCheck.IsEnabled = true;
                btnPingCheck.Content = Strings.qr_btn_ping_check;
            }
        }

        private void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            RefreshPairedDevicesList();
        }

        private void BtnEnableFunnelInBrowser_Click(object sender, RoutedEventArgs e)
        {
            string url = !string.IsNullOrEmpty(TailscaleBridgeService.FunnelEnableUrl)
                ? TailscaleBridgeService.FunnelEnableUrl
                : "https://login.tailscale.com/f/funnel";

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnRevokeDevice_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string devId && !string.IsNullOrEmpty(devId))
            {
                var res = MessageBox.Show(string.Format(Strings.qr_revoke_confirm, devId), Strings.qr_revoke_confirm_title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res == MessageBoxResult.Yes)
                {
                    bool ok = DatabaseService.SetMobileDeviceAuthorization(devId, false);
                    if (ok)
                    {
                        MessageBox.Show(Strings.qr_revoke_success, Strings.qr_revoke_confirm_title, MessageBoxButton.OK, MessageBoxImage.Information);
                        RefreshPairedDevicesList();
                    }
                    else
                    {
                        MessageBox.Show(Strings.error_generic, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
        }

        private void GenerateQR(string url)
        {
            _ = GenerateQRAsync(url);
        }

        private async Task GenerateQRAsync(string url)
        {
            try
            {
                var pngBytes = await Task.Run(() => QrCodeService.GenerateQrCodePng(url, 10));
                if (pngBytes == null) return;

                SetQrImage(pngBytes);
                pnlLoading.Visibility = Visibility.Collapsed;
                borderQR.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                pnlLoading.Visibility = Visibility.Visible;
                txtStatus.Text = string.Format(Strings.contact_qr_error, ex.Message);
            }
        }

        private void ShowLoading()
        {
            pnlLoading.Visibility = Visibility.Visible;
            borderQR.Visibility = Visibility.Collapsed;
            txtStatus.Text = Strings.qrcode_generating;
            txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
            txtStatusIcon.Text = "⏳";
        }

        private void ShowQRCode()
        {
            pnlLoading.Visibility = Visibility.Collapsed;
            borderQR.Visibility = Visibility.Visible;

            if (!_isCloudMode)
            {
                txtStatus.Text = Strings.qr_status_local_ready;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
                txtStatusIcon.Text = "✓";
            }
            else if (TailscaleBridgeService.IsFunnelActive)
            {
                txtStatus.Text = Strings.qr_status_cloud_active;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
                txtStatusIcon.Text = "✓";
            }
            else
            {
                txtStatus.Text = Strings.qr_status_funnel_pending;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                txtStatusIcon.Text = "⚠️";
            }
        }

        private void ShowError(string msg)
        {
            pnlLoading.Visibility = Visibility.Visible;
            borderQR.Visibility = Visibility.Collapsed;
            txtStatus.Text = msg;
            txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
            txtStatusIcon.Text = "✕";
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await RefreshCurrentModeUIAsync();
        }

        private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            string payloadToCopy = !string.IsNullOrWhiteSpace(_currentQrUrl)
                ? _currentQrUrl
                : QrCodeService.GenerateUnifiedQrPayload(_isCloudMode ? "Cloud" : "LAN");
            if (string.IsNullOrWhiteSpace(payloadToCopy)) return;
            try
            {
                Clipboard.SetText(payloadToCopy);
                MessageBox.Show(string.Format(Strings.qr_copy_url_success, payloadToCopy), Strings.qr_copy_url, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            DragMove();
        }
    }
}
