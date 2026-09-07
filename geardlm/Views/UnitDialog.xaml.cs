using System.Windows;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class UnitDialog : Window
    {
        public string UnitName { get; set; } = "";
        public bool AllowDecimals { get; set; }

        public UnitDialog()
        {
            InitializeComponent();
            Loaded += (s, e) => txtUnitName.Focus();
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

        private void TxtUnitName_KeyDown(object sender, KeyEventArgs e)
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
            UnitName = txtUnitName.Text.Trim();
            AllowDecimals = chkAllowDecimals.IsChecked == true;
            if (!string.IsNullOrWhiteSpace(UnitName))
            {
                DialogResult = true;
                Close();
            }
        }
    }
}
