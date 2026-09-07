using System.Windows;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class AdminPasswordDialog : Window
    {
        public string Password { get; set; } = "";

        public AdminPasswordDialog()
        {
            InitializeComponent();
            Loaded += (s, e) => txtPassword.Focus();
        }

        private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            this.DragMove();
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

        private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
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
            Password = txtPassword.Password;
            if (!string.IsNullOrWhiteSpace(Password))
            {
                DialogResult = true;
                Close();
            }
        }
    }
}
