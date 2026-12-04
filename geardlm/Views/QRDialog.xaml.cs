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
        private bool _isClosed;
        private bool _isRefreshing;
        private bool _pendingRefresh;
        private string _currentQrUrl = "";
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
            _isClosed = true;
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
            pnlStatus.Visibility = Visibility.Visible;
            pnlQrActive.Visibility = Visibility.Visible;
            pnlPermanentUrl.Visibility = Visibility.Visible;
            pnlCloudManagement.Visibility = Visibility.Visible;
            pnlDevicesSection.Visibility = Visibility.Visible;
            pnlContactInfo.Visibility = Visibility.Collapsed;
            lblFooterDesc.Visibility = Visibility.Collapsed;
            btnRefresh.Visibility = Visibility.Visible;
            btnCopyUrl.Visibility = Visibility.Visible;
            iconHeader.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.QrcodeSolid;
        }

        private void ShowContactUI()
        {
            pnlStatus.Visibility = Visibility.Collapsed;
            pnlFunnelPending.Visibility = Visibility.Collapsed;
            pnlPermanentUrl.Visibility = Visibility.Collapsed;
            pnlCloudManagement.Visibility = Visibility.Collapsed;
            pnlDevicesSection.Visibility = Visibility.Collapsed;
            pnlContactInfo.Visibility = Visibility.Visible;
            lblFooterDesc.Visibility = Visibility.Visible;
            btnRefresh.Visibility = Visibility.Collapsed;
            btnCopyUrl.Visibility = Visibility.Collapsed;
        }

        private async void QRDialog_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isContactMode) return;

            TailscaleBridgeService.StateChanged -= OnTailscaleStateChanged;
            TailscaleBridgeService.StateChanged += OnTailscaleStateChanged;
            _ = Task.Run(() => DatabaseService.EnsureMobileDevicesTable());

            await Dispatcher.BeginInvoke(new Action(async () =>
            {
                await RefreshUnifiedQrUIAsync();
            }), DispatcherPriority.Background);
        }

        private void OnTailscaleStateChanged()
        {
            if (_isContactMode || _isClosed) return;
            if (_isRefreshing)
            {
                _pendingRefresh = true;
                return;
            }
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshUnifiedQrUIAsync()), DispatcherPriority.Background);
        }

        private async Task RefreshUnifiedQrUIAsync()
        {
            if (_isContactMode || _isClosed) return;
            if (_isRefreshing)
            {
                _pendingRefresh = true;
                return;
            }

            _isRefreshing = true;
            try
            {
                do
                {
                    _pendingRefresh = false;

                    // Render immediate QR first so dialog opens without waiting for CLI processes.
                    await GenerateUnifiedQrAsync();

                    if (TailscaleBridgeService.IsActivated)
                    {
                        await TailscaleBridgeService.EnsurePublicUrlAsync();
                        await TailscaleBridgeService.CheckAndUpdateFunnelStatusAsync(ApiHostService.ActivePort);
                    }

                    if (_isClosed) return;

                    var (lanEndpoint, cloudEndpoint, _, _) = QrCodeService.GetUnifiedConnectionInfo();
                    if (txtUnifiedLanUrl != null) txtUnifiedLanUrl.Text = lanEndpoint;
                    if (txtPermanentDomain != null) txtPermanentDomain.Text = !string.IsNullOrEmpty(cloudEndpoint) ? cloudEndpoint : "—";

                    string suggestedSlug = TailscaleBridgeService.GetSuggestedShopId();
                    string currentSlug = !string.IsNullOrEmpty(TailscaleBridgeService.ShopId)
                        ? TailscaleBridgeService.ShopId
                        : suggestedSlug;

                    pnlQrActive.Visibility = Visibility.Visible;
                    pnlPermanentUrl.Visibility = Visibility.Visible;

                    if (!TailscaleBridgeService.IsInstalled)
                    {
                        pnlInstallEngine.Visibility = Visibility.Visible;
                        pnlActivation.Visibility = Visibility.Collapsed;
                        pnlShopRename.Visibility = Visibility.Collapsed;
                        pnlFunnelPending.Visibility = Visibility.Collapsed;
                        btnPingCheck.Visibility = Visibility.Collapsed;
                    }
                    else if (!TailscaleBridgeService.IsActivated)
                    {
                        pnlInstallEngine.Visibility = Visibility.Collapsed;
                        pnlActivation.Visibility = Visibility.Visible;
                        pnlShopRename.Visibility = Visibility.Collapsed;
                        pnlFunnelPending.Visibility = Visibility.Collapsed;
                        btnPingCheck.Visibility = Visibility.Collapsed;

                        if (string.IsNullOrWhiteSpace(txtActivationShopId.Text))
                            txtActivationShopId.Text = currentSlug;
                        txtActivationShopHint.Text = string.Format(Strings.qr_rename_shop_hint, suggestedSlug);
                    }
                    else
                    {
                        pnlInstallEngine.Visibility = Visibility.Collapsed;
                        pnlActivation.Visibility = Visibility.Collapsed;
                        pnlShopRename.Visibility = Visibility.Visible;
                        btnPingCheck.Visibility = Visibility.Visible;

                        if (!txtCloudShopName.IsKeyboardFocusWithin)
                            txtCloudShopName.Text = currentSlug;
                        txtRenameShopHint.Text = string.Format(Strings.qr_rename_shop_hint, suggestedSlug);

                        pnlFunnelPending.Visibility = (!TailscaleBridgeService.IsFunnelActive && string.IsNullOrEmpty(cloudEndpoint))
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                    }

                    string statusMsg;
                    System.Windows.Media.Color bgColor, borderColor, fgColor;
                    string iconText;

                    if (!string.IsNullOrEmpty(cloudEndpoint) && (TailscaleBridgeService.IsFunnelActive || !TailscaleBridgeService.IsActivated))
                    {
                        statusMsg = Strings.qr_status_unified_ready;
                        bgColor = System.Windows.Media.Color.FromRgb(239, 246, 255);
                        borderColor = System.Windows.Media.Color.FromRgb(191, 219, 254);
                        fgColor = System.Windows.Media.Color.FromRgb(37, 99, 235);
                        iconText = "✓";
                    }
                    else if (TailscaleBridgeService.IsActivated && !TailscaleBridgeService.IsFunnelActive)
                    {
                        statusMsg = Strings.qr_status_funnel_pending;
                        bgColor = System.Windows.Media.Color.FromRgb(254, 243, 199);
                        borderColor = System.Windows.Media.Color.FromRgb(253, 230, 138);
                        fgColor = System.Windows.Media.Color.FromRgb(217, 119, 6);
                        iconText = "⚠️";
                    }
                    else
                    {
                        statusMsg = Strings.qr_status_unified_local_only;
                        bgColor = System.Windows.Media.Color.FromRgb(240, 253, 244);
                        borderColor = System.Windows.Media.Color.FromRgb(187, 247, 208);
                        fgColor = System.Windows.Media.Color.FromRgb(22, 163, 74);
                        iconText = "✓";
                    }

                    await GenerateUnifiedQrAsync();

                    pnlStatus.Background = new System.Windows.Media.SolidColorBrush(bgColor);
                    pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(borderColor);
                    txtStatus.Text = statusMsg;
                    txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(fgColor);
                    txtStatusIcon.Text = iconText;
                    txtStatusIcon.Foreground = new System.Windows.Media.SolidColorBrush(fgColor);

                    await RefreshPairedDevicesListAsync();
                    // Re-loop at most while external URL changed during run; TailscaleBridgeService won't fire when unchanged.
                }
                while (_pendingRefresh && !_isClosed);
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        private async Task GenerateUnifiedQrAsync()
        {
            string nextPayload = await Task.Run(() => QrCodeService.GenerateUnifiedQrPayload("LAN"));
            if (imgQRCode.Source != null &&
                string.Equals(_currentQrUrl, nextPayload, StringComparison.Ordinal) &&
                borderQR.Visibility == Visibility.Visible)
            {
                pnlLoading.Visibility = Visibility.Collapsed;
                return;
            }

            if (imgQRCode.Source == null)
                ShowLoading();

            try
            {
                var pngBytes = await Task.Run(() => QrCodeService.GenerateQrCodePng(nextPayload, 16));
                if (pngBytes != null && !_isClosed)
                {
                    _currentQrUrl = nextPayload;
                    SetQrImage(pngBytes);
                    pnlLoading.Visibility = Visibility.Collapsed;
                    borderQR.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                if (imgQRCode.Source == null)
                    ShowError(ex.Message);
            }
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

        private async Task RefreshPairedDevicesListAsync()
        {
            try
            {
                var devices = await Task.Run(() => DatabaseService.GetMobileDevicesList());
                if (_isClosed) return;
                lstPairedDevices.ItemsSource = devices;
                lblNoDevices.Visibility = (devices == null || devices.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private void RefreshPairedDevicesList() => _ = RefreshPairedDevicesListAsync();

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
                    await RefreshUnifiedQrUIAsync();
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

                await RefreshUnifiedQrUIAsync();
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

        private async void BtnRenameShop_Click(object sender, RoutedEventArgs e)
        {
            string requestedName = txtCloudShopName.Text.Trim();
            btnRenameShop.IsEnabled = false;
            try
            {
                txtStatus.Text = Strings.qr_activating;
                var (ok, msg, _) = await TailscaleBridgeService.RenameShopAsync(requestedName, ApiHostService.ActivePort);
                MessageBox.Show(msg, Strings.qr_rename_shop_title, MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                await RefreshUnifiedQrUIAsync();
            }
            finally
            {
                btnRenameShop.IsEnabled = true;
            }
        }

        private async void BtnResetCloud_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(Strings.qr_cloud_disconnect_confirm, Strings.qr_cloud_disconnect_btn, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            btnResetCloud.IsEnabled = false;
            try
            {
                await TailscaleBridgeService.LogoutAsync();
                await RefreshUnifiedQrUIAsync();
            }
            finally
            {
                btnResetCloud.IsEnabled = true;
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
                await RefreshUnifiedQrUIAsync();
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
            await RefreshUnifiedQrUIAsync();
        }

        private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            string payloadToCopy = !string.IsNullOrWhiteSpace(_currentQrUrl)
                ? _currentQrUrl
                : QrCodeService.GenerateUnifiedQrPayload("LAN");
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
