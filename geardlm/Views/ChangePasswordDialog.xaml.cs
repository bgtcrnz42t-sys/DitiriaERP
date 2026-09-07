using MahApps.Metro.IconPacks;
using Nexus.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class ChangePasswordDialog : Window
    {
        public string NewPassword { get; set; } = "";

        public ChangePasswordDialog()
        {
            InitializeComponent();
            Loaded += (s, e) => txtPassword.Focus();
        }

        public ChangePasswordDialog(string username) : this()
        {
            lblTitle.Text = string.Format(Strings.change_password_title_format, username);
            lblDescription.Text = string.Format(Strings.change_password_prompt_format, username);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            Confirm();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void BtnTogglePassword_Click(object sender, RoutedEventArgs e)
        {
            TogglePassword(txtPassword, txtPasswordVisible, iconEyePass);
        }

        private void BtnToggleConfirmPassword_Click(object sender, RoutedEventArgs e)
        {
            TogglePassword(txtConfirmPassword, txtConfirmPasswordVisible, iconEyeConfirmPass);
        }

        private static void TogglePassword(PasswordBox passwordBox, TextBox visibleBox, PackIconFontAwesome eyeIcon)
        {
            bool isHidden = passwordBox.Visibility == Visibility.Visible;
            if (isHidden)
            {
                visibleBox.Text = passwordBox.Password;
                passwordBox.Visibility = Visibility.Collapsed;
                visibleBox.Visibility = Visibility.Visible;
                eyeIcon.Kind = PackIconFontAwesomeKind.EyeSlashSolid;
                visibleBox.Focus();
                visibleBox.Select(visibleBox.Text.Length, 0);
            }
            else
            {
                passwordBox.Password = visibleBox.Text;
                visibleBox.Visibility = Visibility.Collapsed;
                passwordBox.Visibility = Visibility.Visible;
                eyeIcon.Kind = PackIconFontAwesomeKind.EyeSolid;
                passwordBox.Focus();
            }
        }

        private void TxtPassword_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Confirm();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
                Close();
            }
        }

        private void Confirm()
        {
            string pass = txtPassword.Password;
            string confirm = txtConfirmPassword.Password;

            if (string.IsNullOrWhiteSpace(pass))
            {
                MessageBox.Show(Strings.change_password_required, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (pass != confirm)
            {
                MessageBox.Show(Strings.change_password_mismatch, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            NewPassword = pass;
            DialogResult = true;
            Close();
        }
    }
}
