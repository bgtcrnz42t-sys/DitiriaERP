using Nexus.Resources;
using Nexus.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Reports;
using QuestPDF.Fluent;
using PdfiumViewer;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Views
{
    public partial class SupplierReportsPage : Page, IRefreshableTab
    {
        private ObservableCollection<SupplierSummaryItemUI> _suppliers = new();
        private List<EntityPickerDialog.EntityItem> _supplierItems = new();
        private int _currentSupplierId;
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private SupplierSummaryItem? _currentPreviewSupplier = null;
        private bool _isLoading;
        private bool _isUnloaded;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public SupplierReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir); FlowDirection = dir;
            this.Loaded += SupplierReportsPage_Loaded;
            this.Unloaded += SupplierReportsPage_Unloaded;
        }

        private async void SupplierReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            try
            {
                await LoadSuppliersAsync();
                await LoadGridDataAsync();
                await LoadOverallStatsAsync();
                if (txtSearchHint != null)
                    txtSearchHint.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_load_error, ex.Message, ex.StackTrace));
            }
        }

        private void SupplierReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= SupplierReportsPage_Loaded;
            _isUnloaded = true;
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
            await LoadGridDataAsync();
            await LoadOverallStatsAsync();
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
                if (lblSelectedSupplier == null) return;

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
                lblSelectedSupplier.Text = Strings.supplier_report_all_suppliers;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_load_suppliers_error, ex.Message));
            }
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
                allLabel: Strings.supplier_report_all_suppliers)
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                _currentSupplierId = dlg.SelectedItem.Id;
                lblSelectedSupplier.Text = dlg.SelectedItem.Name;
                await LoadGridDataAsync();
                await LoadOverallStatsAsync();
            }
        }

        private async Task LoadGridDataAsync()
        {
            if (_isUnloaded) return;
            await _loadLock.WaitAsync();
            try
            {
                _isLoading = true;
                UpdateLoadingState();
                if (lblSelectedSupplier == null || dgvStatement == null) return;

            int supplierID = _currentSupplierId;

            var items = await GetSupplierSnapshotRowsAsync(supplierID > 0 ? supplierID : null);
            dgvStatement.ItemsSource = items;

            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (lblReportStatus != null)
                lblReportStatus.Text = string.Format(Strings.supplier_report_supplier_count, items.Count);
            _isLoading = false;
            UpdateLoadingState();
            }
            finally { _loadLock.Release(); }
        }

        private Task LoadOverallStatsAsync()
        {
            UpdateCardsFromGrid();
            return Task.CompletedTask;
        }

        private void UpdateCardsFromGrid()
        {
            var items = dgvStatement.ItemsSource as System.Collections.IList;
            if (items == null) return;
            decimal totalCredit = 0, totalVersement = 0, totalRemise = 0;
            foreach (var item in items)
            {
                if (item is SupplierSummaryItem si)
                {
                    totalCredit += si.Credit;
                    totalVersement += si.Versement;
                    totalRemise += si.Remise;
                }
            }
            txtCardCredit.Text = string.Format(Strings.currency_format, totalCredit);
            txtCardVersement.Text = string.Format(Strings.currency_format, totalVersement);
            txtCardRemise.Text = string.Format(Strings.currency_format, totalRemise);
            txtCardCount.Text = items.Count.ToString();
        }

        private async void BtnFilter_Click(object sender, RoutedEventArgs e)
        {
            await LoadGridDataAsync();
            await LoadOverallStatsAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadGridDataAsync();
            await LoadOverallStatsAsync();
        }

        private async void BtnPrintStatement_Click(object sender, RoutedEventArgs e)
        {
            _currentPreviewSupplier = null;
            UpdateSendButtonState(false);
            var path = await BuildStatementPdfAsync();
            if (path != null)
                DisplayPdfInPage(path);
        }

        private async void BtnPrintNow_Click(object sender, RoutedEventArgs e)
        {
            var path = await BuildStatementPdfAsync();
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

        private async Task<string?> BuildStatementPdfAsync()
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                int? supplierID = null;
                if (_currentSupplierId > 0) supplierID = _currentSupplierId;

                var shop = await GetShopSettings();

                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT ID_Fournisseurs, Nom, Phone, Credit, Versement, Remise FROM Fournisseurs";
                var conditions = new List<string>();
                conditions.Add("(IsActive IS NULL OR IsActive = 1)");
                if (supplierID.HasValue)
                {
                    conditions.Add("ID_Fournisseurs = @supplierID");
                    parms.Add(new FbParameter("@supplierID", supplierID.Value));
                }
                if (!string.IsNullOrEmpty(search))
                {
                    conditions.Add("(LOWER(Nom) LIKE @searchPattern OR LOWER(Phone) LIKE @searchPattern)");
                    parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
                }
                if (conditions.Count > 0)
                    sql += " WHERE " + string.Join(" AND ", conditions);
                sql += " ORDER BY Nom";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                decimal totalGlobalCredit;
                if (supplierID.HasValue && dt.Rows.Count == 1)
                    totalGlobalCredit = ToDec(dt.Rows[0]["Credit"]);
                else
                {
                    DataTable dtG = await DatabaseService.QueryAsync("SELECT SUM(Credit) FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1)");
                    totalGlobalCredit = dtG.Rows.Count > 0 && dtG.Rows[0][0] != DBNull.Value ? ToDec(dtG.Rows[0][0]) : 0m;
                }

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Summary_Suppliers_{uniqueId}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<SupplierSummaryItem>();
                    foreach (DataRow r in dt.Rows)
                    {
                        items.Add(new SupplierSummaryItem
                        {
                            ID = ToInt(r["ID_Fournisseurs"]),
                            Name = ToStr(r["Nom"]),
                            Phone = ToStr(r["Phone"]),
                            Credit = ToDec(r["Credit"]),
                            Versement = ToDec(r["Versement"]),
                            Remise = ToDec(r["Remise"])
                        });
                    }
                    var report = new SupplierAccountReport(shop, () => Strings.supplier_report_debt_table_title, () => Strings.supplier_report_full_statement);
                    report.SummaryItems = items;
                    report.TotalGlobalCredit = totalGlobalCredit;
                    report.GeneratePdf(path);
                });

                pnlLoading.Visibility = Visibility.Collapsed;
                return path;
            }
            catch (Exception ex)
            {
                pnlLoading.Visibility = Visibility.Collapsed;
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
        }

        private async void BtnViewStatement_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SupplierSummaryItem row && row.ID > 0)
            {
                try
                {
                pnlLoading.Visibility = Visibility.Visible;
                    var shop = await GetShopSettings();

                    string sql = $@"
                        SELECT fp.Date_Versement, f.Nom, fp.Notes, f.Credit, fp.Versement 
                        FROM FournisseurPayments fp 
                        LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs 
                        WHERE fp.ID_Fournisseurs = @id
                        ORDER BY fp.Date_Versement DESC";
                    DataTable dtPayments = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", row.ID) });

                    DataTable dtC = await DatabaseService.QueryAsync("SELECT Credit FROM Fournisseurs WHERE ID_Fournisseurs = @id", new[] { new FbParameter("@id", row.ID) });
                    decimal specificCredit = dtC.Rows.Count > 0 ? ToDec(dtC.Rows[0]["Credit"]) : 0m;

                    string path = Path.Combine(Path.GetTempPath(), $"Kashf_{string.Join("_", row.Name.Split(Path.GetInvalidFileNameChars()))}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                    await Task.Run(() =>
                    {
                        var items = new List<SupplierSummaryItem>();
                        foreach (DataRow r in dtPayments.Rows)
                        {
                            items.Add(new SupplierSummaryItem
                            {
                                Date = ToDateTime(r["Date_Versement"]),
                                Name = ToStr(r["Nom"]),
                                Notes = ToStr(r["Notes"]),
                                GlobalCredit = ToDec(r["Credit"]),
                                Versement = ToDec(r["Versement"])
                            });
                        }
                        var report = new SupplierAccountReport(shop, () => Strings.supplier_report_supplier_statement, () => string.Format(Strings.supplier_report_account_statement, row.Name));
                        report.SupplierName = row.Name;
                        report.SummaryItems = items;
                        report.SpecificSupplierCredit = specificCredit;
                        report.GeneratePdf(path);
                    });

                    pnlLoading.Visibility = Visibility.Collapsed;
                    _currentPreviewSupplier = row;
                    UpdateSendButtonState(true);
                    DisplayPdfInPage(path);
                }
                catch (Exception ex) { MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
            }
        }

        private void BtnViewPayments_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SupplierSummaryItem row && row.ID > 0)
            {
                var dlg = new PaymentListDialog(PaymentEntityType.Supplier, row.ID, row.Name);
                dlg.Owner = Window.GetWindow(this);
                dlg.ShowDialog();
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

                    try { File.Delete(pdfPath); } catch { }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_direct_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DisplayPdfInPage(string pdfPath)
        {
            try
            {
                if (_currentPdfDocument != null)
                {
                    pdfRenderer.Document = null;
                    _currentPdfDocument.Dispose();
                    _currentPdfDocument = null;
                }

                if (_currentPdfPath != null && File.Exists(_currentPdfPath))
                {
                    try { File.Delete(_currentPdfPath); } catch { }
                }

                if (File.Exists(pdfPath))
                {
                    _currentPdfDocument = PdfDocument.Load(pdfPath);
                    pdfRenderer.Document = _currentPdfDocument;
                    _currentPdfPath = pdfPath;

                    LoadPrinters();

                    headerPanel.Visibility = Visibility.Collapsed;
                    summaryCardsPanel.Visibility = Visibility.Collapsed;
                    filtersPanel. Visibility = Visibility.Collapsed;
                    dataGridPanel.Visibility = Visibility.Collapsed;
                    pdfViewerPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_pdf_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnClosePdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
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
                _currentPreviewSupplier = null;
                UpdateSendButtonState(false);

                pdfViewerPanel.Visibility = Visibility.Collapsed;
                headerPanel.Visibility = Visibility.Visible;
                summaryCardsPanel.Visibility = Visibility.Visible;
                filtersPanel.Visibility = Visibility.Visible;
                dataGridPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_pdf_close_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateSendButtonState(bool hasSupplier)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(() => UpdateSendButtonState(hasSupplier));
                return;
            }
            if (btnSendPreviewPdf == null) return;
            btnSendPreviewPdf.IsEnabled = hasSupplier;
            btnSendPreviewPdf.Opacity = hasSupplier ? 1.0 : 0.4;
            btnSendPreviewPdf.ToolTip = hasSupplier
                ? Strings.send_supplier_statement_title
                : Strings.supplier_report_desc;
        }

        private void BtnSendPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_currentPdfPath) || !File.Exists(_currentPdfPath)) return;

                int supplierId = _currentPreviewSupplier?.ID ?? 0;
                string supplierName = _currentPreviewSupplier?.Name ?? Strings.supplier_title;
                string phone = _currentPreviewSupplier?.Phone ?? "";
                decimal total = _currentPreviewSupplier?.Credit ?? 0m;
                decimal paid = _currentPreviewSupplier?.Versement ?? 0m;
                decimal debt = total - paid;
                if (debt <= 0 && _currentPreviewSupplier != null && _currentPreviewSupplier.Remise > 0)
                    debt = _currentPreviewSupplier.Remise;

                var dlg = new SendSupplierDocDialog(
                    supplierId: supplierId,
                    supplierName: supplierName,
                    phone: phone,
                    totalCredit: total,
                    versement: paid,
                    debt: debt,
                    pdfPath: _currentPdfPath,
                    docType: SendSupplierDocDialog.SupplierDocType.Statement)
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

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                int? supplierID = null;
                if (_currentSupplierId > 0) supplierID = _currentSupplierId;

                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT ID_Fournisseurs, Nom, Phone, Credit, Versement, Remise FROM Fournisseurs";
                var conditions = new List<string>();
                conditions.Add("(IsActive IS NULL OR IsActive = 1)");
                if (supplierID.HasValue)
                {
                    conditions.Add("ID_Fournisseurs = @supplierID");
                    parms.Add(new FbParameter("@supplierID", supplierID.Value));
                }
                if (!string.IsNullOrEmpty(search))
                {
                    conditions.Add("(LOWER(Nom) LIKE @searchPattern OR LOWER(Phone) LIKE @searchPattern)");
                    parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
                }
                if (conditions.Count > 0)
                    sql += " WHERE " + string.Join(" AND ", conditions);
                sql += " ORDER BY Nom";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                decimal totalGlobalCredit;
                if (supplierID.HasValue && dt.Rows.Count == 1)
                    totalGlobalCredit = ToDec(dt.Rows[0]["Credit"]);
                else
                {
                    DataTable dtG = await DatabaseService.QueryAsync("SELECT SUM(Credit) FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1)");
                    totalGlobalCredit = dtG.Rows.Count > 0 && dtG.Rows[0][0] != DBNull.Value ? ToDec(dtG.Rows[0][0]) : 0m;
                }

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.settings_col_id, typeof(int));
                excelDt.Columns.Add(Strings.supplier_col_name, typeof(string));
                excelDt.Columns.Add(Strings.wholesale_col_phone, typeof(string));
                excelDt.Columns.Add(Strings.supplier_col_credit, typeof(decimal));
                excelDt.Columns.Add(Strings.supplier_col_versement, typeof(decimal));
                excelDt.Columns.Add(Strings.excel_col_discount, typeof(decimal));
                excelDt.Columns.Add(Strings.excel_col_balance, typeof(decimal));

                foreach (DataRow r in dt.Rows)
                {
                    var credit = ToDec(r["Credit"]);
                    var versement = ToDec(r["Versement"]);
                    var remise = ToDec(r["Remise"]);
                    excelDt.Rows.Add(
                        ToInt(r["ID_Fournisseurs"]),
                        ToStr(r["Nom"]),
                        ToStr(r["Phone"]),
                        credit,
                        versement,
                        remise,
                        credit - versement - remise);
                }

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Summary_Suppliers_{uniqueId}.xlsx");
                ExcelExportService.Export(path, excelDt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private async void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            if (txtSearchHint != null) txtSearchHint.Visibility = Visibility.Visible;
            if (btnClearSearch != null) btnClearSearch.Visibility = Visibility.Collapsed;
            await LoadGridDataAsync();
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

            try { await Task.Delay(200, token); }
            catch (TaskCanceledException) { return; }

            await LoadGridDataAsync();
        }

        private async Task<List<SupplierSummaryItem>> GetSupplierSnapshotRowsAsync(int? supplierID = null)
        {
            var rows = new List<SupplierSummaryItem>();
            string search = txtSearch?.Text?.Trim() ?? "";
            var parms = new List<FbParameter>();
            string sql = "SELECT ID_Fournisseurs, Nom, Phone, Credit, Versement, Remise FROM Fournisseurs";
            var conditions = new List<string>();
            conditions.Add("(IsActive IS NULL OR IsActive = 1)");
            if (supplierID.HasValue)
            {
                conditions.Add("ID_Fournisseurs = @supplierID");
                parms.Add(new FbParameter("@supplierID", supplierID.Value));
            }
            if (!string.IsNullOrEmpty(search))
            {
                conditions.Add("(LOWER(Nom) LIKE @searchPattern OR LOWER(Phone) LIKE @searchPattern)");
                parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
            }
            if (conditions.Count > 0)
                sql += " WHERE " + string.Join(" AND ", conditions);
            sql += " ORDER BY Nom";
            
            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            foreach (DataRow r in dt.Rows)
            {
                rows.Add(new SupplierSummaryItem {
                    ID = ToInt(r["ID_Fournisseurs"]),
                    Name = ToStr(r["Nom"]),
                    Phone = ToStr(r["Phone"]),
                    Credit = ToDec(r["Credit"]),
                    Versement = ToDec(r["Versement"]),
                    Remise = ToDec(r["Remise"])
                });
            }
            return rows;
        }

        private async Task<List<SupplierSummaryItem>> GetPaymentRowsAsync(int supplierID)
        {
            var rows = new List<SupplierSummaryItem>();
            var parms = new List<FbParameter>();
            string filter = "";
            if (supplierID > 0)
            {
                filter = "WHERE fp.ID_Fournisseurs = @supplierID";
                parms.Add(new FbParameter("@supplierID", supplierID));
            }
            
            string sql = $@"
                SELECT fp.Date_Versement, f.Nom, fp.Notes, f.Credit, fp.Versement 
                FROM FournisseurPayments fp 
                LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs 
                {filter}
                ORDER BY fp.Date_Versement DESC";

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            foreach (DataRow r in dt.Rows)
            {
                var row = new SupplierSummaryItem {
                    Date = ToDateTime(r["Date_Versement"]),
                    Name = ToStr(r["Nom"]),
                    Notes = ToStr(r["Notes"]),
                    GlobalCredit = ToDec(r["Credit"]),
                    Versement = ToDec(r["Versement"])
                };
                rows.Add(row);
            }
            return rows;
        }

        private async Task<ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private static string ToStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString()!.Trim();
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static DateTime ToDateTime(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.MinValue;
            if (v is DateTime dt) return dt;
            string s = v.ToString()?.Trim() ?? "";
            int spaceIdx = s.LastIndexOf(' ');
            if (spaceIdx > 19 && s.IndexOf(':') > 0) s = s.Substring(0, spaceIdx);
            if (DateTime.TryParse(s, out DateTime res)) return res;
            return DateTime.MinValue;
        }
        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);

        private void LoadPrinters()
        {
            try
            {
                cbPrinters.Items.Clear();
                foreach (string printer in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                    cbPrinters.Items.Add(printer);

                var settings = new System.Drawing.Printing.PrinterSettings();
                string defaultPrinter = settings.PrinterName;
                if (cbPrinters.Items.Contains(defaultPrinter))
                    cbPrinters.SelectedItem = defaultPrinter;
                else if (cbPrinters.Items.Count > 0)
                    cbPrinters.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_report_printer_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnMinusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (txtCopies != null && int.TryParse(txtCopies.Text, out int copies) && copies > 1)
                txtCopies.Text = (copies - 1).ToString();
        }

        private void BtnPlusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (txtCopies != null && int.TryParse(txtCopies.Text, out int copies))
                txtCopies.Text = (copies + 1).ToString();
        }

        private void BtnPrintPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentPdfPath) && File.Exists(_currentPdfPath))
            {
                var pdfViewer = new PdfViewerWindow(_currentPdfPath, Strings.supplier_report_print_title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
        }
        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public class SupplierSummaryItemUI
    {
        public int ID { get; set; }
        public string Name { get; set; } = "";
        public string Phone { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public decimal Balance => Credit - Versement - Remise;
    }

    public class SupplierStatementUI
    {
        public DateTime Date { get; set; }
        public string Operation { get; set; } = "";
        public string Ref { get; set; } = "";
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }
}
