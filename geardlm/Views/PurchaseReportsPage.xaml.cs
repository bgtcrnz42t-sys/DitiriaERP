using FirebirdSql.Data.FirebirdClient;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;
using PdfiumViewer;
using QuestPDF.Fluent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class PurchaseReportsPage : Page, IRefreshableTab
    {
        private const int PageSize = 200;
        private ObservableCollection<PurchaseSummaryRow> _reports = new();
        private List<string> _allInvoiceIds = new();
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;

        private class PurchaseInvoicePreviewContext
        {
            public int SupplierId { get; set; }
            public string SupplierName { get; set; } = "";
            public string InvoiceNo { get; set; } = "";
            public decimal Total { get; set; }
            public decimal Paid { get; set; }
            public decimal Remaining { get; set; }
            public bool HasSupplier => !string.IsNullOrWhiteSpace(SupplierName);
        }

        private PurchaseInvoicePreviewContext? _currentPurchaseContext = null;
        private bool _isLoading;
        private bool _isLoadingMore;
        private bool _isUnloaded;
        private int _currentPage;
        private int _totalCount;
        private int _loadGeneration;
        private string _currentSearch = "";
        private int _currentSupplierId;
        private string _currentStatusFilter = "All";
        private List<PurchaseSummaryRow> _allFilteredRows = new();
        private List<EntityPickerDialog.EntityItem> _supplierItems = new();
        private DateTime _currentFrom;
        private DateTime _currentTo;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public PurchaseReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            dgvPurchases.ItemsSource = _reports;

            // Initialize DatePickers
            dpFrom.SelectedDate = DateTime.Now.AddMonths(-1);
            dpFrom.DisplayDateEnd = DateTime.Today;
            dpTo.SelectedDate = DateTime.Now;
            dpTo.DisplayDateEnd = DateTime.Today;
            EnforceDateConstraints();

            this.Loaded += PurchaseReportsPage_Loaded;
            this.Unloaded += PurchaseReportsPage_Unloaded;
        }

        private async void PurchaseReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            if (dpFrom.SelectedDate == null) dpFrom.SelectedDate = DateTime.Now.AddMonths(-1);
            if (dpTo.SelectedDate == null) dpTo.SelectedDate = DateTime.Now;

            dpFrom.SelectedDateChanged += OnDateChanged;
            dpTo.SelectedDateChanged += OnDateChanged;

            await LoadSuppliersAsync();
            await LoadReportDataAsync();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
        }

        private void PurchaseReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= PurchaseReportsPage_Loaded;
            _isUnloaded = true;
            dpFrom.SelectedDateChanged -= OnDateChanged;
            dpTo.SelectedDateChanged -= OnDateChanged;
            if (_currentPdfDocument != null)
            {
                pdfRenderer.Document = null;
                _currentPdfDocument.Dispose();
                _currentPdfDocument = null;
            }
            if (_currentPdfPath != null && File.Exists(_currentPdfPath))
            {
                try { File.Delete(_currentPdfPath); } catch { }
                _currentPdfPath = null;
            }
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _loadLock?.Dispose();
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded || _isUnloaded) return;
            string? selId = (dgvPurchases.SelectedItem as PurchaseSummaryRow)?.ID;
            await LoadReportDataAsync();
            if (!string.IsNullOrEmpty(selId))
            {
                var match = _reports.FirstOrDefault(r => r.ID == selId);
                if (match != null)
                {
                    dgvPurchases.SelectedItem = match;
                }
            }
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private async Task LoadSuppliersAsync()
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
                _currentSupplierId = 0;
                lblSelectedSupplier.Text = Strings.all;
            }
            catch { }
        }

        private async void BtnPickSupplier_Click(object sender, RoutedEventArgs e)
        {
            if (_supplierItems.Count == 0)
                await LoadSuppliersAsync();

            var dlg = new EntityPickerDialog(
                Strings.supplier_picker_title,
                _supplierItems,
                Strings.supplier_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.supplier_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                allowAll: true,
                allLabel: Strings.all)
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                _currentSupplierId = dlg.SelectedItem.Id;
                lblSelectedSupplier.Text = dlg.SelectedItem.Name;
                await LoadReportDataAsync();
            }
        }

        private async void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            await LoadReportDataAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadReportDataAsync();
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow selectedRow)
            {
                await ExportInvoiceToExcelAsync(selectedRow.ID);
                return;
            }

            if (_reports.Count == 0)
            {
                MessageBox.Show(Strings.purchase_report_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;

                var invoiceNumbers = _allInvoiceIds;
                string sql = @"
                    SELECT a.Designation, a.Reference, a.Marque, a.Unit, a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category
                    FROM Achats a 
                    LEFT JOIN Stock s ON a.Reference = s.Reference
                    WHERE a.N_Facture IN ('" + string.Join("','", invoiceNumbers) + "')";

                DataTable dt = await DatabaseService.QueryAsync(sql);

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_purchase_price, typeof(decimal));
                excelDt.Columns.Add(Strings.report_col_qty, typeof(decimal));
                excelDt.Columns.Add(Strings.purchase_report_col_date, typeof(string));

                foreach (DataRow r in dt.Rows)
                {
                    excelDt.Rows.Add(
                        ToStr(r["Reference"]),
                        ToStr(r["Designation"]),
                        ToStr(r["Marque"]),
                        ToStr(r["Unit"]),
                        ToStr(r["Code_barres"]),
                        ToStr(r["Category"]),
                        ToDec(r["Prix_Achat"]),
                        ToDec(r["Quant"]),
                        ToDateTime(r["Date_Achat"]).ToString("dd/MM/yyyy"));
                }

                string path = ExcelExportService.CreateTempPath("Rapport_Achats");
                ExcelExportService.Export(path, excelDt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async Task ExportInvoiceToExcelAsync(string invoiceNumber)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;

                string sql = @"
                    SELECT a.Designation, a.Reference, a.Marque, a.Unit, a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category
                    FROM Achats a 
                    LEFT JOIN Stock s ON a.Reference = s.Reference
                    WHERE a.N_Facture = @inv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_purchase_price, typeof(decimal));
                excelDt.Columns.Add(Strings.report_col_qty, typeof(decimal));
                excelDt.Columns.Add(Strings.purchase_report_col_date, typeof(string));

                foreach (DataRow r in dt.Rows)
                {
                    excelDt.Rows.Add(
                        ToStr(r["Reference"]),
                        ToStr(r["Designation"]),
                        ToStr(r["Marque"]),
                        ToStr(r["Unit"]),
                        ToStr(r["Code_barres"]),
                        ToStr(r["Category"]),
                        ToDec(r["Prix_Achat"]),
                        ToDec(r["Quant"]),
                        ToDateTime(r["Date_Achat"]).ToString("dd/MM/yyyy"));
                }

                string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                string path = ExcelExportService.CreateTempPath("Facture_Achat_" + safeInv);
                ExcelExportService.Export(path, excelDt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnDeleteInvoice_Click(object sender, RoutedEventArgs e)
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

                // Log each deleted row in SystemLogs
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

                _reports.Remove(row);
                await LoadReportDataAsync();
                MessageBox.Show(Strings.purchase_report_deleted_success, Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_delete_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            if (txtSearchHint != null) txtSearchHint.Visibility = Visibility.Visible;
            if (btnClearSearch != null) btnClearSearch.Visibility = Visibility.Collapsed;
            await LoadReportDataAsync();
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            try { await Task.Delay(200, token); } catch (TaskCanceledException) { return; }
            await LoadReportDataAsync();
        }

        private async void OnDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            EnforceDateConstraints();
            await LoadReportDataAsync();
        }

        private async void CbPaymentStatus_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cbPaymentStatus?.SelectedItem is ComboBoxItem item)
                _currentStatusFilter = item.Tag?.ToString() ?? "All";
            else
                _currentStatusFilter = "All";
            if (!IsLoaded) return;
            await LoadReportDataAsync();
        }

        private void EnforceDateConstraints()
        {
            if (dpFrom != null && dpTo != null && dpFrom.SelectedDate.HasValue)
            {
                dpTo.DisplayDateStart = dpFrom.SelectedDate;
                if (dpTo.SelectedDate.HasValue && dpTo.SelectedDate.Value < dpFrom.SelectedDate.Value)
                    dpTo.SelectedDate = dpFrom.SelectedDate;
            }
        }

        private async Task LoadReportDataAsync()
        {
            if (_isUnloaded) return;
            if (txtSearch == null || dgvPurchases == null || dpFrom == null || dpTo == null) return;

            if (dpFrom.SelectedDate.HasValue && dpTo.SelectedDate.HasValue && dpFrom.SelectedDate.Value > dpTo.SelectedDate.Value)
                return;

            _currentSearch = txtSearch.Text.Trim();
            _currentFrom = dpFrom.SelectedDate ?? DateTime.Now.AddMonths(-1);
            _currentTo = dpTo.SelectedDate ?? DateTime.Now;

            await LoadPageAsync(0);
        }

        private async Task LoadPageAsync(int page, bool append = false)
        {
            int generation = ++_loadGeneration;
            await _loadLock.WaitAsync();
            try
            {
                if (_isUnloaded) return;
                _isLoading = !append || _reports.Count == 0;
                if (append) _isLoadingMore = true;
                UpdateLoadingState();
                if (txtSearch == null || dgvPurchases == null || dpFrom == null || dpTo == null) return;

                string search = _currentSearch;
                int selectedSupplierId = _currentSupplierId;
                DateTime fromDate = _currentFrom;
                DateTime toDateExclusive = _currentTo.Date.AddDays(1);
                DateTime displayTo = _currentTo;

                bool hasSupplier = selectedSupplierId > 0;
                bool hasSearch = !string.IsNullOrEmpty(search);

                string where = "ad.Date_Achat >= @from AND ad.Date_Achat < @to";
                if (hasSupplier)
                    where += " AND ad.ID_Fournisseurs = @sup";
                if (hasSearch)
                    where += " AND (UPPER(ad.N_Facture) LIKE UPPER(@search) OR UPPER(f.Nom) LIKE UPPER(@search))";

                FbParameter[] BuildParms()
                {
                    var list = new List<FbParameter>
                    {
                        new FbParameter("@from", fromDate),
                        new FbParameter("@to", toDateExclusive)
                    };
                    if (hasSupplier) list.Add(new FbParameter("@sup", selectedSupplierId));
                    if (hasSearch) list.Add(new FbParameter("@search", "%" + search + "%"));
                    return list.ToArray();
                }

                if (!append)
                {
                    _reports.Clear();
                    _currentPage = 0;
                    _allInvoiceIds.Clear();
                    _allFilteredRows.Clear();

                    DataTable allDt;
                    try
                    {
                        string allSql = $@"SELECT
                            ad.N_Facture as ID,
                            ad.Date_Achat as DateStr,
                            f.Nom as Supplier,
                            ad.Montant as Montant,
                            COALESCE(ad.ID_Fournisseurs, 0) as SupplierID,
                            COALESCE(ad.Statut_Dette, 1) as StatutDette,
                            ad.CYCLE_ID as CycleId
                            FROM AchatDetails ad
                            LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                            WHERE {where}
                            ORDER BY ad.Date_Achat DESC, ad.N_Facture DESC";
                        allDt = await DatabaseService.QueryAsync(allSql, BuildParms());
                    }
                    catch
                    {
                        string allSql = $@"SELECT
                            ad.N_Facture as ID,
                            ad.Date_Achat as DateStr,
                            f.Nom as Supplier,
                            ad.Montant as Montant,
                            COALESCE(ad.ID_Fournisseurs, 0) as SupplierID
                            FROM AchatDetails ad
                            LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                            WHERE {where}
                            ORDER BY ad.Date_Achat DESC, ad.N_Facture DESC";
                        allDt = await DatabaseService.QueryAsync(allSql, BuildParms());
                    }
                    if (generation != _loadGeneration) return;

                    var supplierIds = new List<int>();
                    foreach (DataRow r in allDt.Rows)
                    {
                        int sid = r["SupplierID"] != DBNull.Value ? Convert.ToInt32(r["SupplierID"]) : 0;
                        if (sid > 0) supplierIds.Add(sid);
                    }

                    var openMap = await PaymentStatusService.ComputeInvoicePaymentMapAsync(isPurchase: true, supplierIds);
                    if (generation != _loadGeneration) return;

                    bool hasStatutCol = allDt.Columns.Contains("StatutDette");
                    bool hasCycleCol = allDt.Columns.Contains("CycleId");

                    foreach (DataRow r in allDt.Rows)
                    {
                        string invId = r["ID"]?.ToString() ?? "";
                        int sid = r["SupplierID"] != DBNull.Value ? Convert.ToInt32(r["SupplierID"]) : 0;
                        decimal montant = ToDec(r["Montant"]);
                        int statut = hasStatutCol && r["StatutDette"] != DBNull.Value ? Convert.ToInt32(r["StatutDette"]) : 1;
                        int? cycleId = hasCycleCol && r["CycleId"] != DBNull.Value ? Convert.ToInt32(r["CycleId"]) : null;

                        var info = PaymentStatusService.ResolveInvoicePaymentInfo(invId, sid, montant, statut, cycleId, openMap);
                        bool keep = _currentStatusFilter switch
                        {
                            "Paid" => info.State == InvoicePaymentState.Paid,
                            "Partial" => info.State == InvoicePaymentState.Partial,
                            "Unpaid" => info.State == InvoicePaymentState.Unpaid,
                            _ => true
                        };
                        if (!keep) continue;

                        _allFilteredRows.Add(new PurchaseSummaryRow
                        {
                            ID = invId,
                            Date = ToDateTime(r["DateStr"]),
                            Supplier = r["Supplier"]?.ToString() ?? "",
                            Montant = montant,
                            SupplierID = sid,
                            Paid = info.Paid,
                            Remaining = info.Remaining,
                            PaymentState = info.State,
                            StatusLabel = info.StatusLabel
                        });
                    }

                    _totalCount = _allFilteredRows.Count;
                    _allInvoiceIds = _allFilteredRows.Select(x => x.ID).ToList();
                    txtCount.Text = _totalCount.ToString();
                    txtTotalAmount.Text = string.Format(Strings.currency_format, _allFilteredRows.Sum(x => x.Montant));
                    if (txtTotalPaid != null) txtTotalPaid.Text = string.Format(Strings.currency_format, _allFilteredRows.Sum(x => x.Paid));
                    if (txtTotalRemaining != null) txtTotalRemaining.Text = string.Format(Strings.currency_format, _allFilteredRows.Sum(x => x.Remaining));
                    lblReportStatus.Text = string.Format(Strings.purchase_report_status_format, _totalCount, fromDate.ToString("dd/MM"), displayTo.ToString("dd/MM"));
                }

                int skip = page * PageSize;
                foreach (var row in _allFilteredRows.Skip(skip).Take(PageSize))
                    _reports.Add(row);

                if (!append)
                {
                    dgvPurchases.ItemsSource = null;
                    dgvPurchases.ItemsSource = _reports;
                }

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _reports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (generation != _loadGeneration) return;
                _currentPage = page;
            }
            catch (Exception ex)
            {
                if (generation == _loadGeneration)
                    MessageBox.Show(string.Format(Strings.purchase_report_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isLoading = false;
                _isLoadingMore = false;
                UpdateLoadingState();
                _loadLock.Release();
            }
        }

        private async void DgvPurchases_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isLoading || _isLoadingMore) return;
            if (e.VerticalChange <= 0) return;
            if (_allInvoiceIds.Count == 0 || _reports.Count >= _allInvoiceIds.Count) return;

            var sv = sender as ScrollViewer ?? FindScrollViewer(dgvPurchases);
            if (sv == null) return;
            if (sv.VerticalOffset >= sv.ScrollableHeight - 300)
                await LoadPageAsync(_currentPage + 1, append: true);
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            if (root is ScrollViewer sv) return sv;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private async void BtnPrintReport_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow selectedRow)
            {
                await ViewDetailedInvoiceInPageAsync(selectedRow.ID);
                return;
            }
            _currentPurchaseContext = null;
            var path = await BuildReportPdfAsync();
            if (path != null)
                DisplayPdfInPage(path);
        }

        private async void BtnPrintNow_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow selectedRow)
            {
                await PrintDetailedInvoiceAsync(selectedRow.ID);
                return;
            }
            var path = await BuildReportPdfAsync();
            if (path == null) return;
            var settings = PrintSettingsManager.GetSettings();
            if (settings.SkipPrintDialog && !string.IsNullOrEmpty(settings.DefaultPrinter))
            {
                await PrintDirectly(path, settings);
            }
            else
            {
                var pdfViewer = new PdfViewerWindow(path, Strings.print);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
        }

        private async Task<string?> BuildReportPdfAsync()
        {
            if (_reports.Count == 0)
            {
                MessageBox.Show(Strings.purchase_report_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    // Always print as summary report of current visible list
                    var invoiceNumbers = _allInvoiceIds;

                    string sql = @"
                        SELECT a.Designation, a.Reference, a.Marque, a.Unit, a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category
                        FROM Achats a 
                        LEFT JOIN Stock s ON a.Reference = s.Reference
                        WHERE a.N_Facture IN ('" + string.Join("','", invoiceNumbers) + "')";

                    DataTable dt = await DatabaseService.QueryAsync(sql);

                    var shop = await GetShopSettings();
                    var fromDate = dpFrom.SelectedDate;
                    var toDate = dpTo.SelectedDate;
                    var searchText = txtSearch.Text;

                    string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string path = Path.Combine(Path.GetTempPath(), $"Rapport_Achats_{uniqueId}.pdf");

                    await Task.Run(() =>
                    {
                        var items = dt.Rows.Cast<DataRow>()
                            .Select(r => new ProductPurchaseItem
                            {
                                Reference = ToStr(r["Reference"]),
                                Designation = ToStr(r["Designation"]),
                                Marque = ToStr(r["Marque"]),
                                Unit = ToStr(r["Unit"]),
                                CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                                Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                                Price = ToDec(r["Prix_Achat"]),
                                Qty = ToDec(r["Quant"]),
                                Date = ToDateTime(r["Date_Achat"])
                            })
                            .ToList();

                        var doc = new PurchaseSummaryReport(items, shop,
                            () => Strings.purchase_report_period_title,
                            () =>
                            {
                                var f = string.Format(Strings.purchase_report_period_footer, fromDate, toDate);
                                if (!string.IsNullOrEmpty(searchText))
                                    f += string.Format(Strings.purchase_report_filter_footer, searchText);
                                return f;
                            },
                            false);
                        doc.ShowInvoiceSummaryColumns = false;
                        doc.GeneratePdf(path);
                    });

                    return path;
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_report_error, ex.Message));
                return null;
            }
        }

        private async Task PrintDirectly(string pdfPath, DatabaseService.PrintSettings settings)
        {
            try
            {
                await Task.Run(() =>
                {
                    using (var doc = PdfDocument.Load(pdfPath))
                    {
                        using (var printDoc = doc.CreatePrintDocument())
                        {
                            printDoc.PrinterSettings.PrinterName = settings.DefaultPrinter;
                            printDoc.PrinterSettings.Copies = (short)settings.DefaultCopies;
                            printDoc.DefaultPageSettings.Color = settings.DefaultColor == "Color";

                            // Auto-detect thermal printer and apply thermal formatting
                            string printerLower = settings.DefaultPrinter.ToLower();
                            if (printerLower.Contains("thermal") || printerLower.Contains("pos") || printerLower.Contains("xprinter") || printerLower.Contains("80") || printerLower.Contains("receipt") || printerLower.Contains("58"))
                            {
                                PaperSize? thermalSize = null;
                                foreach (PaperSize size in printDoc.PrinterSettings.PaperSizes)
                                {
                                    string nameLower = size.PaperName.ToLower();
                                    if (nameLower.Contains("80") || nameLower.Contains("roll") || nameLower.Contains("receipt") || nameLower.Contains("ticket"))
                                    {
                                        thermalSize = size;
                                        break;
                                    }
                                }

                                if (thermalSize != null)
                                {
                                    printDoc.DefaultPageSettings.PaperSize = thermalSize;
                                }

                                printDoc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
                            }

                            printDoc.Print();
                        }
                    }

                    // Clean up temp file
                    try { File.Delete(pdfPath); } catch { }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_direct_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DisplayPdfInPage(string pdfPath)
        {
            try
            {
                // Nettoyer le document précédent s'il existe
                if (_currentPdfDocument != null)
                {
                    pdfRenderer.Document = null;
                    _currentPdfDocument.Dispose();
                    _currentPdfDocument = null;
                }

                // Supprimer l'ancien fichier s'il existe
                if (_currentPdfPath != null && File.Exists(_currentPdfPath))
                {
                    try { File.Delete(_currentPdfPath); } catch { }
                }

                // Charger le nouveau document
                if (File.Exists(pdfPath))
                {
                    _currentPdfDocument = PdfDocument.Load(pdfPath);
                    pdfRenderer.Document = _currentPdfDocument;
                    _currentPdfPath = pdfPath;

                    // Load printers
                    LoadPrinters();

                    // Update send button state
                    UpdateSendButtonState();

                    // Masquer les autres éléments et afficher le PDF
                    headerPanel.Visibility = Visibility.Collapsed;
                    filtersPanel.Visibility = Visibility.Collapsed;
                    dataGridPanel.Visibility = Visibility.Collapsed;
                    footerPanel.Visibility = Visibility.Collapsed;
                    pdfViewerPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_pdf_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnClosePdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Nettoyer le document
                if (_currentPdfDocument != null)
                {
                    pdfRenderer.Document = null;
                    _currentPdfDocument.Dispose();
                    _currentPdfDocument = null;
                }

                // Supprimer le fichier temporaire
                if (_currentPdfPath != null && File.Exists(_currentPdfPath))
                {
                    try { File.Delete(_currentPdfPath); } catch { }
                    _currentPdfPath = null;
                }

                _currentPurchaseContext = null;
                UpdateSendButtonState();

                // Masquer le panneau PDF et afficher les autres éléments
                pdfViewerPanel.Visibility = Visibility.Collapsed;
                headerPanel.Visibility = Visibility.Visible;
                filtersPanel.Visibility = Visibility.Visible;
                dataGridPanel.Visibility = Visibility.Visible;
                footerPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_pdf_close_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateSendButtonState()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(UpdateSendButtonState);
                return;
            }
            if (btnSendPreviewPdf == null) return;
            bool hasSupplier = _currentPurchaseContext != null && _currentPurchaseContext.HasSupplier;
            btnSendPreviewPdf.IsEnabled = hasSupplier;
            btnSendPreviewPdf.Opacity = hasSupplier ? 1.0 : 0.4;
            btnSendPreviewPdf.ToolTip = hasSupplier
                ? Strings.send_supplier_purchase_title
                : Strings.supplier_report_desc;
        }

        private async void BtnSendPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_currentPdfPath) || !File.Exists(_currentPdfPath)) return;
                if (_currentPurchaseContext == null || !_currentPurchaseContext.HasSupplier)
                {
                    MessageBox.Show(Strings.supplier_not_found, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var supp = await DatabaseService.GetSupplierForPurchaseInvoiceAsync(_currentPurchaseContext.InvoiceNo, _currentPurchaseContext.SupplierId, _currentPurchaseContext.SupplierName);

                var dlg = new SendSupplierDocDialog(
                    supplierId: supp?.SupplierId ?? _currentPurchaseContext.SupplierId,
                    supplierName: _currentPurchaseContext.SupplierName,
                    phone: supp?.Phone ?? "",
                    email: supp?.Email ?? "",
                    totalCredit: _currentPurchaseContext.Total,
                    versement: _currentPurchaseContext.Paid,
                    debt: _currentPurchaseContext.Remaining,
                    pdfPath: _currentPdfPath,
                    docNo: _currentPurchaseContext.InvoiceNo,
                    docType: SendSupplierDocDialog.SupplierDocType.PurchaseInvoice)
                {
                    Owner = Window.GetWindow(this)
                };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DgvPurchases_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool hasSelection = dgvPurchases.SelectedItem is PurchaseSummaryRow;
            btnViewDetails.IsEnabled = hasSelection;
        }

        private async Task PrintDetailedInvoiceAsync(string invoiceNumber)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    // Récupérer les données de la base de données (votre code est parfait ici)
                    string sql = @"SELECT a.N_Facture, a.Designation, a.Reference, a.Marque, a.Unit, f.Nom as SupplierName, f.NIF as SupplierNIF, f.ICE as SuppICE, f.RC as SuppRC, f.NIS as SuppNIS, a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category 
                       FROM Achats a 
                       LEFT JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs 
                       LEFT JOIN Stock s ON a.Reference = s.Reference
                       WHERE a.N_Facture = @inv";

                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    var invNo = invoiceNumber;

                    string timeStamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                    string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Achat_{safeInv}_{timeStamp}.pdf");

                    decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                    var debt = await DatabaseService.GetInvoiceDebtAsync("AchatDetails", invoiceNumber);
                    if (debt.HasValue)
                    {
                        ancienCredit = debt.Value.AncienCredit;
                        montantPaye = debt.Value.MontantPaye;
                        creditApres = debt.Value.CreditApres;
                        montantRestant = debt.Value.MontantRestant;
                    }

                    await Task.Run(() =>
                    {
                        var items = new List<ProductPurchaseItem>();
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
                                Supplier = ToStr(r["SupplierName"]),
                                SupplierNIF = dt.Columns.Contains("SupplierNIF") ? ToStr(r["SupplierNIF"]) : "",
                                SuppICE = dt.Columns.Contains("SuppICE") ? ToStr(r["SuppICE"]) : "",
                                SuppRC = dt.Columns.Contains("SuppRC") ? ToStr(r["SuppRC"]) : "",
                                SuppNIS = dt.Columns.Contains("SuppNIS") ? ToStr(r["SuppNIS"]) : "",
                                Qty = ToDec(r["Quant"]),
                                Price = ToDec(r["Prix_Achat"]),
                                Date = ToDateTime(r["Date_Achat"]),
                                AncienCredit = ancienCredit,
                                MontantPaye = montantPaye,
                                CreditApres = creditApres,
                                MontantRestant = montantRestant
                            });
                        }

                        var doc = new PurchaseSummaryReport(items, shop,
                            () => Strings.purchase_report_invoice_detail_title,
                            () => string.Format(Strings.purchase_report_invoice_no_format, invNo),
                            true);
                        doc.ShowDebtSummary = true;
                        doc.GeneratePdf(path);
                    });

                    // Check if direct print is enabled
                    var printSettings = PrintSettingsManager.GetSettings();
                    if (printSettings.SkipPrintDialog && !string.IsNullOrEmpty(printSettings.DefaultPrinter))
                    {
                        await PrintDirectly(path, printSettings);
                    }
                    else
                    {
                        // Ouvrir le visualiseur
                        var pdfViewer = new PdfViewerWindow(path, string.Format(Strings.purchase_report_invoice_no_format, invoiceNumber));
                        pdfViewer.Owner = Window.GetWindow(this);
                        pdfViewer.ShowDialog();
                    }
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_pdf_generate_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }

        }

        private async Task<ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private async Task ViewDetailedInvoiceInPageAsync(string invoiceNumber)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    string sql = @"SELECT a.N_Facture, a.Designation, a.Reference, a.Marque, a.Unit, f.Nom as SupplierName, f.NIF as SupplierNIF, f.ICE as SuppICE, f.RC as SuppRC, f.NIS as SuppNIS, a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category 
                       FROM Achats a 
                       LEFT JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs 
                       LEFT JOIN Stock s ON a.Reference = s.Reference
                       WHERE a.N_Facture = @inv";

                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    var invNo = invoiceNumber;

                    string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Achat_{safeInv}_{DateTime.Now:yyyyMMddHHmmss}.pdf");

                    decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                    var debt = await DatabaseService.GetInvoiceDebtAsync("AchatDetails", invoiceNumber);
                    if (debt.HasValue)
                    {
                        ancienCredit = debt.Value.AncienCredit;
                        montantPaye = debt.Value.MontantPaye;
                        creditApres = debt.Value.CreditApres;
                        montantRestant = debt.Value.MontantRestant;
                    }

                    await Task.Run(() =>
                    {
                        var items = new List<ProductPurchaseItem>();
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
                                Supplier = ToStr(r["SupplierName"]),
                                SupplierNIF = dt.Columns.Contains("SupplierNIF") ? ToStr(r["SupplierNIF"]) : "",
                                SuppICE = dt.Columns.Contains("SuppICE") ? ToStr(r["SuppICE"]) : "",
                                SuppRC = dt.Columns.Contains("SuppRC") ? ToStr(r["SuppRC"]) : "",
                                SuppNIS = dt.Columns.Contains("SuppNIS") ? ToStr(r["SuppNIS"]) : "",
                                Qty = ToDec(r["Quant"]),
                                Price = ToDec(r["Prix_Achat"]),
                                Date = ToDateTime(r["Date_Achat"]),
                                AncienCredit = ancienCredit,
                                MontantPaye = montantPaye,
                                CreditApres = creditApres,
                                MontantRestant = montantRestant
                            });
                        }

                        var doc = new PurchaseSummaryReport(items, shop,
                            () => Strings.purchase_report_invoice_detail_title,
                            () => string.Format(Strings.purchase_report_invoice_no_format, invNo),
                            true);
                        doc.ShowDebtSummary = true;
                        doc.GeneratePdf(path);
                    });

                    string suppName = "";
                    if (dt.Rows.Count > 0 && dt.Columns.Contains("SupplierName"))
                        suppName = ToStr(dt.Rows[0]["SupplierName"]);

                    _currentPurchaseContext = new PurchaseInvoicePreviewContext
                    {
                        InvoiceNo = invoiceNumber,
                        SupplierName = suppName,
                        Total = dt.Rows.Cast<DataRow>().Sum(r => ToDec(r["Quant"]) * ToDec(r["Prix_Achat"])),
                        Paid = montantPaye,
                        Remaining = montantRestant
                    };

                    DisplayPdfInPage(path);
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.purchase_report_invoice_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
        }
        private async void BtnViewDetails_Click(object sender, RoutedEventArgs e)
        {
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow row)
                await ShowPurchaseDetailsAsync(row);
        }

        private void DgvPurchases_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgvPurchases.SelectedItem is PurchaseSummaryRow row)
                _ = ShowPurchaseDetailsAsync(row);
        }

        private async Task ShowPurchaseDetailsAsync(PurchaseSummaryRow row)
        {
            var dialog = new PurchaseDialog(row.ID);
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                await LoadReportDataAsync();
            }
        }

        private void BtnPrintPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentPdfPath) && File.Exists(_currentPdfPath))
            {
                var pdfViewer = new PdfViewerWindow(_currentPdfPath, Strings.purchase_report_print_title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
        }

        private void BtnMinusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (txtCopies != null && int.TryParse(txtCopies.Text, out int copies))
            {
                if (copies > 1)
                    txtCopies.Text = (copies - 1).ToString();
            }
        }

        private void BtnPlusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (txtCopies != null && int.TryParse(txtCopies.Text, out int copies))
            {
                txtCopies.Text = (copies + 1).ToString();
            }
        }

        private void LoadPrinters()
        {
            try
            {
                cbPrinters.Items.Clear();
                foreach (string printer in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                {
                    cbPrinters.Items.Add(printer);
                }

                // Select default printer
                System.Drawing.Printing.PrinterSettings settings = new System.Drawing.Printing.PrinterSettings();
                string defaultPrinter = settings.PrinterName;
                if (cbPrinters.Items.Contains(defaultPrinter))
                {
                    cbPrinters.SelectedItem = defaultPrinter;
                }
                else if (cbPrinters.Items.Count > 0)
                {
                    cbPrinters.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_printer_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Helper Conversion Methods
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString()!.Trim();
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static DateTime ToDateTime(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.MinValue;
            if (v is DateTime dt) return dt;
            string s = v.ToString()?.Trim() ?? "";
            int spaceIdx = s.LastIndexOf(' ');
            if (spaceIdx > 19 && s.IndexOf(':') > 0)
                s = s.Substring(0, spaceIdx);
            if (DateTime.TryParse(s, out DateTime res)) return res;
            return DateTime.MinValue;
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnOrderProducts_Click(object sender, RoutedEventArgs e)
        {
            int suppId = _currentSupplierId;
            if (suppId <= 0 && dgvPurchases?.SelectedItem is PurchaseSummaryRow row && row.SupplierID > 0)
                suppId = row.SupplierID;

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
