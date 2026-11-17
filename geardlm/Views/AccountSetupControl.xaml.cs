using Nexus.Resources;
using Nexus.Services;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nexus.Views
{
    /// <summary>
    /// Single embedded account form used inside the login wizard and the
    /// activation window (no extra windows): the user can either register a
    /// new site account or sign in with an existing one. Both paths bind the
    /// device to the account and resolve with a RegisterAccountResult.
    /// </summary>
    public partial class AccountSetupControl : UserControl
    {
        public event EventHandler<Services.RegisterAccountResult>? AccountResolved;
        public event EventHandler? Cancelled;

        private bool _loginMode;

        public AccountSetupControl()
        {
            InitializeComponent();
            btnSubmit.Content = Strings.register_submit;
        }

        /// <summary>
        /// Whether the "skip for now" link is visible. When no local program
        /// user exists yet, skipping is pointless (the user would reach the
        /// program login with no account), so it is hidden and the account
        /// must be resolved first.
        /// </summary>
        public bool AllowSkip
        {
            get => btnCancel.Visibility == Visibility.Visible;
            set => btnCancel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public string ShopName => txtShopName?.Text?.Trim() ?? "";

        /// <summary>Reset the form and show the registration view.</summary>
        public void ShowRegister()
        {
            _loginMode = false;
            ApplyMode();
            txtUsername.Text = "";
            txtFullName.Text = "";
            txtEmail.Text = "";
            txtPhone.Text = "";
            txtCity.Text = "";
            txtAddress.Text = "";
            txtPassword.Password = "";
            txtConfirmPassword.Password = "";
            txtSiteLoginUser.Text = "";
            txtSiteLoginPassword.Password = "";
            lblStatus.Visibility = Visibility.Collapsed;
        }

        private void ApplyMode()
        {
            pnlRegister.Visibility = _loginMode ? Visibility.Collapsed : Visibility.Visible;
            pnlSiteLogin.Visibility = _loginMode ? Visibility.Visible : Visibility.Collapsed;

            if (_loginMode)
            {
                lblTitle.Text = Strings.site_login_title;
                lblDesc.Text = Strings.site_login_desc;
                btnSubmit.Content = Strings.site_login_btn;
                btnToggleMode.Content = Strings.register_new_account;
                iconMode.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.UserCheckSolid;
            }
            else
            {
                lblTitle.Text = Strings.register_window_title;
                lblDesc.Text = Strings.register_desc;
                btnSubmit.Content = Strings.register_submit;
                btnToggleMode.Content = Strings.register_skip;
                iconMode.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.UserPlusSolid;
            }
            lblStatus.Visibility = Visibility.Collapsed;
        }

        private void BtnToggleMode_Click(object sender, RoutedEventArgs e)
        {
            _loginMode = !_loginMode;
            ApplyMode();
        }

        private async void BtnSubmit_Click(object sender, RoutedEventArgs e)
        {
            if (_loginMode)
            {
                await SubmitSiteLogin();
            }
            else
            {
                await SubmitRegister();
            }
        }

        private async System.Threading.Tasks.Task SubmitRegister()
        {
            string username = txtUsername.Text.Trim();
            string fullName = txtFullName.Text.Trim();
            string shopName = txtShopName.Text.Trim();
            string email = txtEmail.Text.Trim();
            string phone = txtPhone.Text.Trim();
            string city = txtCity.Text.Trim();
            string address = txtAddress.Text.Trim();
            string password = txtPassword.Password ?? "";
            string confirm = txtConfirmPassword.Password ?? "";

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(fullName) ||
                string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            {
                ShowStatus(Strings.register_fill_fields, true);
                return;
            }
            if (password.Length < 6)
            {
                ShowStatus(Strings.register_password_min, true);
                return;
            }
            if (password != confirm)
            {
                ShowStatus(Strings.register_pass_mismatch, true);
                return;
            }

            SetBusy(true);
            Services.RegisterAccountResult? result = null;
            try
            {
                result = await Services.LicenseClient.RegisterAccountAsync(
                    username, fullName, email, phone, city, address, password);
            }
            catch
            {
                result = null;
            }
            SetBusy(false);

            if (result == null)
            {
                ShowStatus(Strings.register_failed_offline, true);
                return;
            }
            if (!result.Ok)
            {
                ShowStatus(FriendlyError(result.Error), true);
                return;
            }

            result.ShopName = shopName;
            AccountResolved?.Invoke(this, result);
        }

        private async System.Threading.Tasks.Task SubmitSiteLogin()
        {
            string username = txtSiteLoginUser.Text.Trim();
            string password = txtSiteLoginPassword.Password ?? "";

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                ShowStatus(Strings.site_login_fill, true);
                return;
            }

            SetBusy(true);
            Services.RegisterAccountResult? result = null;
            try
            {
                result = await Services.LicenseClient.LoginWithAccountAsync(username, password);
            }
            catch
            {
                result = null;
            }
            SetBusy(false);

            if (result == null)
            {
                ShowStatus(Strings.site_login_offline, true);
                return;
            }
            if (!result.Ok)
            {
                ShowStatus(FriendlyError(result.Error), true);
                return;
            }

            AccountResolved?.Invoke(this, result);
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Cancelled?.Invoke(this, EventArgs.Empty);
        }

        private void SetBusy(bool busy)
        {
            btnSubmit.IsEnabled = !busy;
            btnToggleMode.IsEnabled = !busy;
            btnCancel.IsEnabled = !busy;
            btnSubmit.Content = busy ? Strings.login_loading : (_loginMode ? Strings.site_login_btn : Strings.register_submit);
            lblStatus.Visibility = Visibility.Collapsed;
        }

        private void ShowStatus(string text, bool isError)
        {
            lblStatus.Text = text;
            lblStatus.Foreground = isError
                ? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44))
                : new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            lblStatus.Visibility = Visibility.Visible;
        }

        private static string FriendlyError(string error)
        {
            return error switch
            {
                "UsernameExists" => Strings.register_username_taken,
                "EmailExists" => Strings.register_email_taken,
                "PasswordWeak" => Strings.register_password_weak,
                "InvalidCredentials" => Strings.site_login_invalid,
                "DeviceLimitReached" => Strings.site_login_limit,
                "DeviceBoundToAnotherUser" => Strings.site_login_bound,
                "InvalidDevice" => Strings.register_failed_offline,
                _ => Strings.register_generic_failed
            };
        }
    }
}
