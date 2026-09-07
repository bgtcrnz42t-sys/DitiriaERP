using Nexus.Resources;
using Nexus.Services;
using System.Windows;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class ActivationWindow : Window
    {
        public ActivationWindow(bool isExpired = true)
        {
            InitializeComponent();
            txtHWID.Text = LicenseService.HWID;
            if (!isExpired)
            {
                txtMessage.Text = Strings.activation_desc;
                txtMessage.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            }
            else
            {
                txtMessage.Text = Strings.activation_trial_expired;
                txtMessage.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(LicenseService.HWID);
            MessageBox.Show(Strings.activation_code_copied, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void BtnActivate_Click(object sender, RoutedEventArgs e)
        {
            string key = txtKey.Text.Trim();
            if (string.IsNullOrEmpty(key))
            {
                ShowStatus(Strings.login_enter_key, true);
                return;
            }

            btnActivate.IsEnabled = false;
            btnActivate.Content = Strings.login_activating;
            lblStatus.Visibility = Visibility.Collapsed;

            bool ok = await System.Threading.Tasks.Task.Run(() => LicenseService.Activate(key));

            if (ok)
            {
                // This window is only reached from Settings, so the user is
                // already signed in — their site account exists and this device
                // is already bound to it. No registration/linking is needed: just
                // record the Pro license on the site, warning about internet only
                // when that send actually fails.
                bool sent = await Services.LicenseClient.ReportPurchaseAsync();
                if (!sent)
                {
                    MessageBox.Show(Strings.login_purchase_offline, Strings.app_name,
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }

                ShowStatus(Strings.login_activation_success, false);

                await System.Threading.Tasks.Task.Delay(300);
                this.DialogResult = true;
                this.Close();
            }
            else
            {
                ShowStatus(Strings.activation_invalid_key, true);
                btnActivate.IsEnabled = true;
                btnActivate.Content = Strings.login_activate;
            }
        }

        private void ShowStatus(string text, bool isError)
        {
            lblStatus.Text = text;
            lblStatus.Foreground = isError
                ? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44))
                : new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            lblStatus.Visibility = Visibility.Visible;
        }

        private void BtnExit_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}
