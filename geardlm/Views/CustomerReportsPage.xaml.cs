using FirebirdSql.Data.FirebirdClient;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;
using PdfiumViewer;
using QuestPDF.Fluent;
using System.Collections.Generic;
using System.Data;
using System.Drawing.Printing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class CustomerReportsPage : Page, IRefreshableTab
    {
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private SupplierSummaryItem? _currentPreviewClient = null;
        private bool _isLoading;
        private bool _isUnloaded;
        private List<EntityPickerDialog.EntityItem> _clientItems = new();
        private int _currentClientId;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public CustomerReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir); FlowDirection = dir;
            this.Loaded += CustomerReportsPage_Loaded;
            this.Unloaded += CustomerReportsPage_Unloaded;
        }

        private async void CustomerReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            try
            {
                await LoadCustomersAsync();
                await LoadGridDataAsync();
                await LoadOverallStatsAsync();
                if (txtSearchHint != null)
                    txtSearchHint.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.client_report_page_load_error, ex.Message, ex.StackTrace));
            }
        }

        private void CustomerReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= CustomerReportsPage_Loaded;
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

        private async Task LoadCustomersAsync()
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
            _currentClientId = 0;
            lblSelectedClient.Text = Strings.client_report_all_clients;
        }

        private async void BtnPickClient_Click(object sender, RoutedEventArgs e)
        {
            if (_clientItems.Count == 0)
                await LoadCustomersAsync();

            var dlg = new EntityPickerDialog(
                Strings.wholesale_customer_picker_title,
                _clientItems,
                Strings.wholesale_customer_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.wholesale_customer_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                allowAll: true,
                allLabel: Strings.client_report_all_clients)
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                _currentClientId = dlg.SelectedItem.Id;
                lblSelectedClient.Text = dlg.SelectedItem.Name;
                await LoadGridDataAsync();
                await LoadOverallStatsAsync();
            }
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

        private async Task LoadGridDataAsync()
        {
            if (_isUnloaded) return;
            await _loadLock.WaitAsync();
            try
            {
                if (_isUnloaded) return;
                _isLoading = true;
                UpdateLoadingState();
                if (lblSelectedClient == null || dgvStatement == null) return;

                int clientID = _currentClientId;

                var items = await GetCustomerSnapshotRowsAsync(clientID > 0 ? clientID : null);
                dgvStatement.ItemsSource = items;

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (lblReportStatus != null)
                    lblReportStatus.Text = string.Format(Strings.client_report_client_count, items.Count);
                _isLoading = false;
                UpdateLoadingState();
            }
            finally { _loadLock.Release(); }
        }

        private async void BtnFilter_Click(object sender, RoutedEventArgs e)
        {
            await LoadGridDataAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadGridDataAsync();
            await LoadOverallStatsAsync();
        }

        private async void BtnPrintStatement_Click(object sender, RoutedEventArgs e)
        {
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
                int? clientID = null;
                if (_currentClientId > 0) clientID = _currentClientId;

                var shop = await GetShopSettings();

                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT ID_Client, Nom_Client, Telephone, Credit, Versement, Remise FROM Clients";
                var conditions = new List<string>();
                conditions.Add("(IsActive IS NULL OR IsActive = 1)");
                if (clientID.HasValue)
                {
                    conditions.Add("ID_Client = @clientID");
                    parms.Add(new FbParameter("@clientID", clientID.Value));
                }
                if (!string.IsNullOrEmpty(search))
                {
                    conditions.Add("(LOWER(Nom_Client) LIKE @searchPattern OR LOWER(Telephone) LIKE @searchPattern)");
                    parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
                }
                if (conditions.Count > 0)
                    sql += " WHERE " + string.Join(" AND ", conditions);
                sql += " ORDER BY Nom_Client";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                decimal totalGlobalCredit;
                if (clientID.HasValue && dt.Rows.Count == 1)
                    totalGlobalCredit = ToDec(dt.Rows[0]["Credit"]);
                else
                {
                    DataTable dtG = await DatabaseService.QueryAsync("SELECT SUM(Credit) FROM Clients WHERE (IsActive IS NULL OR IsActive = 1)");
                    totalGlobalCredit = dtG.Rows.Count > 0 && dtG.Rows[0][0] != DBNull.Value ? ToDec(dtG.Rows[0][0]) : 0m;
                }

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Summary_Customers_{uniqueId}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<SupplierSummaryItem>();
                    foreach (DataRow r in dt.Rows)
                    {
                        items.Add(new SupplierSummaryItem
                        {
                            ID = ToInt(r["ID_Client"]),
                            Name = ToStr(r["Nom_Client"]),
                            Phone = ToStr(r["Telephone"]),
                            Credit = ToDec(r["Credit"]),
                            Versement = ToDec(r["Versement"]),
                            Remise = ToDec(r["Remise"])
                        });
                    }
                    var report = new CustomerAccountReport(shop, () => Strings.client_report_debt_table_title, () => Strings.client_report_statement_full);
                    report.SummaryItems = items;
                    report.TotalGlobalCredit = totalGlobalCredit;
                    report.GeneratePdf(path);

                    if (clientID.HasValue && items.Count == 1)
                        _currentPreviewClient = items[0];
                    else
                        _currentPreviewClient = null;
                });

                pnlLoading.Visibility = Visibility.Collapsed;
                return path;
            }
            catch (Exception ex)
            {
                pnlLoading.Visibility = Visibility.Collapsed;
                MessageBox.Show(string.Format(Strings.client_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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
                        SELECT cp.Date_Versement, c.Nom_Client, cp.Notes, c.Credit, cp.Versement 
                        FROM CustomerPayments cp 
                        LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client 
                        WHERE cp.ID_Client = @id
                        ORDER BY cp.Date_Versement DESC";
                    DataTable dtPayments = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", row.ID) });

                    DataTable dtC = await DatabaseService.QueryAsync("SELECT Credit FROM Clients WHERE ID_Client = @id", new[] { new FbParameter("@id", row.ID) });
                    decimal specificCredit = dtC.Rows.Count > 0 ? ToDec(dtC.Rows[0]["Credit"]) : 0m;

                    string path = Path.Combine(Path.GetTempPath(), $"Kashf_Client_{string.Join("_", row.Name.Split(Path.GetInvalidFileNameChars()))}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                    await Task.Run(() =>
                    {
                        var items = new List<SupplierSummaryItem>();
                        foreach (DataRow r in dtPayments.Rows)
                        {
                            items.Add(new SupplierSummaryItem
                            {
                                Date = ToDateTime(r["Date_Versement"]),
                                Name = ToStr(r["Nom_Client"]),
                                Notes = ToStr(r["Notes"]),
                                GlobalCredit = ToDec(r["Credit"]),
                                Versement = ToDec(r["Versement"])
                            });
                        }
                        var report = new CustomerAccountReport(shop, () => Strings.client_report_statement_client, () => string.Format(Strings.client_report_account_statement, row.Name));
                        report.CustomerName = row.Name;
                        report.SummaryItems = items;
                        report.SpecificCustomerCredit = specificCredit;
                        report.GeneratePdf(path);
                    });

                    pnlLoading.Visibility = Visibility.Collapsed;
                    _currentPreviewClient = row;
                    DisplayPdfInPage(path);
                }
                catch (Exception ex) { MessageBox.Show(string.Format(Strings.client_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
            }
        }

        private void BtnViewPayments_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SupplierSummaryItem row && row.ID > 0)
            {
                var dlg = new PaymentListDialog(PaymentEntityType.Customer, row.ID, row.Name);
                dlg.Owner = Window.GetWindow(this);
                dlg.ShowDialog();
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

                    LoadPrinters();

                    UpdateSendButtonState(_currentPreviewClient != null && _currentPreviewClient.ID > 0);

                    headerPanel.Visibility = Visibility.Collapsed;
                    summaryCardsPanel.Visibility = Visibility.Collapsed;
                    filtersPanel.Visibility = Visibility.Collapsed;
                    dataGridPanel.Visibility = Visibility.Collapsed;
                    pdfViewerPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.client_report_pdf_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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
                _currentPreviewClient = null;
                UpdateSendButtonState(false);

                // Masquer le panneau PDF et afficher les autres éléments
                pdfViewerPanel.Visibility = Visibility.Collapsed;
                headerPanel.Visibility = Visibility.Visible;
                summaryCardsPanel.Visibility = Visibility.Visible;
                filtersPanel.Visibility = Visibility.Visible;
                dataGridPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.client_report_pdf_close_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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
                MessageBox.Show(string.Format(Strings.client_report_direct_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateSendButtonState(bool hasCustomer)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(() => UpdateSendButtonState(hasCustomer));
                return;
            }
            if (btnSendPreviewPdf == null) return;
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

                string activePdf = _currentPdfPath;
                int clientId = _currentPreviewClient?.ID ?? 0;
                string customerName = _currentPreviewClient?.Name ?? Strings.client_report_title;
                string phone = _currentPreviewClient?.Phone ?? "";
                decimal total = _currentPreviewClient?.Credit ?? 0m;
                decimal paid = _currentPreviewClient?.Versement ?? 0m;
                decimal debt = total - paid;
                if (debt <= 0 && _currentPreviewClient != null && _currentPreviewClient.Remise > 0)
                    debt = _currentPreviewClient.Remise;

                if (clientId > 0)
                {
                    try
                    {
                        var dtClient = await DatabaseService.QueryAsync("SELECT Email, Telephone, Credit, Versement FROM Clients WHERE ID_Client = @id", new[] { new FbParameter("@id", clientId) });
                        if (dtClient.Rows.Count > 0)
                        {
                            if (string.IsNullOrWhiteSpace(phone))
                                phone = dtClient.Rows[0]["Telephone"]?.ToString() ?? "";
                            if (dtClient.Rows[0]["Credit"] != DBNull.Value)
                                total = Convert.ToDecimal(dtClient.Rows[0]["Credit"]);
                            if (dtClient.Rows[0]["Versement"] != DBNull.Value)
                                paid = Convert.ToDecimal(dtClient.Rows[0]["Versement"]);
                            debt = total - paid;
                        }
                    }
                    catch { }
                }

                var dlg = new SendDebtReminderDialog(
                    clientId: clientId,
                    customerName: customerName,
                    phone: phone,
                    debt: Math.Max(0m, debt),
                    pdfPath: activePdf,
                    totalCredit: total,
                    versement: paid)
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

        private void DgvStatement_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (btnWhatsAppReminder == null) return;
            if (dgvStatement?.SelectedItem is SupplierSummaryItem item)
            {
                decimal debt = item.Credit - item.Versement;
                bool hasDebt = debt > 0;
                btnWhatsAppReminder.IsEnabled = hasDebt;
                btnWhatsAppReminder.Opacity = hasDebt ? 1.0 : 0.5;
            }
            else
            {
                btnWhatsAppReminder.IsEnabled = false;
                btnWhatsAppReminder.Opacity = 0.5;
            }
        }

        private void BtnWhatsAppReminder_Click(object sender, RoutedEventArgs e)
        {
            if (dgvStatement?.SelectedItem is SupplierSummaryItem item)
            {
                OpenWhatsAppReminder(item);
            }
        }

        private void BtnWhatsAppRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SupplierSummaryItem item)
            {
                OpenWhatsAppReminder(item);
            }
        }

        private void OpenWhatsAppReminder(SupplierSummaryItem? item)
        {
            if (item == null || item.ID <= 0) return;

            decimal totalCredit = item.Credit;
            decimal versement = item.Versement;
            decimal debt = totalCredit - versement;
            if (debt <= 0 && item.Remise > 0)
                debt = item.Remise;

            if (debt <= 0)
            {
                MessageBox.Show(Strings.client_account_not_settled, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var dlg = new SendDebtReminderDialog(
                    clientId: item.ID,
                    customerName: item.Name,
                    phone: item.Phone ?? "",
                    debt: debt,
                    pdfPath: null,
                    totalCredit: totalCredit,
                    versement: versement)
                {
                    Owner = Window.GetWindow(this)
                };

                if (dlg.ShowDialog() == true)
                {
                    if (lblReportStatus != null)
                        lblReportStatus.Text = Strings.send_invoice_sent_success;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.client_error_format, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnPrintPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentPdfPath) && File.Exists(_currentPdfPath))
            {
                var pdfViewer = new PdfViewerWindow(_currentPdfPath, Strings.print);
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

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                int? clientID = null;
                if (_currentClientId > 0) clientID = _currentClientId;

                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT ID_Client, Nom_Client, Telephone, Credit, Versement, Remise FROM Clients";
                var conditions = new List<string>();
                conditions.Add("(IsActive IS NULL OR IsActive = 1)");
                if (clientID.HasValue)
                {
                    conditions.Add("ID_Client = @clientID");
                    parms.Add(new FbParameter("@clientID", clientID.Value));
                }
                if (!string.IsNullOrEmpty(search))
                {
                    conditions.Add("(LOWER(Nom_Client) LIKE @searchPattern OR LOWER(Telephone) LIKE @searchPattern)");
                    parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
                }
                if (conditions.Count > 0)
                    sql += " WHERE " + string.Join(" AND ", conditions);
                sql += " ORDER BY Nom_Client";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                decimal totalGlobalCredit;
                if (clientID.HasValue && dt.Rows.Count == 1)
                    totalGlobalCredit = ToDec(dt.Rows[0]["Credit"]);
                else
                {
                    DataTable dtG = await DatabaseService.QueryAsync("SELECT SUM(Credit) FROM Clients WHERE (IsActive IS NULL OR IsActive = 1)");
                    totalGlobalCredit = dtG.Rows.Count > 0 && dtG.Rows[0][0] != DBNull.Value ? ToDec(dtG.Rows[0][0]) : 0m;
                }

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.settings_col_id, typeof(int));
                excelDt.Columns.Add(Strings.client_col_name, typeof(string));
                excelDt.Columns.Add(Strings.wholesale_col_phone, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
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
                        ToInt(r["ID_Client"]),
                        ToStr(r["Nom_Client"]),
                        ToStr(r["Telephone"]),
                        totalGlobalCredit,
                        credit,
                        versement,
                        remise,
                        credit - versement - remise);
                }

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Summary_Customers_{uniqueId}.xlsx");
                ExcelExportService.Export(path, excelDt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.client_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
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

        private async Task<List<SupplierSummaryItem>> GetCustomerSnapshotRowsAsync(int? clientID = null)
        {
            var rows = new List<SupplierSummaryItem>();
            string search = txtSearch?.Text?.Trim() ?? "";
            var parms = new List<FbParameter>();
            string sql = "SELECT ID_Client, Nom_Client, Telephone, Credit, Versement, Remise FROM Clients";
            var conditions = new List<string>();
            conditions.Add("(IsActive IS NULL OR IsActive = 1)");
            if (clientID.HasValue)
            {
                conditions.Add("ID_Client = @clientID");
                parms.Add(new FbParameter("@clientID", clientID.Value));
            }
            if (!string.IsNullOrEmpty(search))
            {
                conditions.Add("(LOWER(Nom_Client) LIKE @searchPattern OR LOWER(Telephone) LIKE @searchPattern)");
                parms.Add(new FbParameter("@searchPattern", $"%{search.ToLowerInvariant()}%"));
            }
            if (conditions.Count > 0)
                sql += " WHERE " + string.Join(" AND ", conditions);
            sql += " ORDER BY Nom_Client";

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            foreach (DataRow r in dt.Rows)
            {
                rows.Add(new SupplierSummaryItem
                {
                    ID = ToInt(r["ID_Client"]),
                    Name = ToStr(r["Nom_Client"]),
                    Phone = ToStr(r["Telephone"]),
                    Credit = ToDec(r["Credit"]),
                    Versement = ToDec(r["Versement"]),
                    Remise = ToDec(r["Remise"])
                });
            }
            return rows;
        }

        private async Task<List<SupplierSummaryItem>> GetPaymentRowsAsync(int clientID)
        {
            var rows = new List<SupplierSummaryItem>();
            string sql = $@"
                SELECT cp.Date_Versement, c.Nom_Client, cp.Notes, c.Credit, cp.Versement 
                FROM CustomerPayments cp 
                LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client 
                WHERE cp.ID_Client = @id
                ORDER BY cp.Date_Versement DESC";

            DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", clientID) });
            foreach (DataRow r in dt.Rows)
            {
                var row = new SupplierSummaryItem
                {
                    Date = ToDateTime(r["Date_Versement"]),
                    Name = ToStr(r["Nom_Client"]),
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
            catch { }
        }

        private string ToStr(object o) => o?.ToString() ?? "";
        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private decimal ToDec(object o) => decimal.TryParse(o?.ToString(), out decimal d) ? d : 0;
        private int ToInt(object o) => o is null || o == DBNull.Value ? 0 : Convert.ToInt32(o);
        private DateTime ToDateTime(object o)
        {
            if (o is null || o == DBNull.Value) return DateTime.MinValue;
            if (o is DateTime dt) return dt;
            string s = o.ToString()?.Trim() ?? "";
            int spaceIdx = s.LastIndexOf(' ');
            if (spaceIdx > 19 && s.IndexOf(':') > 0) s = s.Substring(0, spaceIdx);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.MinValue;
        }
    }
}
