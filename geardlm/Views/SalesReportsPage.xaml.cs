using Nexus.Resources;
using Nexus.Services;
using FirebirdSql.Data.FirebirdClient;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Reports;
using QuestPDF.Fluent;
using System.Drawing.Printing;
using PdfiumViewer;

namespace Nexus.Views
{
    public partial class SalesReportsPage : Page, IRefreshableTab
    {
        private const int PageSize = 200;
        private ObservableCollection<SaleSummaryRowUI> _reports = new();
        private List<string> _allInvoiceIds = new();
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private PdfViewerWindow.SaleInvoiceContext? _currentSaleInvoiceContext = null;
        private bool _isLoading;
        private bool _isLoadingMore;
        private bool _isUnloaded;
        private int _currentPage;
        private int _totalCount;
        private int _loadGeneration;
        private string _currentSearch = "";
        private int _currentClientId;
        private string _currentStatusFilter = "All";
        private List<SaleSummaryRowUI> _allFilteredRows = new();
        private List<EntityPickerDialog.EntityItem> _clientItems = new();
        private DateTime _currentFrom;
        private DateTime _currentTo;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public SalesReportsPage()
        {
            InitializeComponent();
            System.Windows.FlowDirection dir = System.Windows.FlowDirection.LeftToRight;
            Enum.TryParse<System.Windows.FlowDirection>(Strings.app_flow_direction, out dir);
            FlowDirection = dir;
            dgvSales.ItemsSource = _reports;
            
            // Initialize DatePickers
            dpFrom.SelectedDate = DateTime.Now.AddMonths(-1);
            dpFrom.DisplayDateEnd = DateTime.Today;
            dpTo.SelectedDate = DateTime.Now;
            dpTo.DisplayDateEnd = DateTime.Today;
            EnforceDateConstraints();
            
            this.Loaded += SalesReportsPage_Loaded;
            this.Unloaded += SalesReportsPage_Unloaded;
        }

        private async void SalesReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            if (dpFrom.SelectedDate == null) dpFrom.SelectedDate = DateTime.Now.AddMonths(-1);
            if (dpTo.SelectedDate == null) dpTo.SelectedDate = DateTime.Now;

            await LoadClientsAsync();

            dpFrom.SelectedDateChanged += OnDateChanged;
            dpTo.SelectedDateChanged += OnDateChanged;

            await LoadReportDataAsync();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
        }

        private void DgvSales_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool hasSelection = dgvSales.SelectedItem is SaleSummaryRowUI;
            btnViewDetails.IsEnabled = hasSelection;
        }

        private void SalesReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= SalesReportsPage_Loaded;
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
            string? selId = (dgvSales.SelectedItem as SaleSummaryRowUI)?.ID;
            await LoadReportDataAsync();
            if (!string.IsNullOrEmpty(selId))
            {
                var match = _reports.FirstOrDefault(r => r.ID == selId);
                if (match != null)
                {
                    dgvSales.SelectedItem = match;
                }
            }
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }


        private async Task LoadClientsAsync()
        {
            try
            {
                if (lblSelectedClient == null) return;

                DataTable dt = await DatabaseService.QueryAsync("SELECT ID_Client, Nom_Client, Telephone FROM Clients WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom_Client");
                _clientItems = new List<EntityPickerDialog.EntityItem>();
                foreach (DataRow r in dt.Rows)
                {
                    _clientItems.Add(new EntityPickerDialog.EntityItem
                    {
                        Id = Convert.ToInt32(r["ID_Client"]),
                        Name = r["Nom_Client"].ToString() ?? "",
                        Detail = dt.Columns.Contains("Telephone") ? (r["Telephone"] == DBNull.Value ? "" : r["Telephone"].ToString() ?? "") : ""
                    });
                }
                _clientItems.Add(new EntityPickerDialog.EntityItem
                {
                    Id = -1,
                    Name = Strings.sales_report_client_none,
                    Detail = ""
                });
                _currentClientId = 0;
                lblSelectedClient.Text = Strings.report_filter_all;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.sales_report_error_load_clients, ex.Message));
            }
        }

        private async void BtnPickClient_Click(object sender, RoutedEventArgs e)
        {
            if (_clientItems.Count == 0)
                await LoadClientsAsync();

            var dlg = new EntityPickerDialog(
                Strings.wholesale_customer_picker_title,
                _clientItems,
                Strings.wholesale_customer_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.wholesale_customer_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                allowAll: true,
                allLabel: Strings.report_filter_all)
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                _currentClientId = dlg.SelectedItem.Id;
                lblSelectedClient.Text = dlg.SelectedItem.Name;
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
            if (dgvSales.SelectedItem is SaleSummaryRowUI selectedRow)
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
                string formattedInvoices = string.Join("','", invoiceNumbers.Select(id => id.Replace("'", "''")));
                string sql = $@"SELECT vg.N_Facture, vg.Designation, vg.Reference, vg.Marque, vg.Unit, vg.Quant, vg.Prix_Gros, vg.Date_Vente, s.Code_barres, s.Category
                   FROM VentesG vg
                   LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                   WHERE vg.N_Facture IN ('{formattedInvoices}')";

                DataTable dt = await DatabaseService.QueryAsync(sql);

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_wholesale_price, typeof(decimal));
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
                        ToDec(r["Prix_Gros"]),
                        ToDec(r["Quant"]),
                        ToDateTime(r["Date_Vente"]).ToString("dd/MM/yyyy"));
                }

                string path = ExcelExportService.CreateTempPath("Rapport_Ventes");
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

                bool hasDiscCols = await SalesService.HasVentesGDiscountColumnsAsync();
                string discSelect = hasDiscCols ? ", vg.Prix_Catalogue, vg.Remise_Pct" : "";
                string sql = $@"SELECT vg.N_Facture, vg.Designation, vg.Reference, vg.Marque, vg.Unit, vg.Quant, vg.Prix_Gros, vg.Date_Vente, s.Code_barres, s.Category{discSelect}
                   FROM VentesG vg
                   LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                   WHERE vg.N_Facture = @inv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                if (hasDiscCols)
                {
                    excelDt.Columns.Add(Strings.rpt_orig_price, typeof(decimal));
                    excelDt.Columns.Add(Strings.rpt_discount_pct, typeof(decimal));
                }
                excelDt.Columns.Add(Strings.stock_col_wholesale_price, typeof(decimal));
                excelDt.Columns.Add(Strings.report_col_qty, typeof(decimal));
                excelDt.Columns.Add(Strings.purchase_report_col_date, typeof(string));

                foreach (DataRow r in dt.Rows)
                {
                    if (hasDiscCols)
                    {
                        excelDt.Rows.Add(
                            ToStr(r["Reference"]),
                            ToStr(r["Designation"]),
                            ToStr(r["Marque"]),
                            ToStr(r["Unit"]),
                            ToStr(r["Code_barres"]),
                            ToStr(r["Category"]),
                            ToColDec(dt, r, "PRIX_CATALOGUE", ToDec(r["Prix_Gros"])),
                            ToColDec(dt, r, "REMISE_PCT", 0m),
                            ToDec(r["Prix_Gros"]),
                            ToDec(r["Quant"]),
                            ToDateTime(r["Date_Vente"]).ToString("dd/MM/yyyy"));
                    }
                    else
                    {
                        excelDt.Rows.Add(
                            ToStr(r["Reference"]),
                            ToStr(r["Designation"]),
                            ToStr(r["Marque"]),
                            ToStr(r["Unit"]),
                            ToStr(r["Code_barres"]),
                            ToStr(r["Category"]),
                            ToDec(r["Prix_Gros"]),
                            ToDec(r["Quant"]),
                            ToDateTime(r["Date_Vente"]).ToString("dd/MM/yyyy"));
                    }
                }

                string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                string path = ExcelExportService.CreateTempPath("Facture_Vente_" + safeInv);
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
            if (dgvSales.SelectedItem is not SaleSummaryRowUI row)
            {
                MessageBox.Show(Strings.purchase_report_select_invoice, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                string.Format(Strings.sales_report_confirm_delete, row.ID, row.Client, row.Montant) +
                "\n\n" + Strings.sales_report_delete_details,
                Strings.purchase_report_delete_title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                DataTable dtDetails = await DatabaseService.QueryAsync(
                    "SELECT ID_Detail FROM VenteDetails WHERE N_Facture = @id",
                    new[] { new FbParameter("@id", row.ID) });

                List<int> detailIds = new List<int>();
                foreach (DataRow dr in dtDetails.Rows)
                    detailIds.Add(Convert.ToInt32(dr["ID_Detail"]));

                await DatabaseService.ExecuteAsync(
                    "DELETE FROM VenteDetails WHERE N_Facture = @id",
                    new[] { new FbParameter("@id", row.ID) });

                string invNo = row.ID;
                foreach (int detailId in detailIds)
                {
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)",
                        new[] {
                            new FbParameter("@table", "VenteDetails"),
                            new FbParameter("@op", "DELETE"),
                            new FbParameter("@affId", detailId),
                            new FbParameter("@newVal", invNo),
                            new FbParameter("@userId", UserSession.UserID)
                        });
                }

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
            if (txtSearch == null || dgvSales == null || dpFrom == null || dpTo == null) return;

            EnforceDateConstraints();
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
if (txtSearch == null || dgvSales == null || dpFrom == null || dpTo == null) return;

                string search = _currentSearch;
                int selectedClientId = _currentClientId;
                DateTime fromDate = _currentFrom;
                DateTime toDateExclusive = _currentTo.Date.AddDays(1);
                DateTime displayTo = _currentTo;

                bool hasClient = selectedClientId > 0;
                bool filterNoClient = selectedClientId == -1;
                bool hasSearch = !string.IsNullOrEmpty(search);

                string where = "vd.Date_Vente >= @from AND vd.Date_Vente < @to";
                if (filterNoClient)
                    where += " AND vd.ID_Client IS NULL";
                else if (hasClient)
                    where += " AND vd.ID_Client = @client";
                if (hasSearch)
                    where += " AND (UPPER(vd.N_Facture) LIKE UPPER(@search) OR UPPER(c.Nom_Client) LIKE UPPER(@search))";

                FbParameter[] BuildParms()
                {
                    var list = new List<FbParameter>
                    {
                        new FbParameter("@from", fromDate),
                        new FbParameter("@to", toDateExclusive)
                    };
                    if (hasClient) list.Add(new FbParameter("@client", selectedClientId));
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
                            vd.N_Facture as ID,
                            vd.Date_Vente as SaleDate,
                            c.Nom_Client as ClientName,
                            vd.Montant as Montant,
                            COALESCE(vd.ID_Client, 0) as ClientID,
                            COALESCE(vd.Statut_Dette, 1) as StatutDette,
                            vd.CYCLE_ID as CycleId
                            FROM VenteDetails vd
                            LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                            WHERE {where}
                            ORDER BY vd.Date_Vente DESC, vd.N_Facture DESC";
                        allDt = await DatabaseService.QueryAsync(allSql, BuildParms());
                    }
                    catch
                    {
                        string allSql = $@"SELECT
                            vd.N_Facture as ID,
                            vd.Date_Vente as SaleDate,
                            c.Nom_Client as ClientName,
                            vd.Montant as Montant,
                            COALESCE(vd.ID_Client, 0) as ClientID
                            FROM VenteDetails vd
                            LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                            WHERE {where}
                            ORDER BY vd.Date_Vente DESC, vd.N_Facture DESC";
                        allDt = await DatabaseService.QueryAsync(allSql, BuildParms());
                    }
                    if (generation != _loadGeneration) return;

                    var clientIds = new List<int>();
                    foreach (DataRow r in allDt.Rows)
                    {
                        int cid = r["ClientID"] != DBNull.Value ? Convert.ToInt32(r["ClientID"]) : 0;
                        if (cid > 0) clientIds.Add(cid);
                    }

                    var openMap = await PaymentStatusService.ComputeInvoicePaymentMapAsync(isPurchase: false, clientIds);
                    if (generation != _loadGeneration) return;

                    bool hasStatutCol = allDt.Columns.Contains("StatutDette");
                    bool hasCycleCol = allDt.Columns.Contains("CycleId");

                    foreach (DataRow r in allDt.Rows)
                    {
                        string invId = r["ID"]?.ToString() ?? "";
                        int cid = r["ClientID"] != DBNull.Value ? Convert.ToInt32(r["ClientID"]) : 0;
                        decimal montant = ToDec(r["Montant"]);
                        int statut = hasStatutCol && r["StatutDette"] != DBNull.Value ? Convert.ToInt32(r["StatutDette"]) : 1;
                        int? cycleId = hasCycleCol && r["CycleId"] != DBNull.Value ? Convert.ToInt32(r["CycleId"]) : null;

                        var info = PaymentStatusService.ResolveInvoicePaymentInfo(invId, cid, montant, statut, cycleId, openMap);
                        bool keep = _currentStatusFilter switch
                        {
                            "Paid" => info.State == InvoicePaymentState.Paid,
                            "Partial" => info.State == InvoicePaymentState.Partial,
                            "Unpaid" => info.State == InvoicePaymentState.Unpaid,
                            _ => true
                        };
                        if (!keep) continue;

                        _allFilteredRows.Add(new SaleSummaryRowUI
                        {
                            ID = invId,
                            Date = ToDateTime(r["SaleDate"]),
                            Client = string.IsNullOrEmpty(ToStr(r["ClientName"])) ? Strings.report_sale_no_customer : ToStr(r["ClientName"]),
                            Type = Strings.report_type_wholesale,
                            Montant = montant,
                            ClientID = cid,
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
                    lblReportStatus.Text = string.Format(Strings.sales_report_status_format, _totalCount, fromDate, displayTo);
                }

                int skip = page * PageSize;
                foreach (var row in _allFilteredRows.Skip(skip).Take(PageSize))
                    _reports.Add(row);

                if (!append)
                {
                    dgvSales.ItemsSource = null;
                    dgvSales.ItemsSource = _reports;
                }

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _reports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (generation != _loadGeneration) return;
                _currentPage = page;
            }
            catch (Exception ex)
            {
                if (generation == _loadGeneration)
                    MessageBox.Show(string.Format(Strings.sales_report_error_load_data, ex.Message));
            }
            finally
            {
                _isLoading = false;
                _isLoadingMore = false;
                UpdateLoadingState();
                _loadLock.Release();
            }
        }

        private async void DgvSales_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isLoading || _isLoadingMore) return;
            if (e.VerticalChange <= 0) return;
            if (_allInvoiceIds.Count == 0 || _reports.Count >= _allInvoiceIds.Count) return;

            var sv = sender as ScrollViewer ?? FindScrollViewer(dgvSales);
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
                    var invoiceNumbers = _allInvoiceIds;

                    string formattedInvoices = string.Join("','", invoiceNumbers.Select(id => id.Replace("'", "''")));
                    string sql = $@"SELECT vg.N_Facture, vg.Designation, vg.Reference, vg.Marque, vg.Unit, vg.Quant, vg.Prix_Gros, vg.Date_Vente, s.Code_barres, s.Category
                       FROM VentesG vg
                       LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                       WHERE vg.N_Facture IN ('{formattedInvoices}')";

                    DataTable dt = await DatabaseService.QueryAsync(sql);

                    var shop = await GetShopSettings();
                    var fromDate = dpFrom.SelectedDate;
                    var toDate = dpTo.SelectedDate;
                    var searchText = txtSearch.Text;

                    string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string path = Path.Combine(Path.GetTempPath(), $"Rapport_Ventes_{uniqueId}.pdf");

                    await Task.Run(() =>
                    {
                        var items = dt.Rows.Cast<DataRow>()
                            .Select(r => new WholesaleSaleItem
                            {
                                Reference = ToStr(r["Reference"]),
                                Designation = ToStr(r["Designation"]),
                                Marque = ToStr(r["Marque"]),
                                Unit = ToStr(r["Unit"]),
                                CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                                Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                                Price = ToDec(r["Prix_Gros"]),
                                Qty = ToDec(r["Quant"]),
                                Date = ToDateTime(r["Date_Vente"])
                            })
                            .ToList();

                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.sales_report_title,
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
                MessageBox.Show(string.Format(Strings.purchase_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
        }

        private async void BtnPrintReport_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI selectedRow)
            {
                await ViewSpecificInvoiceInPageAsync(selectedRow.ID);
                return;
            }
            var path = await BuildReportPdfAsync();
            if (path != null)
                DisplayPdfInPage(path);
        }

        private async void BtnPrintNow_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI selectedRow)
            {
                await PrintSpecificInvoiceAsync(selectedRow.ID);
                return;
            }
            var path = await BuildReportPdfAsync();
            if (path == null) return;
            await PrintReportPdfAsync(path);
        }

        private async Task PrintReportPdfAsync(string path)
        {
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
                // Nettoyer le document pr�c�dent s'il existe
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

                    // Charger la liste des imprimantes
                    LoadPrinters();

                    // Update send button state (only enabled when previewing an invoice with a customer)
                    UpdateSendButtonState();

                    // Masquer les autres �l�ments et afficher le PDF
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
                _currentSaleInvoiceContext = null;
                UpdateSendButtonState();

                // Masquer le panneau PDF et afficher les autres �l�ments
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


        private async Task PrintSpecificInvoiceAsync(string invoiceNumber)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    // Query details from VentesG for the selected invoice
                    string sql = @"
                        SELECT vg.*, c.Nom_Client as ClientName, c.NIF as ClientNIF, c.ICE as ClientICE, c.RC as ClientRC, c.NIS as ClientNIS, s.Code_barres, s.Category
                        FROM VentesG vg 
                        LEFT JOIN Clients c ON vg.ID_Client = c.ID_Client
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                        WHERE vg.N_Facture = @inv";
                    
                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    var invNo = invoiceNumber;

                    string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Facture_{safeInv}.pdf");

                    decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                    var debt = await DatabaseService.GetInvoiceDebtAsync("VenteDetails", invoiceNumber);
                    if (debt.HasValue)
                    {
                        ancienCredit = debt.Value.AncienCredit;
                        montantPaye = debt.Value.MontantPaye;
                        creditApres = debt.Value.CreditApres;
                        montantRestant = debt.Value.MontantRestant;
                    }

                    int clientId = 0;
                    string clientName = "";
                    if (dt.Rows.Count > 0)
                    {
                        var r0 = dt.Rows[0];
                        if (dt.Columns.Contains("ID_Client") && r0["ID_Client"] != DBNull.Value)
                            clientId = Convert.ToInt32(r0["ID_Client"]);
                        if (dt.Columns.Contains("ClientName"))
                            clientName = ToStr(r0["ClientName"]);
                    }
                    if (clientId <= 0)
                    {
                        var cust = await DatabaseService.GetCustomerForInvoiceAsync(invoiceNumber, 0, clientName);
                        if (cust != null && cust.ClientId > 0)
                        {
                            clientId = cust.ClientId;
                            if (string.IsNullOrWhiteSpace(clientName))
                                clientName = cust.ClientName;
                        }
                    }

                    List<WholesaleSaleItem> items = null!;
                    await Task.Run(() =>
                    {
                        items = new List<WholesaleSaleItem>();
                        foreach (DataRow r in dt.Rows)
                        {
                            items.Add(new WholesaleSaleItem
                            {
                                InvoiceNo = ToStr(r["N_Facture"]),
                                Designation = ToStr(r["Designation"]),
                                Reference = ToStr(r["Reference"]),
                                Marque = ToStr(r["Marque"]),
                                CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                                Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                                Client = ToStr(r["ClientName"]),
                                NIF = ToStr(r["ClientNIF"]),
                                ClientICE = ToStr(r["ClientICE"]),
                                ClientRC = ToStr(r["ClientRC"]),
                                ClientNIS = ToStr(r["ClientNIS"]),
                                Qty = ToDec(r["Quant"]),
                                OriginalPrice = ToColDec(dt, r, "PRIX_CATALOGUE", ToDec(r["Prix_Gros"])),
                                DiscountPercent = ToColDec(dt, r, "REMISE_PCT", 0m),
                                Price = ToDec(r["Prix_Gros"]),
                                PriceHT = ToColDec(dt, r, "Prix_HT", ToDec(r["Prix_Gros"])),
                                TvaRate = ToColDec(dt, r, "TVA_TAUX", 0m),
                                Unit = ToStr(r["Unit"]),
                                Date = ToDateTime(r["Date_Vente"]),
                                AncienCredit = ancienCredit,
                                MontantPaye = montantPaye,
                                CreditApres = creditApres,
                                MontantRestant = montantRestant
                            });
                        }

                        var invSettings = PrintSettingsManager.GetSettings();
                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.sales_report_invoice_title,
                            () => string.Format(Strings.sales_report_invoice_detail_format, invNo),
                            true);
                        doc.ShowDebtSummary = true;
                        doc.ShowPriceHtColumn = invSettings.InvoiceShowPriceHtColumn;
                        doc.ShowTvaRateColumn = invSettings.InvoiceShowTvaRateColumn;
                        doc.SaleTotalTtc = invSettings.InvoiceSaleTotalTtc;
                        doc.GeneratePdf(path);
                    });

                    _currentSaleInvoiceContext = new PdfViewerWindow.SaleInvoiceContext
                    {
                        ClientId = clientId,
                        CustomerName = clientName,
                        Items = dt.Rows.Cast<DataRow>().Select(r => new WholesaleSaleItem
                        {
                            InvoiceNo = ToStr(r["N_Facture"]),
                            Designation = ToStr(r["Designation"]),
                            Reference = ToStr(r["Reference"]),
                            Marque = ToStr(r["Marque"]),
                            CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                            Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                            Client = ToStr(r["ClientName"]),
                            NIF = ToStr(r["ClientNIF"]),
                            ClientICE = ToStr(r["ClientICE"]),
                            ClientRC = ToStr(r["ClientRC"]),
                            ClientNIS = ToStr(r["ClientNIS"]),
                            Qty = ToDec(r["Quant"]),
                            Price = ToDec(r["Prix_Gros"]),
                            PriceHT = ToColDec(dt, r, "Prix_HT", ToDec(r["Prix_Gros"])),
                            TvaRate = ToColDec(dt, r, "TVA_TAUX", 0m),
                            Unit = ToStr(r["Unit"]),
                            Date = ToDateTime(r["Date_Vente"]),
                            AncienCredit = ancienCredit,
                            MontantPaye = montantPaye,
                            CreditApres = creditApres,
                            MontantRestant = montantRestant
                        }).ToList(),
                        Shop = shop,
                        TitleFactory = () => Strings.sales_report_invoice_title,
                        SubTitleFactory = () => string.Format(Strings.sales_report_invoice_detail_format, invNo),
                        ShowDebtSummary = true,
                        Paid = montantPaye > 0 ? montantPaye : (montantRestant > 0 ? Math.Max(0m, dt.Rows.Cast<DataRow>().Sum(r => ToDec(r["Quant"]) * ToDec(r["Prix_Gros"])) - montantRestant) : dt.Rows.Cast<DataRow>().Sum(r => ToDec(r["Quant"]) * ToDec(r["Prix_Gros"]))),
                        Remaining = montantRestant,
                        AncienCredit = ancienCredit,
                        CreditApres = creditApres
                    };

                    // Check if direct print is enabled
                    var printSettings = PrintSettingsManager.GetSettings();
                    if (printSettings.SkipPrintDialog && !string.IsNullOrEmpty(printSettings.DefaultPrinter))
                    {
                        await PrintDirectly(path, printSettings);
                    }
                    else
                    {
                        string ticketPath = await BuildThermalTicketFileAsync(items, shop, invoiceNumber,
                            () => Strings.sales_report_invoice_title,
                            () => string.Format(Strings.sales_report_invoice_detail_format, invNo));
                        var pdfViewer = new PdfViewerWindow(path, string.Format(Strings.purchase_report_invoice_no_format, invoiceNumber), ticketPath,
                            new PdfViewerWindow.SaleInvoiceContext
                            {
                                Items = items,
                                Shop = shop,
                                TitleFactory = () => Strings.sales_report_invoice_title,
                                SubTitleFactory = () => string.Format(Strings.sales_report_invoice_detail_format, invNo),
                                ShowDebtSummary = true,
                                Paid = montantPaye > 0 ? montantPaye : (montantRestant > 0 ? Math.Max(0m, items.Sum(i => i.Qty * i.Price) - montantRestant) : items.Sum(i => i.Qty * i.Price)),
                                Remaining = montantRestant,
                                AncienCredit = ancienCredit,
                                CreditApres = creditApres
                            });
                        pdfViewer.Owner = Window.GetWindow(this);
                        pdfViewer.ShowDialog();
                    }
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.purchase_report_print_error, ex.Message)); }
        }

        private async Task<string> BuildThermalTicketFileAsync(List<WholesaleSaleItem> items, ShopInfo shop, string invoiceNumber, Func<string> titleFactory, Func<string> subtitleFactory)
        {
            if (items == null || items.Count == 0) return "";
            try
            {
                var printSettings = PrintSettingsManager.GetSettings();
                float pageWidth = printSettings.TicketWidth > 0
                    ? printSettings.TicketWidth * 72f / 25.4f
                    : 227f;
                if (pageWidth < 0) pageWidth = 227f;
                float qrSize = printSettings.QrSize;

                string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(Path.GetTempPath(), $"Ticket_{safeInv}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                await Task.Run(() =>
                {
                    var doc = new ThermalTicketReport(items, shop,
                        titleFactory, subtitleFactory,
                        pageWidth: pageWidth, qrSize: qrSize);
                    doc.GeneratePdf(path);
                });
                return path;
            }
            catch
            {
                return "";
            }
        }

        private async Task ViewSpecificInvoiceInPageAsync(string invoiceNumber)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    // Query details from VentesG for the selected invoice
                    string sql = @"
                        SELECT vg.*, c.Nom_Client as ClientName, c.NIF as ClientNIF, c.ICE as ClientICE, c.RC as ClientRC, c.NIS as ClientNIS, s.Code_barres, s.Category
                        FROM VentesG vg 
                        LEFT JOIN Clients c ON vg.ID_Client = c.ID_Client
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                        WHERE vg.N_Facture = @inv";
                    
                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    var invNo = invoiceNumber;

                    string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string safeInv = string.Join("_", invoiceNumber.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Facture_{safeInv}_{uniqueId}.pdf");

                    decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                    var debt = await DatabaseService.GetInvoiceDebtAsync("VenteDetails", invoiceNumber);
                    if (debt.HasValue)
                    {
                        ancienCredit = debt.Value.AncienCredit;
                        montantPaye = debt.Value.MontantPaye;
                        creditApres = debt.Value.CreditApres;
                        montantRestant = debt.Value.MontantRestant;
                    }

                    int clientId = 0;
                    string clientName = "";
                    if (dt.Rows.Count > 0)
                    {
                        var r0 = dt.Rows[0];
                        if (dt.Columns.Contains("ID_Client") && r0["ID_Client"] != DBNull.Value)
                            clientId = Convert.ToInt32(r0["ID_Client"]);
                        if (dt.Columns.Contains("ClientName"))
                            clientName = ToStr(r0["ClientName"]);
                    }
                    if (clientId <= 0)
                    {
                        var cust = await DatabaseService.GetCustomerForInvoiceAsync(invoiceNumber, 0, clientName);
                        if (cust != null && cust.ClientId > 0)
                        {
                            clientId = cust.ClientId;
                            if (string.IsNullOrWhiteSpace(clientName))
                                clientName = cust.ClientName;
                        }
                    }

                    await Task.Run(() =>
                    {
                        var items = new List<WholesaleSaleItem>();
                        foreach (DataRow r in dt.Rows)
                        {
                            items.Add(new WholesaleSaleItem
                            {
                                InvoiceNo = ToStr(r["N_Facture"]),
                                Designation = ToStr(r["Designation"]),
                                Reference = ToStr(r["Reference"]),
                                Marque = ToStr(r["Marque"]),
                                CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                                Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                                Client = ToStr(r["ClientName"]),
                                NIF = ToStr(r["ClientNIF"]),
                                ClientICE = ToStr(r["ClientICE"]),
                                ClientRC = ToStr(r["ClientRC"]),
                                ClientNIS = ToStr(r["ClientNIS"]),
                                Qty = ToDec(r["Quant"]),
                                OriginalPrice = ToColDec(dt, r, "PRIX_CATALOGUE", ToDec(r["Prix_Gros"])),
                                DiscountPercent = ToColDec(dt, r, "REMISE_PCT", 0m),
                                Price = ToDec(r["Prix_Gros"]),
                                PriceHT = ToColDec(dt, r, "Prix_HT", ToDec(r["Prix_Gros"])),
                                TvaRate = ToColDec(dt, r, "TVA_TAUX", 0m),
                                Unit = ToStr(r["Unit"]),
                                Date = ToDateTime(r["Date_Vente"]),
                                AncienCredit = ancienCredit,
                                MontantPaye = montantPaye,
                                CreditApres = creditApres,
                                MontantRestant = montantRestant
                            });
                        }

                        var invSettings = PrintSettingsManager.GetSettings();
                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.sales_report_invoice_title,
                            () => string.Format(Strings.sales_report_invoice_detail_format, invNo),
                            true);
                        doc.ShowDebtSummary = true;
                        doc.ShowPriceHtColumn = invSettings.InvoiceShowPriceHtColumn;
                        doc.ShowTvaRateColumn = invSettings.InvoiceShowTvaRateColumn;
                        doc.SaleTotalTtc = invSettings.InvoiceSaleTotalTtc;
                        doc.GeneratePdf(path);
                    });

                    _currentSaleInvoiceContext = new PdfViewerWindow.SaleInvoiceContext
                    {
                        ClientId = clientId,
                        CustomerName = clientName,
                        Items = dt.Rows.Cast<DataRow>().Select(r => new WholesaleSaleItem
                        {
                            InvoiceNo = ToStr(r["N_Facture"]),
                            Designation = ToStr(r["Designation"]),
                            Reference = ToStr(r["Reference"]),
                            Marque = ToStr(r["Marque"]),
                            CodeBarres = dt.Columns.Contains("Code_barres") ? ToStr(r["Code_barres"]) : "",
                            Category = dt.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                            Client = ToStr(r["ClientName"]),
                            NIF = ToStr(r["ClientNIF"]),
                            ClientICE = ToStr(r["ClientICE"]),
                            ClientRC = ToStr(r["ClientRC"]),
                            ClientNIS = ToStr(r["ClientNIS"]),
                            Qty = ToDec(r["Quant"]),
                            Price = ToDec(r["Prix_Gros"]),
                            PriceHT = ToColDec(dt, r, "Prix_HT", ToDec(r["Prix_Gros"])),
                            TvaRate = ToColDec(dt, r, "TVA_TAUX", 0m),
                            Unit = ToStr(r["Unit"]),
                            Date = ToDateTime(r["Date_Vente"]),
                            AncienCredit = ancienCredit,
                            MontantPaye = montantPaye,
                            CreditApres = creditApres,
                            MontantRestant = montantRestant
                        }).ToList(),
                        Shop = shop,
                        TitleFactory = () => Strings.sales_report_invoice_title,
                        SubTitleFactory = () => string.Format(Strings.sales_report_invoice_detail_format, invNo),
                        ShowDebtSummary = true,
                        Paid = montantPaye > 0 ? montantPaye : (montantRestant > 0 ? Math.Max(0m, dt.Rows.Cast<DataRow>().Sum(r => ToDec(r["Quant"]) * ToDec(r["Prix_Gros"])) - montantRestant) : dt.Rows.Cast<DataRow>().Sum(r => ToDec(r["Quant"]) * ToDec(r["Prix_Gros"]))),
                        Remaining = montantRestant,
                        AncienCredit = ancienCredit,
                        CreditApres = creditApres
                    };

                    // Afficher le PDF dans la m�me page au lieu d'une nouvelle fen�tre (comme le bouton d'impression de la barre d'outils)
                    DisplayPdfInPage(path);
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_report_invoice_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnViewDetails_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI row)
                await ShowInvoiceDetailsAsync(row);
        }

        private void DgvSales_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI row)
                _ = ShowInvoiceDetailsAsync(row);
        }

        private async Task ShowInvoiceDetailsAsync(SaleSummaryRowUI row)
        {
            try
            {
                string sql = @"
                    SELECT vg.*, c.Nom_Client as ClientName 
                    FROM VentesG vg 
                    LEFT JOIN Clients c ON vg.ID_Client = c.ID_Client 
                    WHERE vg.N_Facture = @inv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", row.ID) });

                var items = new List<InvoiceDetailsDialog.InvoiceItem>();
                foreach (DataRow r in dt.Rows)
                {
                    items.Add(new InvoiceDetailsDialog.InvoiceItem
                    {
                        Reference = ToStr(r["Reference"]),
                        Designation = ToStr(r["Designation"]),
                        Marque = ToStr(r["Marque"]),
                        Unit = r.Table.Columns.Contains("Unit") ? ToStr(r["Unit"]) : "",
                        Qty = ToDec(r["Quant"]),
                        OriginalPrice = ToColDec(dt, r, "PRIX_CATALOGUE", ToDec(r["Prix_Gros"])),
                        DiscountPercent = ToColDec(dt, r, "REMISE_PCT", 0m),
                        Price = ToDec(r["Prix_Gros"])
                    });
                }

                if (items.Count == 0) return;

                var dialog = new InvoiceDetailsDialog(
                    Strings.sales_report_detail_dialog_title,
                    string.Format(Strings.purchase_report_invoice_no_format, row.ID),
                    row.ID,
                    row.Date,
                    row.Client,
                    row.Montant,
                    items
                );
                dialog.Owner = Window.GetWindow(this);
                dialog.ShowDialog();
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.report_error_format, ex.Message)); }
        }

        private void UpdateSendButtonState()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(UpdateSendButtonState);
                return;
            }
            if (btnSendPreviewPdf == null) return;
            bool hasCustomer = _currentSaleInvoiceContext != null && _currentSaleInvoiceContext.HasCustomer;
            btnSendPreviewPdf.IsEnabled = hasCustomer;
            btnSendPreviewPdf.Opacity = hasCustomer ? 1.0 : 0.4;
            btnSendPreviewPdf.ToolTip = hasCustomer 
                ? Strings.send_invoice_title 
                : Strings.report_sale_no_customer;
        }

        private async void BtnSendPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_currentPdfPath) || !File.Exists(_currentPdfPath)) return;

                if (_currentSaleInvoiceContext != null && !_currentSaleInvoiceContext.HasCustomer)
                {
                    MessageBox.Show(Strings.report_sale_no_customer, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                string activePdf = _currentPdfPath;
                string invoiceNo = "";
                string clientName = "";
                decimal total = 0;
                decimal paid = _currentSaleInvoiceContext?.Paid ?? 0;
                decimal remaining = _currentSaleInvoiceContext?.Remaining ?? 0;
                decimal ancienCredit = _currentSaleInvoiceContext?.AncienCredit ?? 0;
                decimal creditApres = _currentSaleInvoiceContext?.CreditApres ?? 0;

                if (_currentSaleInvoiceContext?.Items != null && _currentSaleInvoiceContext.Items.Count > 0)
                {
                    var first = _currentSaleInvoiceContext.Items[0];
                    invoiceNo = first.InvoiceNo ?? "";
                    clientName = first.Client ?? "";
                    total = _currentSaleInvoiceContext.Items.Sum(i => i.Qty * i.Price);
                    if (paid <= 0 && first.MontantPaye > 0) paid = first.MontantPaye;
                    if (remaining <= 0 && first.MontantRestant > 0) remaining = first.MontantRestant;
                    if (ancienCredit <= 0 && first.AncienCredit > 0) ancienCredit = first.AncienCredit;
                    if (creditApres <= 0 && first.CreditApres > 0) creditApres = first.CreditApres;
                    if (paid <= 0 && remaining <= 0 && total > 0) paid = total;
                }

                if (string.IsNullOrEmpty(invoiceNo))
                {
                    string rawName = Path.GetFileNameWithoutExtension(activePdf)
                        .Replace("Ticket_", "")
                        .Replace("Facture_", "")
                        .Replace("Invoice_", "")
                        .Trim();
                    invoiceNo = System.Text.RegularExpressions.Regex.Replace(rawName, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
                    if (string.IsNullOrWhiteSpace(invoiceNo))
                        invoiceNo = rawName;
                }

                // Query database financials to guarantee exact 5 facture bottom-table values
                var fin = await DatabaseService.GetInvoiceFinancialsAsync(invoiceNo);
                if (fin != null && fin.Total > 0)
                {
                    total = fin.Total;
                    if (fin.Paid > 0) paid = fin.Paid;
                    if (fin.Remaining > 0) remaining = fin.Remaining;
                    if (fin.AncienCredit > 0) ancienCredit = fin.AncienCredit;
                    if (fin.CreditApres > 0) creditApres = fin.CreditApres;
                    if (string.IsNullOrWhiteSpace(clientName) && !string.IsNullOrWhiteSpace(fin.ClientName))
                        clientName = fin.ClientName;
                }

                var cust = await DatabaseService.GetCustomerForInvoiceAsync(invoiceNo, explicitClientId: 0, explicitClientName: clientName);

                var dlg = new SendInvoiceDialog(
                    invoiceNo,
                    activePdf,
                    clientId: cust?.ClientId ?? 0,
                    customerName: cust?.ClientName ?? clientName,
                    phone: cust?.Phone ?? "",
                    email: cust?.Email ?? "",
                    total: total,
                    paid: paid,
                    remaining: remaining,
                    ancienCredit: ancienCredit,
                    creditApres: creditApres)
                {
                    Owner = Window.GetWindow(this)
                };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnPrintPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentPdfPath) && File.Exists(_currentPdfPath))
            {
                var pdfViewer = new PdfViewerWindow(_currentPdfPath, Strings.print, saleInvoiceContext: _currentSaleInvoiceContext);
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

        private async Task<ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public class SaleSummaryRowUI
    {
        public string ID { get; set; } = "";
        public DateTime Date { get; set; }
        public string Client { get; set; } = "";
        public string Type { get; set; } = "";
        public decimal Montant { get; set; }
        public int ClientID { get; set; }
        public decimal Paid { get; set; }
        public decimal Remaining { get; set; }
        public InvoicePaymentState PaymentState { get; set; }
        public string StatusLabel { get; set; } = "";
    }

    // Helper Conversion Methods
    public partial class SalesReportsPage
    {
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString()!.Trim();
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static decimal ToColDec(System.Data.DataTable dt, System.Data.DataRow r, string name, decimal fallback)
        {
            foreach (System.Data.DataColumn c in dt.Columns)
            {
                if (string.Equals(c.ColumnName, name, StringComparison.OrdinalIgnoreCase))
                    return ToDec(r[c]);
            }
            return fallback;
        }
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
    }
}
