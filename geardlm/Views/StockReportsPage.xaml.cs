using Nexus.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Nexus.Reports;
using Nexus.Resources;
using QuestPDF.Fluent;
using System.Drawing.Printing;
using PdfiumViewer;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Views
{
    public partial class StockReportsPage : Page
    {
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private bool _isLoading;
        private bool _isUnloaded;
        private string _currentCategory = "";
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public StockReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir); FlowDirection = dir;
            Loaded += StockReportsPage_Loaded;
            Unloaded += StockReportsPage_Unloaded;
        }

        private async void StockReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            await LoadGridDataAsync();
            await RefreshCategoryFilterAsync();
            await ConfigureModeAsync();
            UpdateCardsFromGrid();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
        }

        private async Task RefreshCategoryFilterAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Category FROM Stock WHERE Category IS NOT NULL AND Category != '' ORDER BY Category");
                var categories = new List<string> { Strings.stock_all_categories };
                foreach (DataRow r in dt.Rows)
                {
                    string c = r["Category"]?.ToString()?.Trim() ?? "";
                    if (c.Length > 0) categories.Add(c);
                }
                if (cmbCategoryFilter == null) return;
                string currentSelection = cmbCategoryFilter.SelectedItem as string ?? Strings.stock_all_categories;
                cmbCategoryFilter.SelectionChanged -= CmbCategoryFilter_SelectionChanged;
                cmbCategoryFilter.ItemsSource = categories;
                cmbCategoryFilter.SelectedItem = currentSelection;
                cmbCategoryFilter.SelectionChanged += CmbCategoryFilter_SelectionChanged;
            }
            catch
            {
                // Category column missing or offline — leave filter empty.
            }
        }

        private void StockReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= StockReportsPage_Loaded;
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
            _loadLock?.Dispose();
        }

        private Task ConfigureModeAsync()
        {
            colWholesalePrice.Visibility = Visibility.Visible;
            colSalePrice.Header = Strings.stock_col_retail_price;
            return Task.CompletedTask;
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
                if (dgvStock == null || cbStockState == null) return;
            var items = await GetFilteredItemsAsync();
            dgvStock.ItemsSource = items;
            
            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            
            if (lblProductCount != null)
                lblProductCount.Text = string.Format(Strings.stock_reports_lines, items.Count);
            UpdateCardsFromGrid();
            _isLoading = false;
            UpdateLoadingState();
            }
            finally { _loadLock.Release(); }
        }

        private void UpdateCardsFromGrid()
        {
            var items = dgvStock.ItemsSource as System.Collections.IList;
            if (items == null) return;
            decimal totalCost = 0, totalSale = 0;
            int shortageCount = 0;

            foreach (var item in items)
            {
                if (item is StockReportItem si)
                {
                    totalCost += si.Quant * si.PrixAchat;
                    totalSale += si.Quant * si.PrixGros;
                    if (si.Quant <= si.StockMin)
                        shortageCount++;
                }
            }
            txtCardCost.Text = string.Format(Strings.stock_report_currency_format, totalCost);
            txtCardSale.Text = string.Format(Strings.stock_report_currency_format, totalSale);
            txtCardMargin.Text = string.Format(Strings.stock_report_currency_format, totalSale - totalCost);
            txtCardShortage.Text = shortageCount.ToString();
        }

        private async Task<List<StockReportItem>> GetFilteredItemsAsync()
        {
            if (cbStockState == null) return new List<StockReportItem>();
            
            int stateIndex = cbStockState.SelectedIndex;

            var parms = new List<FbParameter>();
            string sql = "SELECT Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail FROM Stock WHERE 1=1";

            string search = txtSearch?.Text?.Trim() ?? "";
            if (!string.IsNullOrEmpty(search))
            {
                sql += " AND (Designation CONTAINING @searchPattern OR Reference CONTAINING @searchPattern OR Marque CONTAINING @searchPattern)";
                parms.Add(new FbParameter("@searchPattern", search));
            }

            if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
            {
                sql += " AND Category = @category";
                parms.Add(new FbParameter("@category", _currentCategory));
            }

            if (stateIndex == 1) // Rupture
                sql += " AND Quant <= 0";
            else if (stateIndex == 2) // Alerte (<= Min)
                sql += " AND Quant <= Stock_Min";
            else if (stateIndex == 3) // Dispo (> Min)
                sql += " AND Quant > Stock_Min";

            sql += " ORDER BY Designation";

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            var items = new List<StockReportItem>();
            foreach (DataRow r in dt.Rows)
            {
                items.Add(new StockReportItem {
                    Reference = ToStr(r["Reference"]),
                    CodeBarres = ToStr(r["Code_barres"]),
                    Designation = ToStr(r["Designation"]),
                    Rayon = ToStr(r["Marque"]),
                    Category = ToStr(r["Category"]),
                    Unit = ToStr(r["Unit"]),
                    Quant = ToDec(r["Quant"]),
                    StockMin = ToDec(r["Stock_Min"]),
                    PrixAchat = ToDec(r["Prix_Achat"]),
                    PrixGros = ToDec(r["Prix_Gros"]),
                    PrixVente = ToDec(r["Prix_Detail"])
                });
            }
            return items;
        }

        private async void CbStockState_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (this.IsLoaded)
                await LoadGridDataAsync();
        }

        private async void CmbCategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbCategoryFilter != null && cmbCategoryFilter.SelectedItem is string selected)
                _currentCategory = selected;
            if (this.IsLoaded)
                await LoadGridDataAsync();
        }

        private async void BtnPrintStock_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                var shop = await GetShopSettings();
                var stateIndex = cbStockState.SelectedIndex;
                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail FROM Stock WHERE 1=1";
                if (!string.IsNullOrEmpty(search))
                {
                    sql += " AND (Designation CONTAINING @searchPattern OR Reference CONTAINING @searchPattern OR Marque CONTAINING @searchPattern)";
                    parms.Add(new FbParameter("@searchPattern", search));
                }
                if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
                {
                    sql += " AND Category = @category";
                    parms.Add(new FbParameter("@category", _currentCategory));
                }
                if (stateIndex == 1)
                    sql += " AND Quant <= 0";
                else if (stateIndex == 2)
                    sql += " AND Quant <= Stock_Min";
                else if (stateIndex == 3)
                    sql += " AND Quant > Stock_Min";
                sql += " ORDER BY Designation";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Inventaire_Stock_{uniqueId}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<StockReportItem>();
                    foreach (DataRow r in dt.Rows)
                    {
                        items.Add(new StockReportItem
                        {
                            Reference = ToStr(r["Reference"]),
                            CodeBarres = ToStr(r["Code_barres"]),
                            Designation = ToStr(r["Designation"]),
                            Rayon = ToStr(r["Marque"]),
                            Category = ToStr(r["Category"]),
                            Unit = ToStr(r["Unit"]),
                            Quant = ToDec(r["Quant"]),
                            StockMin = ToDec(r["Stock_Min"]),
                            PrixAchat = ToDec(r["Prix_Achat"]),
                            PrixGros = ToDec(r["Prix_Gros"]),
                            PrixVente = ToDec(r["Prix_Detail"])
                        });
                    }
                    var report = new InventoryReport(shop,
                        () => Strings.stock_reports_inventory_title,
                        () => stateIndex switch
                        {
                            0 => Strings.stock_reports_status_all,
                            1 => Strings.stock_reports_status_out_of_stock,
                            2 => Strings.stock_reports_status_alert,
                            3 => Strings.stock_reports_status_available,
                            _ => ""
                        },
                        items);
                    report.GeneratePdf(path);
                });

                pnlLoading.Visibility = Visibility.Collapsed;
                DisplayPdfInPage(path);
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.stock_reports_error_print, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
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
                MessageBox.Show(string.Format(Strings.stock_report_error_direct_print, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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

                    // Charger la liste des imprimantes
                    LoadPrinters();

                    // Masquer les autres éléments et afficher le PDF
                    headerPanel.Visibility = Visibility.Collapsed;
                    summaryCardPanel.Visibility = Visibility.Collapsed;
                    filtersPanel.Visibility = Visibility.Collapsed;
                    dataGridPanel.Visibility = Visibility.Collapsed;
                    pdfViewerPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.stock_report_error_pdf_display, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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

                // Masquer le panneau PDF et afficher les autres éléments
                pdfViewerPanel.Visibility = Visibility.Collapsed;
                headerPanel.Visibility = Visibility.Visible;
                summaryCardPanel.Visibility = Visibility.Visible;
                filtersPanel.Visibility = Visibility.Visible;
                dataGridPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.stock_report_error_pdf_close, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnPrintPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentPdfPath) && File.Exists(_currentPdfPath))
            {
                var pdfViewer = new PdfViewerWindow(_currentPdfPath, Strings.stock_report_print_title);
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
                var shop = await GetShopSettings();
                var title = Strings.stock_reports_inventory_title;
                var stateIndex = cbStockState.SelectedIndex;
                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail FROM Stock WHERE 1=1";
                if (!string.IsNullOrEmpty(search))
                {
                    sql += " AND (Designation CONTAINING @searchPattern OR Reference CONTAINING @searchPattern OR Marque CONTAINING @searchPattern)";
                    parms.Add(new FbParameter("@searchPattern", search));
                }
                if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
                {
                    sql += " AND Category = @category";
                    parms.Add(new FbParameter("@category", _currentCategory));
                }
                if (stateIndex == 1)
                    sql += " AND Quant <= 0";
                else if (stateIndex == 2)
                    sql += " AND Quant <= Stock_Min";
                else if (stateIndex == 3)
                    sql += " AND Quant > Stock_Min";
                sql += " ORDER BY Designation";
                DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Inventaire_Stock_{uniqueId}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<StockReportItem>();
                    foreach (DataRow r in dt.Rows)
                    {
                        items.Add(new StockReportItem
                        {
                            Reference = ToStr(r["Reference"]),
                            CodeBarres = ToStr(r["Code_barres"]),
                            Designation = ToStr(r["Designation"]),
                            Rayon = ToStr(r["Marque"]),
                            Category = ToStr(r["Category"]),
                            Unit = ToStr(r["Unit"]),
                            Quant = ToDec(r["Quant"]),
                            StockMin = ToDec(r["Stock_Min"]),
                            PrixAchat = ToDec(r["Prix_Achat"]),
                            PrixGros = ToDec(r["Prix_Gros"]),
                            PrixVente = ToDec(r["Prix_Detail"])
                        });
                    }

                    var report = new InventoryReport(shop,
                        () => Strings.stock_reports_inventory_title,
                        () => stateIndex switch
                        {
                            0 => Strings.stock_reports_status_all,
                            1 => Strings.stock_reports_status_out_of_stock,
                            2 => Strings.stock_reports_status_alert,
                            3 => Strings.stock_reports_status_available,
                            _ => ""
                        },
                        items);
                    report.GeneratePdf(path);
                });

                pnlLoading.Visibility = Visibility.Collapsed;

                var printSettings = PrintSettingsManager.GetSettings();
                if (printSettings.SkipPrintDialog && !string.IsNullOrEmpty(printSettings.DefaultPrinter))
                {
                    await PrintDirectly(path, printSettings);
                }
                else
                {
                    var pdfViewer = new PdfViewerWindow(path, title);
                    pdfViewer.Owner = Window.GetWindow(this);
                    pdfViewer.ShowDialog();
                }
            }
            catch (Exception ex) { MessageBox.Show(string.Format(Strings.stock_reports_error_print, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            txtSearchHint.Visibility = Visibility.Visible;
            btnClearSearch.Visibility = Visibility.Collapsed;
            txtSearch.Focus();
            _ = LoadGridDataAsync();
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
                
            if (!this.IsLoaded) return;

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            try { await Task.Delay(250, token); }
            catch (TaskCanceledException) { return; }

            await LoadGridDataAsync();
        }

        private async Task<ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private string ToStr(object o) => o?.ToString() ?? "";
        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (pnlEmptyState != null && _isLoading)
                pnlEmptyState.Visibility = Visibility.Collapsed;
        }

        private decimal ToDec(object o) => decimal.TryParse(o?.ToString(), out decimal d) ? d : 0;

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
                MessageBox.Show(string.Format(Strings.stock_reports_error_printer, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
