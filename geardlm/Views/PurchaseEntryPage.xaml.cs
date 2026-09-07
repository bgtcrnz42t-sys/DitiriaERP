using System.Windows;
using System.Windows.Controls;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class PurchaseEntryPage : Page
    {
        public PurchaseEntryPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            dpPurchaseDate.SelectedDate = System.DateTime.Today;
            dpPurchaseDate.DisplayDateEnd = System.DateTime.Today;
            Loaded += (s, e) => {
                if (txtSearchHint != null)
                    txtSearchHint.Visibility = Visibility.Visible;
            };
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
        }

        private void BtnAddItem_Click(object sender, RoutedEventArgs e)
        {
            // Add item to purchase
        }

        private void BtnRemoveItem_Click(object sender, RoutedEventArgs e)
        {
            // Remove item from purchase
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            // Cancel purchase and return to details page
        }

        private void BtnConfirmPurchase_Click(object sender, RoutedEventArgs e)
        {
            // Confirm purchase and save to database
        }

        private void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            // Print purchase invoice
        }
    }
}
