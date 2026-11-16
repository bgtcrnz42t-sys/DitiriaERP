using Nexus.Resources;
using System;
using System.IO;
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

        public QRDialog()
        {
            InitializeComponent();
            Loaded += QRDialog_Loaded;
            Closed += QRDialog_Closed;
            ShowMobileUI();
        }

        private void QRDialog_Closed(object? sender, EventArgs e)
        {
            CloudTunnelService.StateChanged -= OnCloudStateChanged;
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

            _isCloudMode = CloudTunnelService.IsEnabled;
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
            CloudTunnelService.StateChanged += OnCloudStateChanged;
            _ = Dispatcher.BeginInvoke(new Action(async () =>
            {
                await GenerateNewQRCodeAsync();
            }), DispatcherPriority.Background);
        }

        private void OnCloudStateChanged(bool isConnected)
        {
            Dispatcher.Invoke(() =>
            {
                if (_isCloudMode)
                {
                    UpdateStatusBadge();
                }
            });
        }

        private async void BtnModeLocal_Click(object sender, RoutedEventArgs e)
        {
            if (!_isCloudMode) return;
            _isCloudMode = false;
            UpdateModeButtonsUI();
            await GenerateNewQRCodeAsync();
        }

        private async void BtnModeCloud_Click(object sender, RoutedEventArgs e)
        {
            if (_isCloudMode) return;
            _isCloudMode = true;
            if (!CloudTunnelService.IsEnabled)
            {
                CloudTunnelService.SetEnabled(true);
            }
            UpdateModeButtonsUI();
            await GenerateNewQRCodeAsync();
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
            UpdateStatusBadge();
        }

        private void UpdateStatusBadge()
        {
            if (!_isCloudMode)
            {
                pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(240, 253, 244));
                pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(187, 247, 208));
                txtStatus.Text = Strings.qrcode_ready;
                txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
                txtStatusIcon.Text = "\u2713";
            }
            else
            {
                if (CloudTunnelService.IsConnected)
                {
                    pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 246, 255));
                    pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(191, 219, 254));
                    txtStatus.Text = Strings.qr_cloud_connected;
                    txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
                    txtStatusIcon.Text = "\u2713";
                }
                else
                {
                    pnlStatus.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 247, 237));
                    pnlStatus.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 215, 170));
                    txtStatus.Text = Strings.qr_cloud_connecting;
                    txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 88, 12));
                    txtStatusIcon.Text = "\u23F3";
                }
            }
        }

        private async Task GenerateNewQRCodeAsync()
        {
            try
            {
                ShowLoading();

                var pngBytes = await Task.Run(() =>
                {
                    _currentQrUrl = QrCodeService.GenerateSecureQrUrl(cloudMode: _isCloudMode);
                    return QrCodeService.GenerateQrCodePng(_currentQrUrl, 20);
                });

                if (pngBytes == null) return;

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

                ShowQRCode();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.contact_qr_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                ShowError();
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

                var bitmapImage = new BitmapImage();
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                using (var ms = new MemoryStream(pngBytes))
                {
                    bitmapImage.StreamSource = ms;
                    bitmapImage.EndInit();
                }
                bitmapImage.Freeze();

                imgQRCode.Source = bitmapImage;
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
            txtStatusIcon.Text = "\u23F3";
        }

        private void ShowQRCode()
        {
            pnlLoading.Visibility = Visibility.Collapsed;
            borderQR.Visibility = Visibility.Visible;
            txtStatus.Text = Strings.qrcode_ready;
            txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            txtStatusIcon.Text = "\u2713";
        }

        private void ShowError()
        {
            pnlLoading.Visibility = Visibility.Visible;
            borderQR.Visibility = Visibility.Collapsed;
            txtStatus.Text = Strings.qrcode_error;
            txtStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
            txtStatusIcon.Text = "\u2717";
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await GenerateNewQRCodeAsync();
        }

        private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentQrUrl)) return;
            try
            {
                Clipboard.SetText(_currentQrUrl);
                MessageBox.Show(string.Format(Strings.qr_copy_url_success, _currentQrUrl), Strings.qr_copy_url, MessageBoxButton.OK, MessageBoxImage.Information);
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