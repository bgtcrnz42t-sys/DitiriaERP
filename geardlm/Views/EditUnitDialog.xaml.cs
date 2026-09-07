using Nexus.Helpers;
using Nexus.Resources;
using System.Windows;

namespace Nexus.Views
{
    public partial class EditUnitDialog : Window
    {
        public string? SelectedUnit { get; private set; }

        public EditUnitDialog(int productCount)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            cmbUnit.ItemsSource = UnitHelper.GetLocalizedUnitNames();
            lblProductCount.Text = string.Format(Strings.stock_dialog_products_selected, productCount);
        }

        private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Left)
                this.DragMove();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            SelectedUnit = UnitHelper.GetEnglishName(cmbUnit.SelectedItem?.ToString() ?? "");
            if (!string.IsNullOrEmpty(SelectedUnit))
            {
                DialogResult = true;
                Close();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
