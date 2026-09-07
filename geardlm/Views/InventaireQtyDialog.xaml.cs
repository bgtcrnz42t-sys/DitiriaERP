using Nexus.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class InventaireQtyDialog : Window
    {
        private readonly InventaireItem _item;
        private readonly decimal _systemStock;

        public InventaireQtyDialog(InventaireItem item)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            _item = item;
            _systemStock = item.StockSysteme;

            // Load details into labels
            lblReference.Text = string.Format(Strings.inv_qty_ref_prefix, item.Reference);
            lblDesignation.Text = item.Designation;
            lblStockSystem.Text = _systemStock.ToString("N2");

            // Set current values if already counted
            if (item.StockPhysique.HasValue)
            {
                txtStockPhysique.Text = item.StockPhysique.Value.ToString("0.##");
            }
            txtNotes.Text = item.Notes ?? "";

            // Dynamic Arabic/English RTL and text translation alignment
            Loaded += (s, e) =>
            {
                txtStockPhysique.Focus();
                txtStockPhysique.SelectAll();
                UpdateLiveEcartDisplay();
            };
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                DragMove();
            }
        }

        private void TxtStockPhysique_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateLiveEcartDisplay();
        }

        private void UpdateLiveEcartDisplay()
        {
            if (lblLiveEcart == null || borderEcart == null) return;

            if (string.IsNullOrWhiteSpace(txtStockPhysique.Text))
            {
                lblLiveEcart.Text = "--";
                borderEcart.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)); // Slate
                borderEcart.BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                return;
            }

            if (decimal.TryParse(txtStockPhysique.Text, out decimal physicalVal))
            {
                decimal ecart = physicalVal - _systemStock;
                lblLiveEcart.Text = ecart.ToString("+#.##;-#.##;0");

                if (ecart == 0)
                {
                    // Green: Perfect Match
                    borderEcart.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231)); // Light Green
                    borderEcart.BorderBrush = new SolidColorBrush(Color.FromRgb(187, 247, 208));
                    lblLiveEcart.Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61)); // Dark Green
                }
                else if (ecart < 0)
                {
                    // Red: Deficit
                    borderEcart.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226)); // Light Red
                    borderEcart.BorderBrush = new SolidColorBrush(Color.FromRgb(254, 202, 202));
                    lblLiveEcart.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28)); // Dark Red
                }
                else
                {
                    // Amber: Surplus
                    borderEcart.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199)); // Light Amber
                    borderEcart.BorderBrush = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                    lblLiveEcart.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9)); // Dark Amber
                }
            }
            else
            {
                lblLiveEcart.Text = Strings.inv_error_title;
                borderEcart.Background = new SolidColorBrush(Color.FromRgb(254, 242, 242));
                lblLiveEcart.Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68));
            }
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            // Allow only digits and decimal separator
            e.Handled = !char.IsDigit(e.Text[0]) && e.Text[0] != '.' && e.Text[0] != ',';
        }

        private void Input_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                BtnOk_Click(sender, e);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BtnCancel_Click(sender, e);
            }
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            string qtyText = txtStockPhysique.Text.Trim().Replace(',', '.');
            if (string.IsNullOrWhiteSpace(qtyText))
            {
                _item.StockPhysique = null;
            }
            else
            {
                if (decimal.TryParse(qtyText, out decimal physicalVal))
                {
                    _item.StockPhysique = physicalVal;
                }
                else
                {
                    MessageBox.Show(Strings.inv_enter_valid_qty, Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            _item.Notes = txtNotes.Text.Trim();
            _item.CalculateEcart();

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
