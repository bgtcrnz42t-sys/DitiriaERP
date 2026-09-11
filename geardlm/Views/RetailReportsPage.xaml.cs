using Nexus.Services;
using Nexus.Resources;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexus.Reports;
using QuestPDF.Fluent;
using FirebirdSql.Data.FirebirdClient;
using System.Diagnostics;
using System.Drawing.Printing;
using PdfiumViewer;

namespace Nexus.Views
{
    public partial class RetailReportsPage : Page
    {
        private List<SaleSummaryRowUI> _reports = new();
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private bool _isLoading;
        private bool _isUnloaded;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public RetailReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir); FlowDirection = dir;
            dpFrom.SelectedDate = DateTime.Now.AddMonths(-1);
            dpFrom.DisplayDateEnd = DateTime.Today;
            dpTo.SelectedDate = DateTime.Now;
            dpTo.DisplayDateEnd = DateTime.Today;
            EnforceDateConstraints();
            
            this.Loaded += RetailReportsPage_Loaded;
            this.Unloaded += RetailReportsPage_Unloaded;
        }

        private async void RetailReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            dpFrom.SelectedDateChanged += OnDateChanged;
            dpTo.SelectedDateChanged += OnDateChanged;

            await LoadReportDataAsync();
        }

        private void RetailReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= RetailReportsPage_Loaded;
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

        private async void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            txtSearchHint.Visibility = Visibility.Visible;
            btnClearSearch.Visibility = Visibility.Collapsed;
            await LoadReportDataAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadReportDataAsync();
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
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
            await _loadLock.WaitAsync();
            try
            {
                if (_isUnloaded) return;
                _isLoading = true;
                UpdateLoadingState();
                if (dgvSales == null || dpFrom == null || dpTo == null) return;

                if (dpFrom.SelectedDate.HasValue && dpTo.SelectedDate.HasValue && dpFrom.SelectedDate.Value > dpTo.SelectedDate.Value)
                    return;

                _reports.Clear();

            try
            {
                DateTime fromDate = dpFrom.SelectedDate ?? DateTime.Now.AddMonths(-1);
                DateTime toDate = (dpTo.SelectedDate ?? DateTime.Now).Date;
                string search = txtSearch.Text.Trim();

                string sql = @"
                    SELECT 
                        dv.Transaction as ID,
                        dv.Date_Vente as SaleDate,
                        dv.NClient as ClientName,
                        dv.Montant as Montant
                    FROM Dvente dv
                    WHERE dv.Date_Vente >= @from AND dv.Date_Vente < @to
                    ORDER BY dv.Date_Vente DESC";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[]
                {
                    new FbParameter("@from", fromDate),
                    new FbParameter("@to", toDate.AddDays(1))
                });

                foreach (DataRow r in dt.Rows)
                {
                    DateTime sDate = ToDateTime(r["SaleDate"]);

                    string inv = r["ID"]?.ToString() ?? "";
                    string client = r["ClientName"]?.ToString() ?? "";

                    if (!string.IsNullOrEmpty(search))
                    {
                        if (!inv.Contains(search, StringComparison.OrdinalIgnoreCase) && 
                            !client.Contains(search, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    _reports.Add(new SaleSummaryRowUI
                    {
                        ID = inv,
                        Date = sDate,
                        Client = client,
                        Type = Strings.retail_report_detail_type,
                        Montant = ToDec(r["Montant"])
                    });
                }

                dgvSales.ItemsSource = null;
                dgvSales.ItemsSource = _reports;
                txtTotalAmount.Text = string.Format(Strings.currency_format, _reports.Sum(x => x.Montant));
                txtCount.Text = _reports.Count.ToString();
                lblReportStatus.Text = string.Format(Strings.retail_report_transactions_count, _reports.Count);

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _reports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.retail_report_load_error, ex.Message)); }
            }
            finally
            {
                _isLoading = false;
                UpdateLoadingState();
                _loadLock.Release();
            }
        }

        private async void BtnPrintReport_Click(object sender, RoutedEventArgs e)
        {
            var path = await BuildReportPdfAsync();
            if (path != null)
                DisplayPdfInPage(path);
        }

        private async void BtnPrintNow_Click(object sender, RoutedEventArgs e)
        {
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
                MessageBox.Show(Strings.retail_report_nothing_print_period, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    var invoiceNumbers = _reports.Select(r => r.ID).ToList();

                    string formattedInvoices = string.Join("','", invoiceNumbers.Select(id => id.Replace("'", "''")));
                    string sql = $@"
                        SELECT 
                            vd.Designation, 
                            vd.Reference, 
                            vd.Marque, 
                            vd.Quant, 
                            vd.Unit,
                            vd.Prix_Detail as Price,
                            vd.Date_Vente,
                            s.Code_barres,
                            s.Category
                        FROM VentesD vd
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vd.ID_Article, 0) OR s.Reference = vd.Reference
                        WHERE vd.Transaction IN ('{formattedInvoices}')";
                    
                    DataTable dt = await DatabaseService.QueryAsync(sql);

                    var shop = await GetShopSettings();
                    var fromDateStr = dpFrom.SelectedDate?.ToString("dd/MM/yyyy");
                    var toDateStr = dpTo.SelectedDate?.ToString("dd/MM/yyyy");
                    var searchText = txtSearch.Text;

                    string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string path = Path.Combine(Path.GetTempPath(), $"Rapport_Ventes_Detail_{uniqueId}.pdf");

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
                                Price = ToDec(r["Price"]),
                                Qty = ToDec(r["Quant"]),
                                Date = ToDateTime(r["Date_Vente"])
                            })
                            .ToList();

                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.retail_report_print_title,
                            () =>
                            {
                                var f = string.Format(Strings.purchase_report_period_footer, fromDateStr, toDateStr);
                                if (!string.IsNullOrEmpty(searchText))
                                    f += string.Format(Strings.purchase_report_filter_footer, searchText);
                                return f;
                            },
                            false);
                        doc.ShowInvoiceSummaryColumns = false;
                        doc.ShowClientInfo = false;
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

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_reports.Count == 0)
            {
                MessageBox.Show(Strings.retail_report_nothing_print_period, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    var invoiceNumbers = _reports.Select(r => r.ID).ToList();

                    string formattedInvoices = string.Join("','", invoiceNumbers.Select(id => id.Replace("'", "''")));
                    string sql = $@"
                        SELECT 
                            vd.Designation, 
                            vd.Reference, 
                            vd.Marque, 
                            vd.Quant, 
                            vd.Unit,
                            vd.Prix_Detail as Price,
                            vd.Date_Vente,
                            s.Code_barres,
                            s.Category
                        FROM VentesD vd
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vd.ID_Article, 0) OR s.Reference = vd.Reference
                        WHERE vd.Transaction IN ('{formattedInvoices}')";
                    
                    DataTable dt = await DatabaseService.QueryAsync(sql);

                    var excelDt = new DataTable();
                    excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                    excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                    excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                    excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                    excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                    excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                    excelDt.Columns.Add(Strings.stock_col_retail_price, typeof(decimal));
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
                            ToDec(r["Price"]),
                            ToDec(r["Quant"]),
                            ToDateTime(r["Date_Vente"]).ToString("dd/MM/yyyy"));
                    }

                    string path = ExcelExportService.CreateTempPath("Rapport_Retail");
                    ExcelExportService.Export(path, excelDt);
                    ExcelExportService.OpenFile(path);
                    MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.purchase_report_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private async void BtnDeleteInvoice_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is not SaleSummaryRowUI row)
            {
                MessageBox.Show(Strings.retail_report_select_invoice_delete, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                string.Format(Strings.purchase_report_confirm_delete, row.ID, row.Client, $"{row.Montant:N2} DA") +
                "\n\n? " + "\u0633\u064A\u062A\u0645 \u062D\u0630\u0641 \u062C\u0645\u064A\u0639 \u0627\u0644\u0645\u0628\u064A\u0639\u0627\u062A \u0648\u0627\u0633\u062A\u0631\u062C\u0627\u0639 \u0627\u0644\u0643\u0645\u064A\u0627\u062A \u0625\u0644\u0649 \u0627\u0644\u0645\u062E\u0632\u0646",
                Strings.purchase_report_delete_title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                DataTable dtDetails = await DatabaseService.QueryAsync(
                    "SELECT ID_Detail FROM Dvente WHERE Transaction = @id",
                    new[] { new FbParameter("@id", row.ID) });

                List<int> detailIds = new List<int>();
                foreach (DataRow dr in dtDetails.Rows)
                    detailIds.Add(Convert.ToInt32(dr["ID_Detail"]));

                await DatabaseService.ExecuteAsync(
                    "DELETE FROM Dvente WHERE Transaction = @id",
                    new[] { new FbParameter("@id", row.ID) });

                string trxNo = row.ID;
                foreach (int detailId in detailIds)
                {
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)",
                        new[] {
                            new FbParameter("@table", "Dvente"),
                            new FbParameter("@op", "DELETE"),
                            new FbParameter("@affId", detailId),
                            new FbParameter("@newVal", trxNo),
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

                    // Load printers
                    LoadPrinters();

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

        private void DgvSales_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool hasSelection = dgvSales.SelectedItem is SaleSummaryRowUI;
            btnPrintInvoice.IsEnabled = hasSelection;
            btnViewInvoice.IsEnabled = hasSelection;
            btnViewDetails.IsEnabled = hasSelection;
        }

        private async void BtnPrintInvoice_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI row)
            {
                await PrintSpecificRetailInvoiceAsync(row.ID);
            }
        }

        // Adds the TVA columns (Prix_HT / TVA_TAUX) to a VentesD SELECT only when the
        // current database actually has them (older databases may not).
        private async Task<string> BuildVentesDTvaColumnsAsync()
        {
            bool hasPrixHt = await DatabaseService.TableHasColumnAsync("VentesD", "Prix_HT");
            bool hasTvaTaux = await DatabaseService.TableHasColumnAsync("VentesD", "TVA_TAUX");
            string cols = "";
            if (hasPrixHt) cols += ", vd.Prix_HT as PrixHT";
            if (hasTvaTaux) cols += ", vd.TVA_TAUX as TvaRate";
            return cols;
        }

        private async Task PrintSpecificRetailInvoiceAsync(string transactionId)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    // Specific individual ticket query displaying Customer Number
                    string tvaCols = await BuildVentesDTvaColumnsAsync();
                    string sql = @"
                        SELECT 
                            vd.Transaction as N_Facture, 
                            vd.Designation, 
                            vd.Reference, 
                            vd.Marque, 
                            master.NClient as ClientName, 
                            vd.Quant, 
                            vd.Unit,
                            vd.Prix_Detail as Price, 
                            (vd.Quant * vd.Prix_Detail) as Montant, 
                            vd.Date_Vente,
                            s.Code_barres,
                            s.Category" + tvaCols + @"
                        FROM VentesD vd
                        INNER JOIN Dvente master ON vd.Transaction = master.Transaction
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vd.ID_Article, 0) OR s.Reference = vd.Reference
                        WHERE vd.Transaction = @id";
                    
                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", transactionId) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    string safeId = string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Ticket_{safeId}.pdf");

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
                                Qty = ToDec(r["Quant"]),
                                Price = ToDec(r["Price"]),
                                PriceHT = ToColDec(dt, r, "PrixHT", ToDec(r["Price"])),
                                TvaRate = ToColDec(dt, r, "TvaRate", 0m),
                                Unit = ToStr(r["Unit"]),
                                Date = ToDateTime(r["Date_Vente"])
                            });
                        }

                        var invSettings = PrintSettingsManager.GetSettings();
                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.retail_report_ticket_title,
                            () => string.Format(Strings.retail_report_ticket_no_format, transactionId),
                            true);
                        doc.ShowClientInfo = false;
                        doc.ShowPriceHtColumn = invSettings.InvoiceShowPriceHtColumn;
                        doc.ShowTvaRateColumn = invSettings.InvoiceShowTvaRateColumn;
                        doc.SaleTotalTtc = invSettings.InvoiceSaleTotalTtc;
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
                        string ticketPath = await BuildRetailTicketFileAsync(items, shop, transactionId,
                            () => Strings.retail_report_ticket_title,
                            () => string.Format(Strings.retail_report_ticket_no_format, transactionId));
                        var pdfViewer = new PdfViewerWindow(path, string.Format(Strings.retail_report_ticket_no_format, transactionId), ticketPath,
                            new PdfViewerWindow.SaleInvoiceContext
                            {
                                Items = items,
                                Shop = shop,
                                TitleFactory = () => Strings.retail_report_ticket_title,
                                SubTitleFactory = () => string.Format(Strings.retail_report_ticket_no_format, transactionId),
                                ShowClientInfo = false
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
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.retail_report_ticket_print_error, ex.Message)); }
        }

        private async Task<string> BuildRetailTicketFileAsync(List<WholesaleSaleItem> items, ShopInfo shop, string transactionId, Func<string> titleFactory, Func<string> subtitleFactory)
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

                string safeId = string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(Path.GetTempPath(), $"TicketThermal_{safeId}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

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

        private async void BtnViewInvoice_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI row)
            {
                await ViewSpecificRetailInvoiceAsync(row.ID);
            }
        }

        private async Task ViewSpecificRetailInvoiceAsync(string transactionId)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                try
                {
                    string tvaCols = await BuildVentesDTvaColumnsAsync();
                    string sql = @"
                        SELECT 
                            vd.Transaction as N_Facture, 
                            vd.Designation, 
                            vd.Reference, 
                            vd.Marque, 
                            master.NClient as ClientName, 
                            vd.Quant, 
                            vd.Unit,
                            vd.Prix_Detail as Price, 
                            (vd.Quant * vd.Prix_Detail) as Montant, 
                            vd.Date_Vente,
                            s.Code_barres,
                            s.Category" + tvaCols + @"
                        FROM VentesD vd
                        INNER JOIN Dvente master ON vd.Transaction = master.Transaction
                        LEFT JOIN Stock s ON s.ID_Article = COALESCE(vd.ID_Article, 0) OR s.Reference = vd.Reference
                        WHERE vd.Transaction = @id";

                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", transactionId) });

                    if (dt.Rows.Count == 0) return;

                    var shop = await GetShopSettings();
                    var transId = transactionId;

                    string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string safeId = string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(Path.GetTempPath(), $"Ticket_{safeId}_{uniqueId}.pdf");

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
                                Qty = ToDec(r["Quant"]),
                                Price = ToDec(r["Price"]),
                                PriceHT = ToColDec(dt, r, "PrixHT", ToDec(r["Price"])),
                                TvaRate = ToColDec(dt, r, "TvaRate", 0m),
                                Unit = ToStr(r["Unit"]),
                                Date = ToDateTime(r["Date_Vente"])
                            });
                        }

                        var invSettings = PrintSettingsManager.GetSettings();
                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Strings.retail_report_ticket_title,
                            () => string.Format(Strings.retail_report_ticket_detail_format, transId),
                            true);
                        doc.ShowClientInfo = false;
                        doc.ShowPriceHtColumn = invSettings.InvoiceShowPriceHtColumn;
                        doc.ShowTvaRateColumn = invSettings.InvoiceShowTvaRateColumn;
                        doc.SaleTotalTtc = invSettings.InvoiceSaleTotalTtc;
                        doc.GeneratePdf(path);
                    });

                    DisplayPdfInPage(path);
                }
                finally
                {
                    pnlLoading.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.retail_report_ticket_display_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnViewDetails_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSales.SelectedItem is SaleSummaryRowUI row)
            {
                try
                {
                    // Specific individual ticket query displaying Customer Number
                    string sql = @"
                        SELECT 
                            vd.Transaction as N_Facture, 
                            vd.Designation, 
                            vd.Reference, 
                            vd.Marque, 
                            vd.Unit,
                            master.NClient as ClientName, 
                            vd.Quant, 
                            vd.Prix_Detail as Price, 
                            vd.Montant, 
                            vd.Date_Vente
                        FROM VentesD vd
                        INNER JOIN Dvente master ON vd.Transaction = master.Transaction
                        WHERE vd.Transaction = @id";

                    DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", row.ID) });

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
                            Price = ToDec(r["Price"])
                        });
                    }

                    if (!items.Any()) return;

                    var dialog = new InvoiceDetailsDialog(
                        Strings.retail_report_detail_dialog_title,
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
            catch { }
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

        private async Task<ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private string ToStr(object o) => o?.ToString() ?? "";
        private decimal ToDec(object o) => decimal.TryParse(o?.ToString(), out decimal d) ? d : 0;
        private decimal ToColDec(System.Data.DataTable dt, System.Data.DataRow r, string name, decimal fallback)
        {
            foreach (System.Data.DataColumn c in dt.Columns)
            {
                if (string.Equals(c.ColumnName, name, StringComparison.OrdinalIgnoreCase))
                    return ToDec(r[c]);
            }
            return fallback;
        }
        private DateTime ToDateTime(object o)
        {
            if (o is null || o == DBNull.Value) return DateTime.MinValue;
            if (o is DateTime dt) return dt;
            string s = o.ToString().Trim();
            int spaceIdx = s.LastIndexOf(' ');
            if (spaceIdx > 19 && s.IndexOf(':') > 0)
                s = s.Substring(0, spaceIdx);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.MinValue;
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
