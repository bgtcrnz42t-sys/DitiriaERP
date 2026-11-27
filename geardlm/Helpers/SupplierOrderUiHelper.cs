using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Nexus.Models;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;
using Nexus.Views;

namespace Nexus.Helpers
{
    /// <summary>
    /// Shared UI presentation and persistence helper used by both SupplierOrderPage and SupplierOrderDialog
    /// so supplier filtering, price protection, saving, PDF export, and purchase transfer share one code path.
    /// </summary>
    public static class SupplierOrderUiHelper
    {
        public static bool CanViewPurchasePrices(Dictionary<string, bool>? hidden = null)
        {
            hidden ??= DatabaseService.LoadColumnVisibility();
            bool permAllowed = UserSession.CanBuy || UserSession.CanAccessStock || UserSession.IsAdmin;
            return permAllowed && !hidden.ContainsKey("Stock_PrixAchat");
        }

        public static void ApplyColumnVisibilityAndPriceProtection(
            Dictionary<string, bool> hidden,
            bool hidePricesChecked,
            DataGridColumn colBarcode,
            DataGridColumn colRef,
            DataGridColumn colDesignation,
            DataGridColumn colMarque,
            DataGridColumn colCategory,
            DataGridColumn colUnit,
            DataGridColumn colCurrentStock,
            DataGridColumn colMinStock,
            DataGridColumn colUnitPrice,
            DataGridColumn colTotal,
            FrameworkElement? pnlPreviewPrice,
            FrameworkElement? pnlPreviewTotal,
            FrameworkElement? pnlFooterTotalSep,
            FrameworkElement? pnlFooterTotalBox,
            ToggleButton? chkHidePrices)
        {
            var ps = PrintSettingsManager.GetSettings();
            bool prefBarcode = ps.StockIdentifierColumn == "Barcode" || ps.StockIdentifierColumn == "CodeBarres";
            bool hideRef = hidden.ContainsKey("Stock_Reference");
            bool hideBarcode = hidden.ContainsKey("Stock_CodeBarres");

            if (hideRef && hideBarcode)
            {
                if (prefBarcode) hideBarcode = false;
                else hideRef = false;
            }

            colBarcode.Visibility = hideBarcode ? Visibility.Collapsed : Visibility.Visible;
            colRef.Visibility = hideRef ? Visibility.Collapsed : Visibility.Visible;
            colDesignation.Visibility = Visibility.Visible;

            colMarque.Visibility = (hidden.ContainsKey("Stock_Marque") || !ps.PrintMarque) ? Visibility.Collapsed : Visibility.Visible;
            colCategory.Visibility = (hidden.ContainsKey("Stock_Category") || !ps.PrintCategory) ? Visibility.Collapsed : Visibility.Visible;
            colUnit.Visibility = (hidden.ContainsKey("Stock_Unit") || !ps.PrintUnit) ? Visibility.Collapsed : Visibility.Visible;

            colCurrentStock.Visibility = hidden.ContainsKey("Stock_Quant") ? Visibility.Collapsed : Visibility.Visible;
            colMinStock.Visibility = hidden.ContainsKey("Stock_StockMin") ? Visibility.Collapsed : Visibility.Visible;

            bool priceAllowed = CanViewPurchasePrices(hidden);
            if (chkHidePrices != null)
            {
                if (!priceAllowed)
                {
                    chkHidePrices.IsChecked = true;
                    chkHidePrices.IsEnabled = false;
                }
                else
                {
                    chkHidePrices.IsEnabled = true;
                }
            }

            bool showPrices = priceAllowed && !hidePricesChecked;
            var priceVis = showPrices ? Visibility.Visible : Visibility.Collapsed;

            colUnitPrice.Visibility = priceVis;
            colTotal.Visibility = priceVis;
            if (pnlPreviewPrice != null) pnlPreviewPrice.Visibility = priceVis;
            if (pnlPreviewTotal != null) pnlPreviewTotal.Visibility = priceVis;
            if (pnlFooterTotalSep != null) pnlFooterTotalSep.Visibility = priceVis;
            if (pnlFooterTotalBox != null) pnlFooterTotalBox.Visibility = priceVis;
        }

        public static void UpdateStatusBadge(
            Border? badge,
            TextBlock? label,
            string status,
            string? convertedInvoiceNo = null)
        {
            if (badge == null || label == null) return;
            string st = string.IsNullOrWhiteSpace(status) ? "Draft" : status;
            label.Text = !string.IsNullOrWhiteSpace(convertedInvoiceNo)
                ? $"{SupplierOrderService.TranslateStatus(st)} (#{convertedInvoiceNo})"
                : SupplierOrderService.TranslateStatus(st);

            switch (st)
            {
                case "Sent":
                    badge.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF));
                    badge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE));
                    label.Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));
                    break;
                case "Received":
                    badge.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5));
                    badge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0));
                    label.Foreground = new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57));
                    break;
                case "Cancelled":
                    badge.Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                    badge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
                    label.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
                    break;
                default:
                    badge.Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
                    badge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
                    label.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
                    break;
            }
        }

        public static SupplierOrderRecordDto BuildOrderDto(
            int currentOrderId,
            string orderNo,
            DateTime orderDate,
            string status,
            bool hidePrices,
            string notes,
            SupplierLookupItem? supplier,
            IEnumerable<SupplierOrderItem> items)
        {
            return new SupplierOrderRecordDto
            {
                OrderID = currentOrderId,
                OrderNo = orderNo,
                OrderDate = orderDate == default ? DateTime.Now : orderDate,
                Status = string.IsNullOrWhiteSpace(status) ? "Draft" : status,
                HidePrices = hidePrices,
                Notes = (notes ?? "").Trim(),
                SupplierID = supplier?.ID ?? 0,
                SupplierName = supplier?.Nom ?? "",
                SupplierPhone = supplier?.Phone ?? "",
                SupplierEmail = supplier?.Email ?? "",
                Items = SupplierOrderService.ToLineDtos(items)
            };
        }

        public static async Task<(bool Saved, int OrderId, string OrderNo, string Error)> SaveOrderAsync(
            int currentOrderId,
            string orderNo,
            DateTime orderDate,
            string status,
            bool hidePrices,
            string notes,
            SupplierLookupItem? supplier,
            IEnumerable<SupplierOrderItem> items,
            bool requireSupplier = true)
        {
            var list = items.ToList();
            if (list.Count == 0)
                return (false, currentOrderId, orderNo, Strings.supplier_order_empty_order);

            if (requireSupplier && (supplier == null || supplier.ID <= 0))
                return (false, currentOrderId, orderNo, Strings.supplier_order_save_select_supplier);

            var dto = BuildOrderDto(currentOrderId, orderNo, orderDate, status, hidePrices, notes, supplier, list);
            return await SupplierOrderService.SaveOrderAsync(dto, UserSession.UserID);
        }

        public static async Task<int> AddLowStockItemsAsync(
            ObservableCollection<SupplierOrderItem> items,
            int? filterSupplierId,
            Action<SupplierOrderItem> wireItem)
        {
            var candidates = await SupplierOrderService.GetLowStockCandidatesAsync(filterSupplierId);
            if (candidates.Count == 0) return -1;

            int addedCount = 0;
            foreach (var c in candidates)
            {
                if (items.Any(x => (c.ArticleId > 0 && x.ArticleId == c.ArticleId) ||
                                   (!string.IsNullOrWhiteSpace(c.Reference) && x.Reference.Equals(c.Reference, StringComparison.OrdinalIgnoreCase))))
                    continue;

                wireItem(c);
                items.Add(c);
                addedCount++;
            }
            return addedCount;
        }

        public static async Task PreviewPdfAsync(
            Window? owner,
            int currentOrderId,
            string orderNo,
            DateTime orderDate,
            string status,
            bool hidePrices,
            string notes,
            SupplierLookupItem? supplier,
            IEnumerable<SupplierOrderItem> items)
        {
            var dto = BuildOrderDto(currentOrderId, orderNo, orderDate, status, hidePrices, notes, supplier, items);
            byte[]? bytes = await SupplierOrderService.GeneratePdfBytesAsync(
                inlineOrder: dto,
                orderId: currentOrderId,
                hidePricesOverride: hidePrices);

            if (bytes == null || bytes.Length == 0) return;

            string safeName = string.Join("_", (supplier?.Nom ?? "Order").Split(Path.GetInvalidFileNameChars()));
            string tmpPath = Path.Combine(Path.GetTempPath(), $"Bon_Commande_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
            await File.WriteAllBytesAsync(tmpPath, bytes);

            var viewer = new PdfViewerWindow(tmpPath, $"{Strings.supplier_order_title} - #{orderNo}")
            {
                Owner = owner
            };
            viewer.ShowDialog();
        }

        public static async Task<bool> SendOrderAsync(
            Window? owner,
            int currentOrderId,
            string orderNo,
            DateTime orderDate,
            string status,
            bool hidePrices,
            string notes,
            SupplierLookupItem? supplier,
            IList<SupplierOrderItem> items)
        {
            var dto = BuildOrderDto(currentOrderId, orderNo, orderDate, status, hidePrices, notes, supplier, items);
            byte[]? bytes = await SupplierOrderService.GeneratePdfBytesAsync(
                inlineOrder: dto,
                orderId: currentOrderId,
                hidePricesOverride: hidePrices);

            string? pdfPath = null;
            if (bytes != null && bytes.Length > 0)
            {
                string safeName = string.Join("_", (supplier?.Nom ?? "Order").Split(Path.GetInvalidFileNameChars()));
                pdfPath = Path.Combine(Path.GetTempPath(), $"Bon_Commande_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
                await File.WriteAllBytesAsync(pdfPath, bytes);
            }

            decimal totalEst = hidePrices ? 0 : items.Sum(x => x.TotalEstimated);
            var dlg = new SendSupplierDocDialog(
                supplierId: supplier?.ID ?? 0,
                supplierName: supplier?.Nom ?? "",
                phone: supplier?.Phone ?? "",
                email: supplier?.Email ?? "",
                totalCredit: totalEst,
                versement: 0,
                debt: totalEst,
                pdfPath: pdfPath,
                docNo: orderNo,
                docType: SendSupplierDocDialog.SupplierDocType.PurchaseOrder,
                itemsCount: items.Count,
                orderId: currentOrderId,
                hidePrices: hidePrices)
            {
                Owner = owner
            };

            return dlg.ShowDialog() == true;
        }
    }
}
