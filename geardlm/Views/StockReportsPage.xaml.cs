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
using System.Windows.Input;
using Nexus.Reports;
using Nexus.Resources;
using QuestPDF.Fluent;
using System.Drawing.Printing;
using PdfiumViewer;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Views
{
    public partial class StockReportsPage : Page, IRefreshableTab
    {
        private string? _currentPdfPath = null;
        private PdfDocument? _currentPdfDocument = null;
        private bool _isLoading;
        private bool _isUnloaded;
        private string _currentCategory = "";
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;
        private const int PageSize = 50;
        private int _currentPage;
        private bool _isLoadingMore;
        private bool _hasMore = true;
        private System.Collections.ObjectModel.ObservableCollection<StockReportItem> _rows = new();

        private int _knownCheckMaxId;
        private long _knownCheckCount;
        private decimal _knownCheckSum;
        private int _refreshRunning;
        private System.Windows.Threading.DispatcherTimer? _stockRefreshTimer;

        public StockReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir); FlowDirection = dir;

            _stockRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _stockRefreshTimer.Tick += RefreshStockTimer_Tick;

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
            _stockRefreshTimer?.Start();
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
            _stockRefreshTimer?.Stop();
            _stockRefreshTimer = null;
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

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded || _isUnloaded) return;
            await LoadGridDataAsync();
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private Task ConfigureModeAsync()
        {
            colWholesalePrice.Visibility = Visibility.Visible;
            colSalePrice.Header = Strings.stock_col_retail_price;
            return Task.CompletedTask;
        }

        private async Task LoadGridDataAsync()
        {
            await LoadPageAsync(0);
        }

        private async void RefreshStockTimer_Tick(object? sender, EventArgs e)
        {
            if (_isLoading || _isLoadingMore || _isUnloaded || _refreshRunning == 1)
            {
                _stockRefreshTimer?.Stop(); _stockRefreshTimer?.Start();
                return;
            }
            await RefreshStockIfChangedAsync();
        }

        private async Task RefreshStockIfChangedAsync()
        {
            if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0) return;
            try
            {
                DataTable probe = await DatabaseService.QueryAsync(
                    "SELECT COALESCE(MAX(ID_Article),0) AS M, COUNT(*) AS C, COALESCE(SUM(Quant),0) AS S FROM Stock");
                if (probe.Rows.Count == 0) return;
                int maxId = ToInt(probe.Rows[0]["M"]);
                long count = Convert.ToInt64(probe.Rows[0]["C"]);
                decimal sum = ToDec(probe.Rows[0]["S"]);

                if (maxId == _knownCheckMaxId && count == _knownCheckCount && sum == _knownCheckSum)
                    return;

                _knownCheckMaxId = maxId;
                _knownCheckCount = count;
                _knownCheckSum = sum;

                await RefreshGridSilentlyAsync();
            }
            catch
            {
                // Best-effort background refresh only.
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRunning, 0);
            }
        }

        private async Task RefreshGridSilentlyAsync()
        {
            if (_rows.Count == 0) return;

            string where = "1=1";
            string search = txtSearch?.Text?.Trim() ?? "";
            if (!string.IsNullOrEmpty(search))
            {
                where += " AND (Code_barres = @searchPattern OR Reference STARTING WITH @searchPattern OR Designation CONTAINING @searchPattern)";
            }
            if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
            {
                where += " AND Category = @category";
            }
            int stateIndex = cbStockState?.SelectedIndex ?? 0;
            if (stateIndex == 1)
                where += " AND Quant <= 0";
            else if (stateIndex == 2)
                where += " AND Quant <= Stock_Min";
            else if (stateIndex == 3)
                where += " AND Quant > Stock_Min";

            var parms = new List<FbParameter>();
            if (!string.IsNullOrEmpty(search))
                parms.Add(new FbParameter("@searchPattern", search));
            if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
                parms.Add(new FbParameter("@category", _currentCategory));

            string sql = $"""
                SELECT FIRST {_rows.Count} SKIP 0
                       ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit,
                       Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail
                FROM Stock WHERE {where}
                ORDER BY Designation
                """;

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());

            int pageIdx = 0;
            var currentById = _rows.ToDictionary(r => r.ID_Article, r => r);
            var ordered = new List<StockReportItem>(dt.Rows.Count);
            var seen = new HashSet<int>();
            foreach (DataRow r in dt.Rows)
            {
                int id = ToInt(r["ID_Article"]);
                if (seen.Add(id))
                {
                    if (currentById.TryGetValue(id, out var existing))
                    {
                        existing.Reference = ToStr(r["Reference"]);
                        existing.CodeBarres = ToStr(r["Code_barres"]);
                        existing.Designation = ToStr(r["Designation"]);
                        existing.Rayon = ToStr(r["Marque"]);
                        existing.Category = ToStr(r["Category"]);
                        existing.Unit = ToStr(r["Unit"]);
                        existing.Quant = ToDec(r["Quant"]);
                        existing.StockMin = ToDec(r["Stock_Min"]);
                        existing.PrixAchat = ToDec(r["Prix_Achat"]);
                        existing.PrixGros = ToDec(r["Prix_Gros"]);
                        existing.PrixVente = ToDec(r["Prix_Detail"]);
                        ordered.Add(existing);
                    }
                    else
                    {
                        ordered.Add(new StockReportItem
                        {
                            ID_Article = id,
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
                    pageIdx++;
                }
            }

            _rows = new System.Collections.ObjectModel.ObservableCollection<StockReportItem>(ordered);
            dgvStock.ItemsSource = _rows;
            _hasMore = pageIdx >= PageSize;

            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (lblProductCount != null)
                lblProductCount.Text = string.Format(Strings.stock_reports_lines, _rows.Count);
            UpdateCardsFromGrid();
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

        private async Task LoadPageAsync(int page, bool append = false)
        {
            if (_isUnloaded) return;
            await _loadLock.WaitAsync();
            try
            {
                if (_isUnloaded) return;
                _isLoading = !append || _rows.Count == 0;
                if (append) _isLoadingMore = true;
                UpdateLoadingState();
                if (dgvStock == null || cbStockState == null)
                {
                    _isLoading = false;
                    _isLoadingMore = false;
                    UpdateLoadingState();
                    return;
                }

                int stateIndex = cbStockState.SelectedIndex;
                string search = txtSearch?.Text?.Trim() ?? "";

                string where = "1=1";
                if (!string.IsNullOrEmpty(search))
                {
                    where += " AND (Code_barres = @searchPattern OR Reference STARTING WITH @searchPattern OR Designation CONTAINING @searchPattern)";
                }
                if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
                {
                    where += " AND Category = @category";
                }
                if (stateIndex == 1)
                    where += " AND Quant <= 0";
                else if (stateIndex == 2)
                    where += " AND Quant <= Stock_Min";
                else if (stateIndex == 3)
                    where += " AND Quant > Stock_Min";

                FbParameter[] BuildParms()
                {
                    var list = new List<FbParameter>();
                    if (!string.IsNullOrEmpty(search))
                        list.Add(new FbParameter("@searchPattern", search));
                    if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories)
                        list.Add(new FbParameter("@category", _currentCategory));
                    return list.ToArray();
                }

                if (!append)
                {
                    _currentPage = 0;
                    _hasMore = true;
                }

                int skip = page * PageSize;
                string sql = $"""
                    SELECT FIRST {PageSize} SKIP {skip}
                           ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit,
                           Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail
                    FROM Stock WHERE {where}
                    ORDER BY Designation
                    """;

                DataTable dt = await DatabaseService.QueryAsync(sql, BuildParms());
                var newRows = new List<StockReportItem>();
                foreach (DataRow r in dt.Rows)
                {
                    newRows.Add(new StockReportItem
                    {
                        ID_Article = ToInt(r["ID_Article"]),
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

                if (append)
                {
                    foreach (var n in newRows) _rows.Add(n);
                }
                else
                {
                    _rows = new System.Collections.ObjectModel.ObservableCollection<StockReportItem>(newRows);
                }
                dgvStock.ItemsSource = _rows;
                _hasMore = newRows.Count >= PageSize;

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (lblProductCount != null)
                    lblProductCount.Text = string.Format(Strings.stock_reports_lines, _rows.Count);
                UpdateCardsFromGrid();
                _currentPage = page;
            }
            finally
            {
                _isLoading = false;
                _isLoadingMore = false;
                UpdateLoadingState();
                _loadLock.Release();
            }
        }

        private async void DgvStock_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isLoading || _isLoadingMore) return;
            if (e.VerticalChange <= 0) return;
            if (!_hasMore) return;

            var sv = sender as ScrollViewer ?? FindScrollViewer(dgvStock);
            if (sv == null) return;
            if (sv.VerticalOffset >= sv.ScrollableHeight - 300)
                await LoadPageAsync(_currentPage + 1, append: true);
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            if (root is ScrollViewer sv) return sv;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = FindScrollViewer(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                if (child != null) return child;
            }
            return null;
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
            var path = await BuildStockPdfAsync();
            if (path != null)
                DisplayPdfInPage(path);
        }

        private async void BtnPrintNow_Click(object sender, RoutedEventArgs e)
        {
            var path = await BuildStockPdfAsync();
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

        private async Task<string?> BuildStockPdfAsync()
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
                    sql += " AND (Code_barres = @searchPattern OR Reference STARTING WITH @searchPattern OR Designation CONTAINING @searchPattern)";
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
                return path;
            }
            catch (Exception ex)
            {
                pnlLoading.Visibility = Visibility.Collapsed;
                MessageBox.Show(string.Format(Strings.stock_reports_error_print, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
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

        private bool? _stockHasTvaColumn;

        private async Task<bool> StockHasTvaColumnAsync()
        {
            if (_stockHasTvaColumn == null)
                _stockHasTvaColumn = await DatabaseService.TableHasColumnAsync("STOCK", "TVA");
            return _stockHasTvaColumn.Value;
        }

        private async void DgvStock_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && dgvStock.SelectedItem is StockReportItem row)
            {
                e.Handled = true;
                await OpenEditProductAsync(row);
            }
        }

        private async void DgvStock_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as FrameworkElement;
            if (element == null) return;

            var row = FindAncestor<DataGridRow>(element);
            if (row == null) return;

            if (row.Item is StockReportItem stockRow)
                await OpenEditProductAsync(stockRow);
        }

        private static T? FindAncestor<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject? current = child;
            while (current != null && current is not T)
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            return current as T;
        }

        private async Task<bool> OpenEditProductAsync(StockReportItem item)
        {
            try
            {
                int idArticle = 0;
                decimal prix3 = 0, prix4 = 0, tva = 0;
                byte[]? imageData = null;
                bool found = false;

                await DatabaseService.ReadAsync(
                    "SELECT ID_Article, COALESCE(Prix_3,0), COALESCE(Prix_4,0), COALESCE(TVA,0), Imag FROM Stock WHERE Code_barres = @code OR Reference = @ref",
                    new FbParameter[]
                    {
                        new FbParameter("@code", item.CodeBarres),
                        new FbParameter("@ref", item.Reference)
                    },
                    reader =>
                    {
                        found = true;
                        idArticle = Convert.ToInt32(reader.GetValue(0));
                        prix3 = Convert.ToDecimal(reader.GetValue(1));
                        prix4 = Convert.ToDecimal(reader.GetValue(2));
                        tva = Convert.ToDecimal(reader.GetValue(3));
                        if (!reader.IsDBNull(4))
                        {
                            try
                            {
                                string? text = reader.GetString(4);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    imageData = Convert.FromBase64String(text);
                                    return;
                                }
                            }
                            catch { }

                            long len = reader.GetBytes(4, 0, null, 0, 0);
                            if (len > 0)
                            {
                                var data = new byte[len];
                                reader.GetBytes(4, 0, data, 0, (int)len);
                                imageData = data;
                            }
                        }
                    });

                if (!found)
                {
                    await DatabaseService.ReadAsync(
                        "SELECT ID_Article FROM Stock WHERE Code_barres = @code OR Reference = @ref",
                        new FbParameter[]
                        {
                            new FbParameter("@code", item.CodeBarres),
                            new FbParameter("@ref", item.Reference)
                        },
                        reader =>
                        {
                            found = true;
                            idArticle = Convert.ToInt32(reader.GetValue(0));
                        });
                }

                if (!found || idArticle <= 0)
                    return false;

                var dialog = new ProductDialog(
                    idArticle, item.Reference, item.CodeBarres, item.Designation,
                    item.Rayon, item.Category, item.Unit, item.Quant, item.StockMin,
                    item.PrixAchat, item.PrixGros, item.PrixVente,
                    prix3, prix4, tva, imageData);
                dialog.Owner = Window.GetWindow(this);

                if (dialog.ShowDialog() == true)
                {
                    await SaveProductFromDialogAsync(dialog);
                    await LoadGridDataAsync();
                    UpdateCardsFromGrid();
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private async Task SaveProductFromDialogAsync(ProductDialog dialog)
        {
            try
            {
                bool hasTva = await StockHasTvaColumnAsync();
                await Task.Run(() =>
                {
                    try
                    {
                        using var conn = new FbConnection(DatabaseService.ConnStr);
                        conn.Open();

                        string sql = "UPDATE Stock SET Reference=@ref, Designation=@des, Marque=@marque, Category=@category, " +
                                     "Code_barres=@cb, Unit=@unite, Quant=@quant, Stock_Min=@smin, " +
                                     "Prix_Achat=@pa, Prix_Gros=@pg, Prix_Detail=@pd, Prix_3=@p3, Prix_4=@p4" +
                                     (hasTva ? ", TVA=@tva" : "") +
                                     " WHERE ID_Article=@id";

                        var parms = new List<FbParameter>
                        {
                            new FbParameter("@id", dialog.ProductId),
                            new FbParameter("@ref", dialog.ProductReference),
                            new FbParameter("@des", dialog.ProductDesignation),
                            new FbParameter("@marque", dialog.ProductMarque),
                            new FbParameter("@category", dialog.ProductCategory),
                            new FbParameter("@cb", dialog.ProductCodeBarres),
                            new FbParameter("@unite", dialog.ProductUnite),
                            new FbParameter("@quant", dialog.Quantite),
                            new FbParameter("@smin", dialog.StockMin),
                            new FbParameter("@pa", dialog.PrixAchat),
                            new FbParameter("@pg", dialog.PrixGros),
                            new FbParameter("@pd", dialog.PrixDetail),
                            new FbParameter("@p3", dialog.Prix3),
                            new FbParameter("@p4", dialog.Prix4),
                        };
                        if (hasTva) parms.Add(new FbParameter("@tva", dialog.Tva));

                        using var cmd = new FbCommand(sql, conn);
                        cmd.Parameters.AddRange(parms.ToArray());
                        cmd.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show(ex.Message, "Update Error",
                            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    }
                });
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
                var stateIndex = cbStockState.SelectedIndex;
                string search = txtSearch?.Text?.Trim() ?? "";
                var parms = new List<FbParameter>();
                string sql = "SELECT Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail FROM Stock WHERE 1=1";
                if (!string.IsNullOrEmpty(search))
                {
                    sql += " AND (Code_barres = @searchPattern OR Reference STARTING WITH @searchPattern OR Designation CONTAINING @searchPattern)";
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

                var excelDt = new DataTable();
                excelDt.Columns.Add(Strings.stock_col_reference, typeof(string));
                excelDt.Columns.Add(Strings.excel_col_code, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_designation, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_brand, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_category, typeof(string));
                excelDt.Columns.Add(Strings.stock_col_unit, typeof(string));
                excelDt.Columns.Add(Strings.report_col_qty, typeof(decimal));
                excelDt.Columns.Add(Strings.stock_col_min_stock, typeof(decimal));
                excelDt.Columns.Add(Strings.stock_col_purchase_price, typeof(decimal));
                excelDt.Columns.Add(Strings.stock_col_wholesale_price, typeof(decimal));
                excelDt.Columns.Add(Strings.stock_col_retail_price, typeof(decimal));

                foreach (DataRow r in dt.Rows)
                {
                    excelDt.Rows.Add(
                        ToStr(r["Reference"]),
                        ToStr(r["Code_barres"]),
                        ToStr(r["Designation"]),
                        ToStr(r["Marque"]),
                        ToStr(r["Category"]),
                        ToStr(r["Unit"]),
                        ToDec(r["Quant"]),
                        ToDec(r["Stock_Min"]),
                        ToDec(r["Prix_Achat"]),
                        ToDec(r["Prix_Gros"]),
                        ToDec(r["Prix_Detail"]));
                }

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Inventaire_Stock_{uniqueId}.xlsx");
                ExcelExportService.Export(path, excelDt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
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

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadGridDataAsync();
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
        private int ToInt(object o) => int.TryParse(o?.ToString(), out int i) ? i : 0;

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
