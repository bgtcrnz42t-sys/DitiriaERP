using Nexus.Services;
using FirebirdSql.Data.FirebirdClient;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Nexus.Resources;
using Nexus.Reports;
using QuestPDF.Fluent;

namespace Nexus.Views
{
    public partial class PurchaseDetailsPage : Page, IRefreshableTab
    {
        private readonly ObservableCollection<PurchaseSummaryRow> _rows = new();
        private string? _selectedInvoiceNo;
        private bool _isLoading;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private List<EntityPickerDialog.EntityItem> _supplierItems = new();
        private int? _currentSupplierId;

        public PurchaseDetailsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            dgvPurchases.ItemsSource = _rows;
            Loaded += PurchaseDetailsPage_Loaded;
            Unloaded += PurchaseDetailsPage_Unloaded;
        }

        private async void PurchaseDetailsPage_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadFournisseursAsync();
            await LoadPurchasesAsync();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
            this.Focus();
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
        }

        private void PurchaseDetailsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= PurchaseDetailsPage_Loaded;
            _loadLock?.Dispose();
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded) return;

            string? selInvoice = _selectedInvoiceNo;

            await LoadPurchasesAsync();
            ApplyFilter();

            if (!string.IsNullOrEmpty(selInvoice) && dgvPurchases.ItemsSource is IEnumerable<PurchaseSummaryRow> items)
            {
                var match = items.FirstOrDefault(r => r.ID == selInvoice);
                if (match != null)
                {
                    dgvPurchases.SelectedItem = match;
                    _selectedInvoiceNo = selInvoice;
                }
            }
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private async Task LoadFournisseursAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync("SELECT ID_Fournisseurs, Nom, Phone FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom");
                _supplierItems = new List<EntityPickerDialog.EntityItem>();
                foreach (DataRow r in dt.Rows)
                {
                    _supplierItems.Add(new EntityPickerDialog.EntityItem
                    {
                        Id = Convert.ToInt32(r["ID_Fournisseurs"]),
                        Name = r["Nom"].ToString() ?? "",
                        Detail = dt.Columns.Contains("Phone") ? (r["Phone"] == DBNull.Value ? "" : r["Phone"].ToString() ?? "") : ""
                    });
                }
                _currentSupplierId = null;
                lblSelectedSupplier.Text = Strings.purchase_details_all_suppliers_short;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_error_load_suppliers, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnPickSupplier_Click(object sender, RoutedEventArgs e)
        {
            if (_supplierItems.Count == 0)
                await LoadFournisseursAsync();

            var dlg = new EntityPickerDialog(
                Strings.supplier_picker_title,
                _supplierItems,
                Strings.supplier_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.supplier_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                allowAll: true,
                allLabel: Strings.purchase_details_all_suppliers_short)
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                _currentSupplierId = dlg.SelectedItem.Id > 0 ? (int?)dlg.SelectedItem.Id : null;
                lblSelectedSupplier.Text = dlg.SelectedItem.Name;
                ApplyFilter();
            }
        }

        private async Task LoadPurchasesAsync()
        {
            await _loadLock.WaitAsync();
            try
            {
                _isLoading = true;
                UpdateLoadingState();
                _rows.Clear();

                if (!await DatabaseService.TestConnectionAsync())
                {
                    MessageBox.Show(Strings.purchase_db_unavailable, Strings.error_generic,
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                string sql = @"SELECT ad.N_Facture, ad.Date_Achat, ad.Montant, ad.ID_Fournisseurs,
                               COALESCE(f.Nom, 'Inconnu') AS NomFournisseur
                               FROM AchatDetails ad
                               LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                               ORDER BY ad.Date_Achat DESC, ad.N_Facture DESC";
                DataTable dt = await DatabaseService.QueryAsync(sql);

                decimal totalAmount = 0;

                foreach (DataRow r in dt.Rows)
                {
                    var montant = ToDec(r["Montant"]);
                    totalAmount += montant;

                    _rows.Add(new PurchaseSummaryRow
                    {
                        ID = ToStr(r["N_Facture"]),
                        Date = ToDateTime(r["Date_Achat"]),
                        Supplier = ToStr(r["NomFournisseur"]),
                        Montant = montant,
                        SupplierID = r["ID_Fournisseurs"] == DBNull.Value ? 0 : ToInt(r["ID_Fournisseurs"])
                    });
                }

                UpdateSummaryLabels(_rows);
                ShowEmptyMessage(_rows.Count == 0);
                _isLoading = false;
                UpdateLoadingState();
            }
            finally { _loadLock.Release(); }
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? string.Empty : Convert.ToString(v) ?? string.Empty;
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static DateTime ToDateTime(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.Now;
            if (v is DateTime dt) return dt;
            string s = Convert.ToString(v) ?? string.Empty;
            s = s.Trim();
            int si = s.LastIndexOf(' ');
            if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.Now;
        }

        private void DgvPurchases_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is not PurchaseSummaryRow row)
                return;

            _selectedInvoiceNo = row.ID;
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;

            ApplyFilter();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            ApplyFilter();
        }

        private int? GetSelectedSupplierId()
        {
            return _currentSupplierId;
        }

        private void ApplyFilter()
        {
            int? supplierId = GetSelectedSupplierId();
            string search = txtSearch.Text.Trim();

            IEnumerable<PurchaseSummaryRow> filtered = _rows;

            if (supplierId != null)
                filtered = filtered.Where(r => r.SupplierID == supplierId);

            if (!string.IsNullOrWhiteSpace(search))
                filtered = filtered.Where(r =>
                    r.ID.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Supplier.Contains(search, StringComparison.OrdinalIgnoreCase));

            var result = new ObservableCollection<PurchaseSummaryRow>(filtered);
            dgvPurchases.ItemsSource = result;
            UpdateSummaryLabels(result);
            ShowEmptyMessage(result.Count == 0);
        }

        private void UpdateSummaryLabels(ObservableCollection<PurchaseSummaryRow> items)
        {
            int count = items.Count;
            decimal totalAmount = items.Sum(r => r.Montant);

            lblTotalPurchases.Text = string.Format(Strings.purchase_details_purchase_count, count);
            lblPaid.Text = string.Format(Strings.purchase_details_item_count, count);
            lblPending.Text = string.Format(Strings.purchase_details_amount_format, totalAmount);
            lblPurchaseCount.Text = string.Format(Strings.purchase_details_status_purchases, count);
            lblTotalAmount.Text = string.Format(Strings.purchase_details_amount_format, totalAmount);
        }

        private void ShowEmptyMessage(bool show)
        {
            if (pnlEmptyState != null)
            {
                pnlEmptyState.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                dgvPurchases.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            }

            lblStatusText.Text = show ? Strings.purchase_not_found : Strings.purchase_details_status_ready;
        }

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new PurchaseDialog();
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
            {
                await LoadPurchasesAsync();
            }
        }

        private async void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is not PurchaseSummaryRow row)
            {
                MessageBox.Show(Strings.purchase_details_select_edit_msg, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new PurchaseDialog(row.ID);
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
            {
                await LoadPurchasesAsync();
            }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is not PurchaseSummaryRow row)
            {
                MessageBox.Show(Strings.purchase_report_select_invoice, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                string.Format(Strings.purchase_report_confirm_delete, row.ID, row.Supplier, string.Format(Strings.currency_format, row.Montant)) +
                "\n\n⚠ " + "\u0633\u064A\u062A\u0645 \u062D\u0630\u0641 \u062C\u0645\u064A\u0639 \u0627\u0644\u0645\u0634\u062A\u0631\u064A\u0627\u062A \u0648\u0627\u0633\u062A\u0631\u062C\u0627\u0639 \u0627\u0644\u0643\u0645\u064A\u0627\u062A \u0625\u0644\u0649 \u0627\u0644\u0645\u062E\u0632\u0646",
                Strings.purchase_report_delete_title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                DataTable dtDetails = await DatabaseService.QueryAsync(
                    "SELECT IdDetail FROM AchatDetails WHERE N_Facture = @id",
                    new[] { new FbParameter("@id", row.ID) });

                List<int> detailIds = new List<int>();
                foreach (DataRow dr in dtDetails.Rows)
                    detailIds.Add(Convert.ToInt32(dr["IdDetail"]));

                await DatabaseService.ExecuteAsync(
                    "DELETE FROM AchatDetails WHERE N_Facture = @id",
                    new[] { new FbParameter("@id", row.ID) });

                string invNo = row.ID;
                foreach (int detailId in detailIds)
                {
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)",
                        new[] {
                            new FbParameter("@table", "AchatDetails"),
                            new FbParameter("@op", "DELETE"),
                            new FbParameter("@affId", detailId),
                            new FbParameter("@newVal", invNo),
                            new FbParameter("@userId", UserSession.UserID)
                        });
                }

                MessageBox.Show(Strings.purchase_report_deleted_success, Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                await LoadPurchasesAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_delete_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private List<PurchaseSummaryRow> GetFilteredPurchases()
        {
            int? supplierId = GetSelectedSupplierId();
            string search = txtSearch.Text.Trim();

            IEnumerable<PurchaseSummaryRow> filtered = _rows;

            if (supplierId != null)
                filtered = filtered.Where(r => r.SupplierID == supplierId);

            if (!string.IsNullOrWhiteSpace(search))
                filtered = filtered.Where(r =>
                    r.ID.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Supplier.Contains(search, StringComparison.OrdinalIgnoreCase));

            return filtered.ToList();
        }

        private async Task<List<ProductPurchaseItem>> LoadInvoiceItemsAsync(List<string> invoiceNumbers)
        {
            var items = new List<ProductPurchaseItem>();
            if (invoiceNumbers.Count == 0) return items;

            string inClause = "'" + string.Join("','", invoiceNumbers.Select(n => n.Replace("'", "''"))) + "'";
            string sql = @"SELECT a.N_Facture, a.Designation, a.Reference, a.Marque, a.Unit,
                           a.Quant, a.Prix_Achat, a.Date_Achat, COALESCE(f.Nom, 'Inconnu') AS NomFournisseur,
                           s.Code_barres, s.Category
                           FROM Achats a
                           LEFT JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs
                           LEFT JOIN Stock s ON a.Reference = s.Reference
                           WHERE a.N_Facture IN (" + inClause + ")";

            DataTable dt = await DatabaseService.QueryAsync(sql);
            foreach (DataRow r in dt.Rows)
            {
                items.Add(new ProductPurchaseItem
                {
                    InvoiceNo = ToStr(r["N_Facture"]),
                    Designation = ToStr(r["Designation"]),
                    Reference = ToStr(r["Reference"]),
                    Marque = ToStr(r["Marque"]),
                    CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                    Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                    Unit = ToStr(r["Unit"]),
                    Supplier = ToStr(r["NomFournisseur"]),
                    Qty = ToDec(r["Quant"]),
                    Price = ToDec(r["Prix_Achat"]),
                    Date = ToDateTime(r["Date_Achat"])
                });
            }
            return items;
        }

        private void ExportToExcel(string title, List<PurchaseSummaryRow> rows)
        {
            var saveDialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                FileName = $"{title}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
            };

            if (saveDialog.ShowDialog() != true) return;

            pnlLoading.Visibility = Visibility.Visible;

            try
            {
                var headers = new List<string>
                {
                    Strings.purchase_col_invoice_no,
                    Strings.purchase_report_col_date,
                    Strings.purchase_col_supplier,
                    Strings.purchase_col_amount
                };

                var dataRows = rows.Select(r => (IReadOnlyList<object>)new object[]
                {
                    r.ID,
                    r.Date.ToString("dd/MM/yyyy"),
                    r.Supplier,
                    r.Montant
                }).ToList();

                ExcelExportService.Export(saveDialog.FileName, headers, dataRows);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_details_export_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            var filtered = GetFilteredPurchases();
            if (filtered.Count == 0)
            {
                MessageBox.Show(Strings.purchase_nothing_print, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                var shop = await DatabaseService.GetShopInfoAsync();
                string title = Strings.purchase_detail_title;

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Achats_{uniqueId}.pdf");

                var items = await LoadInvoiceItemsAsync(filtered.Select(r => r.ID).ToList());

                await Task.Run(() =>
                {
                    var report = new Reports.PurchaseSummaryReport(items, shop,
                        () => Strings.purchase_detail_title,
                        () => string.Format(Strings.purchase_details_pdf_subtitle, items.Count, DateTime.Now));
                    Document.Create(report.Compose).GeneratePdf(path);
                });

                pnlLoading.Visibility = Visibility.Collapsed;

                var pdfViewer = new PdfViewerWindow(path, title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_details_print_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            var filtered = GetFilteredPurchases();
            if (filtered.Count == 0)
            {
                MessageBox.Show(Strings.purchase_nothing_export, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ExportToExcel(Strings.purchase_export_title, filtered);
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadPurchasesAsync();
        }

        private void DgvPurchases_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            BtnEdit_Click(sender, e);
        }

        private void Page_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.F2:
                    e.Handled = true;
                    BtnAdd_Click(sender, e);
                    break;
                case Key.F3:
                    if (_selectedInvoiceNo != null)
                    {
                        e.Handled = true;
                        BtnEdit_Click(sender, e);
                    }
                    break;
                case Key.F5:
                    e.Handled = true;
                    BtnRefresh_Click(sender, e);
                    break;
                case Key.F:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        txtSearch.Focus();
                        txtSearch.SelectAll();
                    }
                    break;
                case Key.E:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        BtnExport_Click(sender, e);
                    }
                    break;
                case Key.P:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        BtnPrint_Click(sender, e);
                    }
                    break;
                case Key.Delete:
                    if (_selectedInvoiceNo != null)
                    {
                        e.Handled = true;
                        BtnDelete_Click(sender, e);
                    }
                    break;
            }
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnOrderProducts_Click(object sender, RoutedEventArgs e)
        {
            int suppId = 0;
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow row && row.SupplierID > 0)
                suppId = row.SupplierID;
            else if (_currentSupplierId.HasValue)
                suppId = _currentSupplierId.Value;

            var mainWin = Window.GetWindow(this) as MainWindow;
            if (mainWin != null)
            {
                mainWin.OpenSupplierOrderTab(suppId);
            }
            else
            {
                var dlg = new SupplierOrderDialog(suppId)
                {
                    Owner = Window.GetWindow(this)
                };
                dlg.ShowDialog();
            }
        }
    }
}