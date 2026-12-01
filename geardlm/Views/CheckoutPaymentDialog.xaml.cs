using Nexus.Resources;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class CheckoutPaymentDialog : Window
    {
        private readonly decimal _oldDebt;
        private readonly decimal _invoiceNet;
        private readonly decimal _totalDue;

        public decimal PaidAmount { get; private set; }
        public string? PaymentNote { get; private set; }

        public CheckoutPaymentDialog(string entityName, string invoiceNumber, decimal oldDebt, decimal invoiceNet, decimal? defaultPaid = null)
        {
            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;
            else
                FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

            _oldDebt = oldDebt;
            _invoiceNet = Math.Max(0m, invoiceNet);
            _totalDue = _oldDebt + _invoiceNet;

            lblEntitySubtitle.Text = $"{entityName}  •  #{invoiceNumber}";
            lblOldDebt.Text = $"{_oldDebt:N2} DA";
            lblOldDebt.Foreground = _oldDebt > 0.005m
                ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
                : (_oldDebt < -0.005m ? new SolidColorBrush(Color.FromRgb(5, 150, 105)) : new SolidColorBrush(Color.FromRgb(15, 23, 42)));
            lblInvoiceNet.Text = $"{_invoiceNet:N2} DA";
            lblTotalDue.Text = $"{_totalDue:N2} DA";

            btnPresetInvoice.Content = string.Format(Strings.checkout_preset_invoice, _invoiceNet);

            if (_oldDebt > 0.005m)
            {
                btnPresetOldDebt.Content = string.Format(Strings.checkout_preset_old, _oldDebt);
                btnPresetOldDebt.Visibility = Visibility.Visible;
            }

            if (Math.Abs(_oldDebt) > 0.005m && _totalDue > 0.005m)
            {
                btnPresetSettleAll.Content = string.Format(Strings.checkout_preset_all, _totalDue);
                btnPresetSettleAll.Visibility = Visibility.Visible;
            }

            SetPaidAmount(defaultPaid ?? _invoiceNet);
            Loaded += (_, _) =>
            {
                txtPaidAmount.Focus();
                txtPaidAmount.SelectAll();
            };
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void TxtPaidAmount_GotFocus(object sender, RoutedEventArgs e)
        {
            txtPaidAmount.Dispatcher.BeginInvoke(new Action(() => txtPaidAmount.SelectAll()));
        }

        private void SetPaidAmount(decimal amount)
        {
            txtPaidAmount.Text = Math.Max(0m, Math.Round(amount, 2)).ToString("0.##", CultureInfo.InvariantCulture);
            UpdateRemainingPreview();
        }

        private static bool TryParseAmount(string? raw, out decimal parsed)
        {
            string normalized = (raw ?? "").Trim().Replace(',', '.');
            if (string.IsNullOrEmpty(normalized))
            {
                parsed = 0m;
                return true;
            }
            return decimal.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed) && parsed >= 0m;
        }

        private void UpdateRemainingPreview()
        {
            if (txtPaidAmount == null || lblRemainingAfter == null) return;

            if (!TryParseAmount(txtPaidAmount.Text, out decimal paid))
            {
                lblRemainingAfter.Text = "--";
                lblRemainingAfter.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                return;
            }

            decimal rem = _totalDue - paid;
            lblRemainingAfter.Text = $"{rem:N2} DA";
            lblRemainingAfter.Foreground = rem > 0.005m
                ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
                : (rem < -0.005m ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : new SolidColorBrush(Color.FromRgb(5, 150, 105)));
        }

        private void TxtPaidAmount_TextChanged(object sender, TextChangedEventArgs e) => UpdateRemainingPreview();

        private void BtnPresetCredit_Click(object sender, RoutedEventArgs e) => SetPaidAmount(0m);
        private void BtnPresetInvoice_Click(object sender, RoutedEventArgs e) => SetPaidAmount(_invoiceNet);
        private void BtnPresetOldDebt_Click(object sender, RoutedEventArgs e) => SetPaidAmount(Math.Max(0m, _oldDebt));
        private void BtnPresetSettleAll_Click(object sender, RoutedEventArgs e) => SetPaidAmount(Math.Max(0m, _totalDue));

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseAmount(txtPaidAmount.Text, out decimal paid))
            {
                MessageBox.Show(Strings.payment_validation_amount, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPaidAmount.Focus();
                return;
            }

            if (paid > _totalDue + 0.005m)
            {
                decimal surplus = paid - _totalDue;
                var ans = MessageBox.Show(
                    string.Format(Strings.checkout_overpay_warning, paid, _totalDue, surplus),
                    Strings.checkout_title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (ans != MessageBoxResult.Yes) return;
            }

            PaidAmount = Math.Round(paid, 2);
            PaymentNote = string.IsNullOrWhiteSpace(txtNote.Text) ? null : txtNote.Text.Trim();
            DialogResult = true;
            Close();
        }
    }
}
