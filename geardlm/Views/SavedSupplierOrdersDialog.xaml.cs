using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public enum SavedOrderDialogAction
    {
        None,
        OpenInEditor,
        TransferToPurchase
    }

    public partial class SavedSupplierOrdersDialog : Window
    {
        private readonly bool _purchaseImportMode;
        private string _activeStatus = "All";
        private bool _canSeePrices = true;

        public int SelectedOrderId { get; private set; }
        public SavedOrderDialogAction SelectedAction { get; private set; } = SavedOrderDialogAction.None;

        public SavedSupplierOrdersDialog(bool purchaseImportMode = false)
        {
            InitializeComponent();
            _purchaseImportMode = purchaseImportMode;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            if (_purchaseImportMode)
            {
                btnOpen.Visibility = Visibility.Collapsed;
                btnDelete.Visibility = Visibility.Collapsed;
                _activeStatus = "All";
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var hidden = DatabaseService.LoadColumnVisibility();
            _canSeePrices = (UserSession.CanBuy || UserSession.CanAccessStock || UserSession.IsAdmin)
                            && !hidden.ContainsKey("Stock_PrixAchat");
            colTotal.Visibility = _canSeePrices ? Visibility.Visible : Visibility.Collapsed;

            UpdateChipVisuals();
            await LoadOrdersAsync();
        }

        private async Task LoadOrdersAsync()
        {
            try
            {
                var list = await SupplierOrderService.GetOrdersAsync(
                    status: _activeStatus,
                    search: txtSearch.Text?.Trim(),
                    limit: 200);

                if (!_canSeePrices)
                {
                    foreach (var o in list) o.HidePrices = true;
                }

                dgvOrders.ItemsSource = list;
                pnlEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateActionButtons();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateChipVisuals()
        {
            Button[] chips = { btnStatusAll, btnStatusDraft, btnStatusSent, btnStatusReceived, btnStatusCancelled };
            var activeBg = new SolidColorBrush(Color.FromRgb(0x4F, 0x46, 0xE5));
            var inactiveBg = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
            var inactiveFg = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));

            foreach (var btn in chips)
            {
                bool active = string.Equals(btn.Tag?.ToString(), _activeStatus, StringComparison.OrdinalIgnoreCase);
                btn.Background = active ? activeBg : inactiveBg;
                btn.Foreground = active ? Brushes.White : inactiveFg;
            }
        }

        private void UpdateActionButtons()
        {
            bool hasSel = dgvOrders.SelectedItem is SupplierOrderSummaryDto;
            btnOpen.IsEnabled = hasSel;
            btnTransfer.IsEnabled = hasSel;
            btnDelete.IsEnabled = hasSel;
            btnPreviewPdf.IsEnabled = hasSel;
        }

        private async void BtnStatusFilter_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string st)
            {
                _activeStatus = st;
                UpdateChipVisuals();
                await LoadOrdersAsync();
            }
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            await LoadOrdersAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadOrdersAsync();
        }

        private void DgvOrders_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateActionButtons();
        }

        private void DgvOrders_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgvOrders.SelectedItem is not SupplierOrderSummaryDto item) return;
            SelectedOrderId = item.OrderID;
            SelectedAction = _purchaseImportMode
                ? SavedOrderDialogAction.TransferToPurchase
                : SavedOrderDialogAction.OpenInEditor;
            DialogResult = true;
            Close();
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            if (dgvOrders.SelectedItem is not SupplierOrderSummaryDto item) return;
            SelectedOrderId = item.OrderID;
            SelectedAction = SavedOrderDialogAction.OpenInEditor;
            DialogResult = true;
            Close();
        }

        private void BtnTransfer_Click(object sender, RoutedEventArgs e)
        {
            if (dgvOrders.SelectedItem is not SupplierOrderSummaryDto item) return;
            if (!string.IsNullOrWhiteSpace(item.ConvertedInvoiceNo))
            {
                var confirm = MessageBox.Show(
                    string.Format(Strings.supplier_order_already_received_hint, item.ConvertedInvoiceNo),
                    Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;
            }

            SelectedOrderId = item.OrderID;
            SelectedAction = SavedOrderDialogAction.TransferToPurchase;
            DialogResult = true;
            Close();
        }

        private async void BtnPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (dgvOrders.SelectedItem is not SupplierOrderSummaryDto item) return;
            try
            {
                byte[]? bytes = await SupplierOrderService.GeneratePdfBytesAsync(
                    inlineOrder: null,
                    orderId: item.OrderID,
                    hidePricesOverride: !_canSeePrices ? true : item.HidePrices);

                if (bytes == null || bytes.Length == 0) return;

                string tmpPath = Path.Combine(Path.GetTempPath(), $"Bon_Commande_{item.OrderNo}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
                await File.WriteAllBytesAsync(tmpPath, bytes);
                var viewer = new PdfViewerWindow(tmpPath, $"{Strings.supplier_order_title} - #{item.OrderNo}")
                {
                    Owner = this
                };
                viewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (dgvOrders.SelectedItem is not SupplierOrderSummaryDto item) return;
            var res = MessageBox.Show(
                string.Format(Strings.supplier_order_delete_confirm, item.OrderNo),
                Strings.dialog_delete, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;

            if (await SupplierOrderService.DeleteOrderAsync(item.OrderID))
                await LoadOrdersAsync();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
