using System.Windows;
using System.Windows.Input;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class UserDialog : Window
    {
        public int UserID { get; set; }
        public string FullName { get; set; } = "";
        public string UserName { get; set; } = "";
        public string Password { get; set; } = "";
        public string Role { get; set; } = "";
        public bool CanSell { get; set; }
        public bool CanBuy { get; set; }
        public bool CanAccessStock { get; set; }
        public bool CanManageClients { get; set; }
        public bool CanManageSuppliers { get; set; }

        private bool _isEditMode = false;

        public UserDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
        }

        public UserDialog(int id, string fullName, string userName, string role, 
            bool canSell, bool canBuy, bool canAccessStock, bool canManageClients, bool canManageSuppliers) : this()
        {
            _isEditMode = true;
            UserID = id;
            lblTitle.Text = Strings.user_dialog_modify_title;
            pnlPassword.Visibility = Visibility.Collapsed;

            txtFullName.Text = fullName;
            txtUserName.Text = userName;
            txtUserName.IsEnabled = false;
            
            foreach (System.Windows.Controls.ComboBoxItem item in cmbRole.Items)
            {
                if (item.Tag?.ToString() == role)
                {
                    cmbRole.SelectedItem = item;
                    break;
                }
            }

            chkCanSell.IsChecked = canSell;
            chkCanBuy.IsChecked = canBuy;
            chkCanAccessStock.IsChecked = canAccessStock;
            chkCanManageClients.IsChecked = canManageClients;
            chkCanManageSuppliers.IsChecked = canManageSuppliers;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtFullName.Text) || string.IsNullOrWhiteSpace(txtUserName.Text))
            {
                MessageBox.Show(Strings.user_dialog_validation_fields, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!_isEditMode && string.IsNullOrWhiteSpace(txtPassword.Password))
            {
                MessageBox.Show(Strings.user_dialog_validation_password, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            FullName = txtFullName.Text.Trim();
            UserName = txtUserName.Text.Trim();
            Password = txtPassword.Password;
            Role = (cmbRole.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "Seller";
            
            CanSell = chkCanSell.IsChecked ?? false;
            CanBuy = chkCanBuy.IsChecked ?? false;
            CanAccessStock = chkCanAccessStock.IsChecked ?? false;
            CanManageClients = chkCanManageClients.IsChecked ?? false;
            CanManageSuppliers = chkCanManageSuppliers.IsChecked ?? false;

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                if (e.Key == Key.Down || e.Key == Key.Right)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        e.Handled = true;
                    }
                }
                else if (e.Key == Key.Up || e.Key == Key.Left)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                        e.Handled = true;
                    }
                }
            }
        }
    }
}
