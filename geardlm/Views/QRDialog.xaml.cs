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

        public QRDialog()
        {
            InitializeComponent();
            Loaded += QRDialog_Loaded;
            ShowMobileUI();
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
            pnlContactInfo.Visibility = Visibility.Collapsed;
            lblFooterDesc.Visibility = Visibility.Collapsed;
            btnRefresh.Visibility = Visibility.Visible;
            iconHeader.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.QrcodeSolid;
        }

        private void ShowContactUI()
        {
            pnlStatus.Visibility = Visibility.Collapsed;
            pnlContactInfo.Visibility = Visibility.Visible;
            lblFooterDesc.Visibility = Visibility.Visible;
            btnRefresh.Visibility = Visibility.Collapsed;
        }

        private async void QRDialog_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isContactMode) return;
            _ = Dispatcher.BeginInvoke(new Action(async () =>
            {
                await GenerateNewQRCodeAsync();
            }), DispatcherPriority.Background);
        }

        private async Task GenerateNewQRCodeAsync()
        {
            try
            {
                ShowLoading();

                var pngBytes = await Task.Run(() =>
                {
                    var qrUrl = QrCodeService.GenerateSecureQrUrl();
                    return QrCodeService.GenerateQrCodePng(qrUrl, 20);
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