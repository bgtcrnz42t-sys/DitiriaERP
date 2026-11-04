using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class InventoryPage : Page
    {
        private const int PageSize = 50;
        private ObservableCollection<StockRow> _rows = new();
        private string _currentSearch = "";
        private string _currentBrand = "";
        private string _currentCategory = "";
        private int _currentStockState = 0;
        private int _currentExpiryFilter = 0;
        private int _expiryAlertDays = 7;
        private bool _expiryAlertsEnabled = false;
        private int _totalCount = 0;
        private int _currentPage;
        private int _loadGeneration;
        private bool? _stockHasTvaColumn;
        private bool _isLoading;
        private bool _isLoadingMore;
        private bool _hasMore = true;
        private List<IndexedProduct> _index = new();
        private Dictionary<int, IndexedProduct> _indexById = new();
        private bool _indexReady = false;
        private List<int> _filteredIds = new();
        private bool _indexDirty;
        private long _knownCheckMaxId;
        private int _knownCheckCount;
        private decimal _knownCheckSum;
        private int _refreshRunning;
        private bool _indexBuilding;
        private readonly System.Windows.Threading.DispatcherTimer _stockRefreshTimer;

        private class IndexedProduct
        {
            public int Id;
            public string CodeBarres = "";
            public string Reference = "";
            public string Designation = "";
            public string Marque = "";
            public string Category = "";
            public decimal Quant;
            public decimal StockMin;
            public DateTime? DatePeremption;
            public int ExpiryStatus;
        }

        private CancellationTokenSource? _searchCts;
        private bool _searchSuspended;
        private readonly SemaphoreSlim _loadLock = new(1, 1);

        public InventoryPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            colPrixAchat.Visibility = (UserSession.CanBuy || UserSession.CanAccessStock || UserSession.IsAdmin)
                ? Visibility.Visible : Visibility.Collapsed;

            _stockRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _stockRefreshTimer.Tick += async (s, e) => await RefreshStockIfChangedAsync();

            Loaded += InventoryPage_Loaded;
            Unloaded += InventoryPage_Unloaded;
        }

        private async void InventoryPage_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyColumnVisibility();
            try
            {
                var dtApp = await DatabaseService.QueryAsync("SELECT FIRST 1 ExpiryAlertDays FROM AppSettings WHERE ID = 1");
                if (dtApp.Rows.Count > 0 && dtApp.Rows[0]["ExpiryAlertDays"] != DBNull.Value)
                {
                    _expiryAlertDays = Convert.ToInt32(dtApp.Rows[0]["ExpiryAlertDays"]);
                    if (_expiryAlertDays <= 0) _expiryAlertDays = 7;
                }
                if (cbiExpiringSoon != null)
                    cbiExpiringSoon.Content = string.Format(Strings.stock_expiry_status_expiring, _expiryAlertDays);
            }
            catch { }
            _currentStockState = 0;
            _currentExpiryFilter = 0;
            _stockRefreshTimer.Start();
            await LoadStockAsync(replace: true, refreshBrands: true);
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
            this.Focus();
        }

        private void ApplyColumnVisibility()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();

                // Reference â†” Barcode: never hide both â€” one of them must stay visible.
                bool hideRef = hidden.ContainsKey("Stock_Reference");
                bool hideBarcode = hidden.ContainsKey("Stock_CodeBarres");
                if (hideRef && hideBarcode)
                {
                    hideBarcode = false;
                    hidden.Remove("Stock_CodeBarres");
                }

                colReference.Visibility = hideRef ? Visibility.Collapsed : Visibility.Visible;
                colBarcode.Visibility = hideBarcode ? Visibility.Collapsed : Visibility.Visible;
                // Designation is always mandatory â€” never hides.
                colDesignation.Visibility = Visibility.Visible;
                colBrand.Visibility = hidden.ContainsKey("Stock_Marque") ? Visibility.Collapsed : Visibility.Visible;
                colCategory.Visibility = hidden.ContainsKey("Stock_Category") ? Visibility.Collapsed : Visibility.Visible;

                if (cmbMarqueFilter != null)
                    cmbMarqueFilter.Visibility = hidden.ContainsKey("Stock_Marque") ? Visibility.Collapsed : Visibility.Visible;
                if (cmbCategoryFilter != null)
                    cmbCategoryFilter.Visibility = hidden.ContainsKey("Stock_Category") ? Visibility.Collapsed : Visibility.Visible;

                bool priceAllowed = UserSession.CanBuy || UserSession.CanAccessStock || UserSession.IsAdmin;
                colPrixAchat.Visibility = (priceAllowed && !hidden.ContainsKey("Stock_PrixAchat")) ? Visibility.Visible : Visibility.Collapsed;
                colPrixGros.Visibility = (priceAllowed && !hidden.ContainsKey("Stock_PrixGros")) ? Visibility.Visible : Visibility.Collapsed;
                colPrixDetail.Visibility = (priceAllowed && !hidden.ContainsKey("Stock_PrixDetail")) ? Visibility.Visible : Visibility.Collapsed;
                colTva.Visibility = (priceAllowed && !hidden.ContainsKey("Stock_TVA")) ? Visibility.Visible : Visibility.Collapsed;

                colMinStock.Visibility = hidden.ContainsKey("Stock_StockMin") ? Visibility.Collapsed : Visibility.Visible;
                colUnit.Visibility = hidden.ContainsKey("Stock_Unit") ? Visibility.Collapsed : Visibility.Visible;
                colQuant.Visibility = hidden.ContainsKey("Stock_Quant") ? Visibility.Collapsed : Visibility.Visible;

                _expiryAlertsEnabled = !hidden.ContainsKey("ExpiryAlertsEnabled") && !hidden.ContainsKey("Stock_Expiry");
                if (colGridExpiryDate != null)
                    colGridExpiryDate.Visibility = _expiryAlertsEnabled ? Visibility.Visible : Visibility.Collapsed;
                if (cmbExpiryFilter != null)
                    cmbExpiryFilter.Visibility = _expiryAlertsEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { /* Keep defaults (all visible) on any error */ }
        }

        private void InventoryPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _stockRefreshTimer.Stop();
            Loaded -= InventoryPage_Loaded;
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _loadLock?.Dispose();
        }

        private async Task LoadStockAsync(bool replace = false, bool refreshBrands = false)
        {
            if ((!_indexReady || _indexDirty) && !_indexBuilding)
            {
                _indexBuilding = true;
                _ = FinishIndexBuildAsync();
            }

            await LoadPageAsync(0);

            if (refreshBrands)
                LateRefreshFiltersAsync();
        }

        private async void LateRefreshFiltersAsync()
        {
            await Task.Delay(300);
            await RefreshBrandFilter();
            await RefreshCategoryFilter();
        }

        private async Task FinishIndexBuildAsync()
        {
            try
            {
                await LoadIndexAsync();
                if (_indexReady)
                {
                    await ApplyIndexToUiAsync();
                    await RefreshVisibleRowsAsync();
                }
            }
            catch
            {
                // Best-effort â€” the UI keeps working through the direct query path.
            }
            finally
            {
                _indexBuilding = false;
            }
        }

        private async Task RefreshVisibleRowsAsync()
        {
            try
            {
                if (_rows.Count == 0) return;
                var visibleIds = _rows.Select(r => r.IdArticle).ToList();
                var idParams = new string[visibleIds.Count];
                var pars = new FbParameter[visibleIds.Count];
                for (int i = 0; i < visibleIds.Count; i++)
                {
                    idParams[i] = $"@id{i}";
                    pars[i] = new FbParameter($"@id{i}", visibleIds[i]);
                }
                bool hasTva = await StockHasTvaColumnAsync();
                string tvaCol = hasTva ? ", TVA" : "";
                string sql = $"""
                    SELECT ID_Article, Code_barres, Reference, Designation, Marque, Category,
                           Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4,
                           COALESCE((SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = Stock.ID_Article AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL), Stock.DATE_PEREMPTION) AS DATE_PEREMPTION{tvaCol}
                    FROM Stock WHERE ID_Article IN ({string.Join(",", idParams)})
                    """;
                DataTable dt = await DatabaseService.QueryAsync(sql, pars);
                var freshById = new Dictionary<int, StockRow>(dt.Rows.Count);
                foreach (DataRow r in dt.Rows)
                    freshById[ToInt(r["ID_Article"])] = BuildStockRow(r, hasTva);

                foreach (var row in _rows)
                {
                    if (!freshById.TryGetValue(row.IdArticle, out var fresh)) continue;
                    row.CodeBarres = fresh.CodeBarres;
                    row.Reference = fresh.Reference;
                    row.Designation = fresh.Designation;
                    row.Marque = fresh.Marque;
                    row.Category = fresh.Category;
                    row.Unit = fresh.Unit;
                    row.Quant = fresh.Quant;
                    row.StockMin = fresh.StockMin;
                    row.PrixAchat = fresh.PrixAchat;
                    row.PrixGros = fresh.PrixGros;
                    row.PrixDetail = fresh.PrixDetail;
                    row.Prix3 = fresh.Prix3;
                    row.Prix4 = fresh.Prix4;
                    row.Tva = fresh.Tva;
                    row.DatePeremption = fresh.DatePeremption;
                    row.ExpiryStatus = fresh.ExpiryStatus;
                    row.StatusBrush = fresh.StatusBrush;
                    row.OnPropertyChanged(nameof(StockRow.CodeBarres));
                    row.OnPropertyChanged(nameof(StockRow.Reference));
                    row.OnPropertyChanged(nameof(StockRow.Designation));
                    row.OnPropertyChanged(nameof(StockRow.Marque));
                    row.OnPropertyChanged(nameof(StockRow.Category));
                    row.OnPropertyChanged(nameof(StockRow.Unit));
                    row.OnPropertyChanged(nameof(StockRow.Unite));
                    row.OnPropertyChanged(nameof(StockRow.UnitDisplay));
                    row.OnPropertyChanged(nameof(StockRow.Quant));
                    row.OnPropertyChanged(nameof(StockRow.IsOutOfStock));
                    row.OnPropertyChanged(nameof(StockRow.IsLowStock));
                    row.OnPropertyChanged(nameof(StockRow.StockMin));
                    row.OnPropertyChanged(nameof(StockRow.PrixAchat));
                    row.OnPropertyChanged(nameof(StockRow.PrixGros));
                    row.OnPropertyChanged(nameof(StockRow.PrixDetail));
                    row.OnPropertyChanged(nameof(StockRow.Prix3));
                    row.OnPropertyChanged(nameof(StockRow.Prix4));
                }
            }
            catch
            {
                // Best-effort â€” visible rows stay as-is on any failure.
            }
        }

        private async Task ApplyIndexToUiAsync()
        {
            _filteredIds.Clear();
            foreach (var p in _index)
                if (MatchesFilter(p)) _filteredIds.Add(p.Id);

            bool hasSearch = !string.IsNullOrEmpty(_currentSearch);
            if (!hasSearch)
            {
                string where = "1=1";
                var pars = new List<FbParameter>();
                bool hasBrand = !string.IsNullOrEmpty(_currentBrand) && _currentBrand != Strings.stock_all_brands;
                bool hasCategory = !string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories;
                if (hasBrand) { where += " AND Marque = @brand"; pars.Add(new FbParameter("@brand", _currentBrand)); }
                if (hasCategory) { where += " AND Category = @category"; pars.Add(new FbParameter("@category", _currentCategory)); }
                if (_currentStockState == 1) where += " AND Quant <= 0";
                else if (_currentStockState == 2) where += " AND Quant <= Stock_Min";
                else if (_currentStockState == 3) where += " AND Quant > Stock_Min";
                DataTable countDt = await DatabaseService.QueryAsync($"SELECT COUNT(*) FROM Stock WHERE {where}", pars.ToArray());
                if (countDt.Rows.Count > 0 && countDt.Rows[0][0] != DBNull.Value)
                    _totalCount = Convert.ToInt32(countDt.Rows[0][0]);
            }
            else
            {
                _totalCount = _filteredIds.Count;
            }

            int inStock = 0, lowStock = 0, outOfStock = 0;
            decimal totalQuant = 0m;
            foreach (int id in _filteredIds)
            {
                if (_indexById.TryGetValue(id, out var ip))
                {
                    if (ip.Quant <= 0) outOfStock++;
                    else { inStock++; if (ip.Quant <= ip.StockMin) lowStock++; }
                    totalQuant += ip.Quant;
                }
            }
            _hasMore = ((_currentPage + 1) * PageSize) < _filteredIds.Count;
            UpdateUIStats(inStock, lowStock, outOfStock, _totalCount, totalQuant);
        }

        private async Task RefreshStockIfChangedAsync()
        {
            if (_indexBuilding || Interlocked.Exchange(ref _refreshRunning, 1) != 0) return;
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT MAX(ID_Article) AS M, COUNT(*) AS C, COALESCE(SUM(Quant),0) AS S FROM Stock");
                if (dt.Rows.Count == 0) return;
                long m = dt.Rows[0]["M"] == DBNull.Value ? 0 : Convert.ToInt64(dt.Rows[0]["M"]);
                int c = dt.Rows[0]["C"] == DBNull.Value ? 0 : Convert.ToInt32(dt.Rows[0]["C"]);
                decimal s = dt.Rows[0]["S"] == DBNull.Value ? 0m : Convert.ToDecimal(dt.Rows[0]["S"]);
                if (m == _knownCheckMaxId && c == _knownCheckCount && s == _knownCheckSum)
                    return;

                _indexReady = false;
                await LoadIndexAsync();
                if (_indexReady)
                {
                    await ApplyIndexToUiAsync();
                    await RefreshVisibleRowsAsync();
                }
            }
            catch
            {
                // Best-effort background refresh â€” never disrupts the UI.
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRunning, 0);
            }
        }

        private async Task LoadPageAsync(int page, bool append = false)
        {
            int generation = ++_loadGeneration;
            if (!_indexReady)
            {
                await LoadPageLegacyAsync(page, append, generation);
                return;
            }
            await _loadLock.WaitAsync();
            try
            {
                _isLoading = _rows.Count == 0;
                if (append) _isLoadingMore = true;
                UpdateLoadingState();

                if (dgvStock == null)
                {
                    _isLoading = false;
                    _isLoadingMore = false;
                    UpdateLoadingState();
                    return;
                }

                bool hasSearch = !string.IsNullOrEmpty(_currentSearch);
                bool hasBrand = !string.IsNullOrEmpty(_currentBrand) && _currentBrand != Strings.stock_all_brands;
                bool hasCategory = !string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories;

                if (!append)
                {
                    _currentPage = 0;
                    _hasMore = true;

                    _filteredIds.Clear();
                    foreach (var p in _index)
                        if (MatchesFilter(p)) _filteredIds.Add(p.Id);

                    if (!hasSearch)
                    {
                        string where = "1=1";
                        var pars = new List<FbParameter>();
                        if (hasBrand) { where += " AND Marque = @brand"; pars.Add(new FbParameter("@brand", _currentBrand)); }
                        if (hasCategory) { where += " AND Category = @category"; pars.Add(new FbParameter("@category", _currentCategory)); }
                        if (_currentStockState == 1) where += " AND Quant <= 0";
                        else if (_currentStockState == 2) where += " AND Quant <= Stock_Min";
                        else if (_currentStockState == 3) where += " AND Quant > Stock_Min";

                        string countSql = $"SELECT COUNT(*) FROM Stock WHERE {where}";
                        DataTable countDt = await DatabaseService.QueryAsync(countSql, pars.ToArray());
                        if (generation != _loadGeneration) return;
                        _totalCount = countDt.Rows.Count > 0 && countDt.Rows[0][0] != DBNull.Value
                            ? Convert.ToInt32(countDt.Rows[0][0]) : 0;

                        int inStock = 0, lowStock = 0, outOfStock = 0;
                        decimal totalQuant = 0m;
                        foreach (int id in _filteredIds)
                        {
                            if (_indexById.TryGetValue(id, out var p2))
                            {
                                if (p2.Quant <= 0) outOfStock++;
                                else { inStock++; if (p2.Quant <= p2.StockMin) lowStock++; }
                                totalQuant += p2.Quant;
                            }
                        }
                        UpdateUIStats(inStock, lowStock, outOfStock, _totalCount, totalQuant);
                    }
                    else
                    {
                        _totalCount = _filteredIds.Count;
                    }
                }

                int skip = page * PageSize;
                var pageIds = new List<int>(PageSize);
                for (int i = skip; i < _filteredIds.Count && i < skip + PageSize; i++)
                    pageIds.Add(_filteredIds[i]);

                var newRows = new List<StockRow>(pageIds.Count);
                if (pageIds.Count > 0)
                {
                    var idParams = new string[pageIds.Count];
                    var pars = new FbParameter[pageIds.Count];
                    for (int i = 0; i < pageIds.Count; i++)
                    {
                        idParams[i] = $"@id{i}";
                        pars[i] = new FbParameter($"@id{i}", pageIds[i]);
                    }

                    bool hasTva = await StockHasTvaColumnAsync();
                    string tvaCol = hasTva ? ", TVA" : "";
                    string sql = $"""
                        SELECT ID_Article, Code_barres, Reference, Designation, Marque, Category,
                               Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4,
                           COALESCE((SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = Stock.ID_Article AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL), Stock.DATE_PEREMPTION) AS DATE_PEREMPTION{tvaCol}
                        FROM Stock WHERE ID_Article IN ({string.Join(",", idParams)})
                        """;
                    DataTable dt = await DatabaseService.QueryAsync(sql, pars);

                    if (generation != _loadGeneration) return;

                    var byId = new Dictionary<int, StockRow>(pageIds.Count);
                    foreach (DataRow r in dt.Rows)
                    {
                        var row = BuildStockRow(r, hasTva);
                        byId[row.IdArticle] = row;
                    }
                    foreach (int id in pageIds)
                    {
                        if (byId.TryGetValue(id, out var found))
                            newRows.Add(found);
                    }
                }

                if (generation != _loadGeneration) return;

                if (append)
                {
                    foreach (var r in newRows) _rows.Add(r);
                }
                else
                {
                    _rows = new ObservableCollection<StockRow>(newRows);
                    dgvStock.ItemsSource = _rows;
                }
                _hasMore = newRows.Count >= PageSize;

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (lblEmptySearch != null)
                    {
                        lblEmptySearch.Text = hasSearch ? string.Format("\"{0}\"", _currentSearch) : "";
                        lblEmptySearch.Visibility = _rows.Count == 0 && hasSearch ? Visibility.Visible : Visibility.Collapsed;
                    }

                if (generation != _loadGeneration) return;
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

        private bool MatchesFilter(IndexedProduct p)
        {
            if (!string.IsNullOrEmpty(_currentBrand) && _currentBrand != Strings.stock_all_brands && !string.Equals(p.Marque, _currentBrand, StringComparison.Ordinal))
                return false;
            if (!string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories && !string.Equals(p.Category, _currentCategory, StringComparison.Ordinal))
                return false;
            if (_currentStockState == 1 && !(p.Quant <= 0))
                return false;
            else if (_currentStockState == 2 && !(p.Quant <= p.StockMin))
                return false;
            else if (_currentStockState == 3 && !(p.Quant > p.StockMin))
                return false;
            if (_expiryAlertsEnabled && _currentExpiryFilter > 0)
            {
                if (_currentExpiryFilter == 1 && p.ExpiryStatus != 1) return false;
                if (_currentExpiryFilter == 2 && p.ExpiryStatus != 2) return false;
            }
            if (!string.IsNullOrEmpty(_currentSearch))
            {
                string s = _currentSearch;
                bool hit = string.Equals(p.CodeBarres, s, StringComparison.OrdinalIgnoreCase)
                    || p.Reference.StartsWith(s, StringComparison.OrdinalIgnoreCase)
                    || p.Designation.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hit) return false;
            }
            return true;
        }

        private async Task LoadIndexAsync()
        {
            try
            {
                const string cols = "ID_Article, Code_barres, Reference, Designation, Marque, Category, Quant, Stock_Min, DATE_PEREMPTION";
                DataTable probe = await DatabaseService.QueryAsync(
                        "SELECT MIN(ID_Article) AS Mn, MAX(ID_Article) AS Mx, COUNT(*) AS C FROM Stock");
                    int count = probe.Rows.Count > 0 && probe.Rows[0]["C"] != DBNull.Value
                        ? Convert.ToInt32(probe.Rows[0]["C"]) : 0;
                    long minId = probe.Rows.Count > 0 && probe.Rows[0]["Mn"] != DBNull.Value
                        ? Convert.ToInt64(probe.Rows[0]["Mn"]) : 0;
                    long maxId = probe.Rows.Count > 0 && probe.Rows[0]["Mx"] != DBNull.Value
                        ? Convert.ToInt64(probe.Rows[0]["Mx"]) : 0;

                    if (count <= 0)
                    {
                        _index = new List<IndexedProduct>();
                        _indexById = new Dictionary<int, IndexedProduct>();
                        _indexReady = true;
                        _indexDirty = false;
                        _knownCheckMaxId = 0;
                        _knownCheckCount = 0;
                        _knownCheckSum = 0m;
                        return;
                    }

                    int chunkCount = Math.Clamp((int)Math.Ceiling(count / 30000.0), 1, 12);
                    long span = maxId - minId + 1;
                    var chunkLists = new List<IndexedProduct>[chunkCount];
                    var tasks = new List<Task>(chunkCount);

                    for (int i = 0; i < chunkCount; i++)
                    {
                        long lo = minId + (long)(span * i / (double)chunkCount);
                        long hi = i == chunkCount - 1
                            ? maxId
                            : minId + (long)(span * (i + 1) / (double)chunkCount) - 1;
                        var list = new List<IndexedProduct>(count / chunkCount + 8);
                        chunkLists[i] = list;

                        int slice = i;
                        tasks.Add(DatabaseService.ReadAsync(
                            $"SELECT {cols} FROM Stock WHERE ID_Article >= @lo AND ID_Article <= @hi",
                            new FbParameter[] { new FbParameter("@lo", lo), new FbParameter("@hi", hi) },
                            reader =>
                            {
                                chunkLists[slice].Add(new IndexedProduct
                                {
                                    Id = Convert.ToInt32(reader.GetValue(0)),
                                    CodeBarres = ToStr(reader.GetValue(1)),
                                    Reference = ToStr(reader.GetValue(2)),
                                    Designation = ToStr(reader.GetValue(3)),
                                    Marque = ToStr(reader.GetValue(4)),
                                    Category = ToStr(reader.GetValue(5)),
                                    Quant = ToDec(reader.GetValue(6)),
                                    StockMin = ToDec(reader.GetValue(7)),
                                    DatePeremption = (reader.FieldCount > 8 && !reader.IsDBNull(8)) ? Convert.ToDateTime(reader.GetValue(8)) : null,
                                    ExpiryStatus = (reader.FieldCount > 8 && !reader.IsDBNull(8) && Convert.ToDateTime(reader.GetValue(8)).Date < DateTime.Today) ? 2 : (reader.FieldCount > 8 && !reader.IsDBNull(8) && Convert.ToDateTime(reader.GetValue(8)).Date <= DateTime.Today.AddDays(_expiryAlertDays)) ? 1 : 0
                                });
                            }));
                    }

                    await Task.WhenAll(tasks);

                    var result = await Task.Run(() =>
                    {
                        var built = new List<IndexedProduct>(count);
                        foreach (var chunk in chunkLists)
                            built.AddRange(chunk);

                        if (built.Count != count)
                        {
                            var full = new List<IndexedProduct>(count);
                            DatabaseService.ReadAsync(
                                $"SELECT {cols} FROM Stock",
                                null,
                                reader =>
                                {
                                    full.Add(new IndexedProduct
                                    {
                                        Id = Convert.ToInt32(reader.GetValue(0)),
                                        CodeBarres = ToStr(reader.GetValue(1)),
                                        Reference = ToStr(reader.GetValue(2)),
                                        Designation = ToStr(reader.GetValue(3)),
                                        Marque = ToStr(reader.GetValue(4)),
                                        Category = ToStr(reader.GetValue(5)),
                                        Quant = ToDec(reader.GetValue(6)),
                                    StockMin = ToDec(reader.GetValue(7)),
                                    DatePeremption = (reader.FieldCount > 8 && !reader.IsDBNull(8)) ? Convert.ToDateTime(reader.GetValue(8)) : null,
                                    ExpiryStatus = (reader.FieldCount > 8 && !reader.IsDBNull(8) && Convert.ToDateTime(reader.GetValue(8)).Date < DateTime.Today) ? 2 : (reader.FieldCount > 8 && !reader.IsDBNull(8) && Convert.ToDateTime(reader.GetValue(8)).Date <= DateTime.Today.AddDays(_expiryAlertDays)) ? 1 : 0
                                    });
                                }).GetAwaiter().GetResult();
                            if (full.Count > built.Count)
                                built = full;
                        }

                        built.Sort((a, b) => b.Id.CompareTo(a.Id));
                        var byId = new Dictionary<int, IndexedProduct>(built.Count);
                        foreach (var p in built) byId[p.Id] = p;
                        return (built, byId);
                    });

                    _index = result.built;
                    _indexById = result.byId;
                    _indexReady = true;
                    _indexDirty = false;
                    _knownCheckMaxId = result.built.Count > 0 ? result.built[0].Id : 0;
                    _knownCheckCount = result.built.Count;
                    decimal csum = 0m;
                    foreach (var p in result.built) csum += p.Quant;
                    _knownCheckSum = csum;
            }
            catch
            {
                _indexReady = false;
            }
        }

        private async Task LoadPageLegacyAsync(int page, bool append, int generation)
        {
            await _loadLock.WaitAsync();
            try
            {
                if (_isLoadingMore && append) { }
                _isLoading = _rows.Count == 0;
                if (append) _isLoadingMore = true;
                UpdateLoadingState();

                if (dgvStock == null)
                {
                    _isLoading = false;
                    _isLoadingMore = false;
                    UpdateLoadingState();
                    return;
                }

                bool hasSearch = !string.IsNullOrEmpty(_currentSearch);
                bool hasBrand = !string.IsNullOrEmpty(_currentBrand) && _currentBrand != Strings.stock_all_brands;
                bool hasCategory = !string.IsNullOrEmpty(_currentCategory) && _currentCategory != Strings.stock_all_categories;

                string where = "1=1";
                if (hasSearch)
                    where += " AND (Code_barres = @search OR Reference STARTING WITH @search OR Designation CONTAINING @search)";
                if (hasBrand)
                    where += " AND Marque = @brand";
                if (hasCategory)
                    where += " AND Category = @category";
                if (_currentStockState == 1)
                    where += " AND Quant <= 0";
                else if (_currentStockState == 2)
                    where += " AND Quant <= Stock_Min";
                else if (_currentStockState == 3)
                    where += " AND Quant > Stock_Min";

                FbParameter[] BuildParms()
                {
                    var list = new List<FbParameter>();
                    if (hasSearch) list.Add(new FbParameter("@search", _currentSearch));
                    if (hasBrand) list.Add(new FbParameter("@brand", _currentBrand));
                    if (hasCategory) list.Add(new FbParameter("@category", _currentCategory));
                    return list.ToArray();
                }

                if (!append)
                {
                    _currentPage = 0;
                    _hasMore = true;

                    if (_indexReady && !hasSearch)
                    {
                        string statsSql = $@"SELECT
                        COALESCE(SUM(CASE WHEN Quant > 0 THEN 1 ELSE 0 END), 0) as InStock,
                        COALESCE(SUM(CASE WHEN Quant > 0 AND Quant <= Stock_Min THEN 1 ELSE 0 END), 0) as LowStock,
                        COALESCE(SUM(CASE WHEN Quant <= 0 THEN 1 ELSE 0 END), 0) as OutOfStock,
                        COALESCE(SUM(Quant), 0) as TotalQuant
                        FROM Stock WHERE {where}";
                    DataTable statsDt = await DatabaseService.QueryAsync(statsSql, BuildParms());
                    if (generation != _loadGeneration) return;
                    if (statsDt.Rows.Count > 0)
                    {
                        int inStock = ToInt(statsDt.Rows[0]["InStock"]);
                        int lowStock = ToInt(statsDt.Rows[0]["LowStock"]);
                        int outOfStock = ToInt(statsDt.Rows[0]["OutOfStock"]);
                        decimal totalQuant = ToDec(statsDt.Rows[0]["TotalQuant"]);
                        _totalCount = inStock + outOfStock;
                        UpdateUIStats(inStock, lowStock, outOfStock, _totalCount, totalQuant);
                    }
                    }
                }

                int skip = page * PageSize;
                bool hasTva = await StockHasTvaColumnAsync();
                string tvaCol = hasTva ? ", TVA" : "";
                string sql = $"""
                    SELECT FIRST {PageSize} SKIP {skip}
                           ID_Article, Code_barres, Reference, Designation, Marque, Category,
                           Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4,
                           COALESCE((SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = Stock.ID_Article AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL), Stock.DATE_PEREMPTION) AS DATE_PEREMPTION{tvaCol}
                    FROM Stock WHERE {where}
                    ORDER BY ID_Article DESC
                    """;

                var newRows = new List<StockRow>();

                static string Str(FbDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? "";

                static decimal Dec(FbDataReader r, int i)
                {
                    if (r.IsDBNull(i)) return 0m;
                    object v;
                    try { v = r.GetValue(i); }
                    catch { return 0m; }
                    switch (v)
                    {
                        case decimal d: return d;
                        case double db: return (decimal)db;
                        case float f: return (decimal)f;
                        case byte by: return by;
                        case sbyte sb: return sb;
                        case short sh: return sh;
                        case ushort us: return us;
                        case int iv: return iv;
                        case uint ui: return ui;
                        case long lv: return lv;
                        case ulong ul: return ul;
                        case string s:
                            if (decimal.TryParse(s.Replace(',', '.'),
                                    System.Globalization.NumberStyles.Any,
                                    System.Globalization.CultureInfo.InvariantCulture, out var pr))
                                return pr;
                            return 0m;
                        default:
                            try { return System.Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture); }
                            catch { return 0m; }
                    }
                }

                await DatabaseService.ReadAsync(sql, BuildParms(), reader =>
                {
                    try
                    {
                        decimal quant = Dec(reader, 6);
                        decimal stockMin = Dec(reader, 7);
                        var row = new StockRow
                        {
                            IdArticle = ToInt(reader.GetValue(0)),
                            CodeBarres = Str(reader, 1),
                            Reference = Str(reader, 2),
                            Designation = Str(reader, 3),
                            Marque = Str(reader, 4),
                            Category = Str(reader, 5),
                            Quant = quant,
                            StockMin = stockMin,
                            Unit = Str(reader, 8),
                            PrixAchat = Dec(reader, 9),
                            PrixGros = Dec(reader, 10),
                            PrixDetail = Dec(reader, 11),
                            Prix3 = Dec(reader, 12),
                            Prix4 = Dec(reader, 13),
                            Tva = hasTva ? Dec(reader, 14) : 0m,
                            StatusBrush = quant <= 0 ? Brushes.IndianRed
                                : quant < stockMin ? Brushes.Goldenrod
                                : Brushes.SeaGreen
                        };
                        newRows.Add(row);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[InventoryPage] Error reading stock row: {ex.Message}");
                    }
                });

                if (generation != _loadGeneration) return;

                if (append)
                {
                    foreach (var r in newRows) _rows.Add(r);
                }
                else
                {
                    _rows = new ObservableCollection<StockRow>(newRows);
                    dgvStock.ItemsSource = _rows;
                }
                _hasMore = newRows.Count >= PageSize;

                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (lblEmptySearch != null)
                    {
                        lblEmptySearch.Text = hasSearch ? string.Format("\"{0}\"", _currentSearch) : "";
                        lblEmptySearch.Visibility = _rows.Count == 0 && hasSearch ? Visibility.Visible : Visibility.Collapsed;
                    }

                if (generation != _loadGeneration) return;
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
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private async Task<bool> StockHasTvaColumnAsync()
        {
            if (_stockHasTvaColumn == null)
                _stockHasTvaColumn = await DatabaseService.TableHasColumnAsync("STOCK", "TVA");
            return _stockHasTvaColumn.Value;
        }

        private static byte[]? ReadBlob(FbDataReader reader, int index)
        {
            long len = reader.GetBytes(index, 0, null, 0, 0);
            if (len <= 0) return null;
            byte[] data = new byte[len];
            reader.GetBytes(index, 0, data, 0, (int)len);
            return data;
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (pnlEmptyState != null && _isLoading)
                pnlEmptyState.Visibility = Visibility.Collapsed;
        }

        private void UpdateUIStats(int inStock, int lowStock, int outOfStock, int filteredCount, decimal filteredSum)
        {
            if (lblTotalProducts == null) return;
            lblTotalProducts.Text = string.Format(Strings.stock_count_products, _totalCount);
            if (lblInStock != null) lblInStock.Text = string.Format(Strings.stock_in_stock, inStock);
            if (lblLowStock != null) lblLowStock.Text = string.Format(Strings.stock_low_stock_alerts, lowStock);

            if (FindName("lblOutOfStock") is TextBlock outOfStockBlock)
                outOfStockBlock.Text = string.Format(Strings.stock_out_of_stock, outOfStock);

            if (lblProductCount != null)
                lblProductCount.Text = $"{filteredCount} / {_totalCount} {Strings.stock_products}";

            if (lblStockCount != null)
                lblStockCount.Text = $"{filteredSum:G29} {Strings.stock_total}";

            if (lblStatusText != null)
                lblStatusText.Text = string.IsNullOrEmpty(_currentSearch) && _currentBrand == Strings.stock_all_brands && _currentCategory == Strings.stock_all_categories
                    ? Strings.stock_ready : Strings.stock_filtered;

            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = !_isLoading && filteredCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task RefreshBrandFilter()
        {
            DataTable dt = await DatabaseService.QueryAsync(
                "SELECT DISTINCT Marque FROM Stock WHERE Marque IS NOT NULL AND Marque != '' ORDER BY Marque");
            var allBrands = new HashSet<string>();
            foreach (DataRow r in dt.Rows)
                allBrands.Add(ToStr(r["Marque"]));

            if (cmbMarqueFilter == null) return;
            string currentSelection = cmbMarqueFilter.SelectedItem as string ?? Strings.stock_all_brands;
            cmbMarqueFilter.SelectionChanged -= CmbMarqueFilter_SelectionChanged;
            var brands = new List<string> { Strings.stock_all_brands };
            brands.AddRange(allBrands.OrderBy(b => b));
            cmbMarqueFilter.ItemsSource = brands;
            cmbMarqueFilter.SelectedItem = currentSelection;
            cmbMarqueFilter.SelectionChanged += CmbMarqueFilter_SelectionChanged;
        }

        private async Task RefreshCategoryFilter()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Category FROM Stock WHERE Category IS NOT NULL AND Category != '' ORDER BY Category");
                var allCategories = new HashSet<string>();
                foreach (DataRow r in dt.Rows)
                    allCategories.Add(ToStr(r["Category"]));

                if (cmbCategoryFilter == null) return;
                string currentSelection = cmbCategoryFilter.SelectedItem as string ?? Strings.stock_all_categories;
                cmbCategoryFilter.SelectionChanged -= CmbCategoryFilter_SelectionChanged;
                var categories = new List<string> { Strings.stock_all_categories };
                categories.AddRange(allCategories.OrderBy(b => b));
                cmbCategoryFilter.ItemsSource = categories;
                cmbCategoryFilter.SelectedItem = currentSelection;
                cmbCategoryFilter.SelectionChanged += CmbCategoryFilter_SelectionChanged;
            }
            catch
            {
                // Category column missing â€” leave filter empty.
            }
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? string.Empty : Convert.ToString(v) ?? string.Empty;
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);

        private static StockRow BuildStockRow(DataRow r, bool hasTva)
        {
            decimal quant = ToDec(r["Quant"]);
            decimal stockMin = ToDec(r["Stock_Min"]);
            DateTime? expDate = null;
            if (r.Table.Columns.Contains("DatePeremption") && r["DatePeremption"] != DBNull.Value)
                expDate = Convert.ToDateTime(r["DatePeremption"]);
            else if (r.Table.Columns.Contains("DATE_PEREMPTION") && r["DATE_PEREMPTION"] != DBNull.Value)
                expDate = Convert.ToDateTime(r["DATE_PEREMPTION"]);

            int expStatus = 0;
            if (expDate.HasValue)
            {
                var today = DateTime.Today;
                if (expDate.Value.Date < today) expStatus = 2;
                else if (expDate.Value.Date <= today.AddDays(7)) expStatus = 1;
            }
            return new StockRow
            {
                IdArticle = ToInt(r["ID_Article"]),
                CodeBarres = ToStr(r["Code_barres"]),
                Reference = ToStr(r["Reference"]),
                Designation = ToStr(r["Designation"]),
                Marque = ToStr(r["Marque"]),
                Category = r.Table.Columns.Contains("Category") ? ToStr(r["Category"]) : "",
                Quant = quant,
                StockMin = stockMin,
                Unit = ToStr(r["Unit"]),
                PrixAchat = ToDec(r["Prix_Achat"]),
                PrixGros = ToDec(r["Prix_Gros"]),
                PrixDetail = ToDec(r["Prix_Detail"]),
                Prix3 = ToDec(r["Prix_3"]),
                Prix4 = ToDec(r["Prix_4"]),
                Tva = hasTva ? ToDec(r["TVA"]) : 0m,
                DatePeremption = expDate,
                ExpiryStatus = expStatus,
                StatusBrush = quant <= 0 ? Brushes.IndianRed
                    : quant < stockMin ? Brushes.Goldenrod
                    : Brushes.SeaGreen
            };
        }

        private async void Row_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is not DataGridRow row) return;
            if (row.DataContext is not StockRow stock) return;
            if (row.Tag is int tagId && tagId == stock.IdArticle && row.ToolTip is ToolTip) return;

            row.Tag = stock.IdArticle;
            stock.ImageData = await LoadProductImageAsync(stock.IdArticle);
            row.ToolTip = BuildRowToolTip(stock);
        }

        private async Task<byte[]?> LoadProductImageAsync(int id)
        {
            try
            {
                byte[]? result = null;
                await DatabaseService.ReadAsync(
                    "SELECT Imag FROM Stock WHERE ID_Article = @id",
                    new[] { new FbParameter("@id", id) },
                    reader =>
                    {
                        if (!reader.IsDBNull(0))
                        {
                            try
                            {
                                string text = reader.GetString(0);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    result = Convert.FromBase64String(text);
                                    return;
                                }
                            }
                            catch { }

                            long len = reader.GetBytes(0, 0, null, 0, 0);
                            if (len > 0)
                            {
                                var data = new byte[len];
                                reader.GetBytes(0, 0, data, 0, (int)len);
                                result = data;
                            }
                        }
                    });
                return result;
            }
            catch { return null; }
        }

        private ToolTip BuildRowToolTip(StockRow stock)
        {
            var img = new Image
            {
                Source = stock.ImageSource,
                Stretch = Stretch.Uniform,
                Width = 108,
                Height = 108
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var imgBorder = new Border
            {
                Width = 120,
                Height = 120,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 14, 0),
                Child = img
            };

            var txtRef = new TextBlock
            {
                Text = stock.Reference,
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A))
            };

            var txtDes = new TextBlock
            {
                Text = stock.Designation,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 6)
            };

            var detailGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void AddDetail(int row, string label, string value)
            {
                var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), Margin = new Thickness(0, row > 0 ? 2 : 0, 6, 0) };
                var val = new TextBlock { Text = value, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)), Margin = new Thickness(0, row > 0 ? 2 : 0, 0, 0) };
                Grid.SetRow(lbl, row); Grid.SetColumn(lbl, 0);
                Grid.SetRow(val, row); Grid.SetColumn(val, 1);
                detailGrid.Children.Add(lbl);
                detailGrid.Children.Add(val);
            }

            string quantStr = Nexus.Helpers.UnitHelper.FormatQuantity(stock.Quant, stock.Unit);
            AddDetail(0, Nexus.Resources.Strings.stock_tooltip_stock, quantStr);
            AddDetail(1, Nexus.Resources.Strings.stock_tooltip_brand, stock.Marque);
            AddDetail(2, Nexus.Resources.Strings.stock_label_cb, stock.CodeBarres);

            var pricePanel = new StackPanel();
            var retailLbl = new TextBlock { Text = Nexus.Helpers.ModeStrings.TooltipRetailPrice, FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)) };
            var retailVal = new TextBlock { Text = stock.PrixDetail.ToString("N2"), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)) };
            var grosLbl = new TextBlock { Text = Nexus.Resources.Strings.stock_tooltip_wholesale_price, FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)) };
            var grosVal = new TextBlock { Text = stock.PrixGros.ToString("N2"), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)) };
            pricePanel.Children.Add(retailLbl);
            pricePanel.Children.Add(retailVal);
            pricePanel.Children.Add(grosLbl);
            pricePanel.Children.Add(grosVal);

            var priceBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1),
                Child = pricePanel
            };

            var badgePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            if (stock.IsLowStock)
            {
                badgePanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF3, 0xC7)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Child = new TextBlock { Text = Nexus.Resources.Strings.stock_tooltip_low_stock, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x40, 0x0E)) }
                });
            }
            if (stock.IsOutOfStock)
            {
                badgePanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xE2, 0xE2)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(4, 0, 0, 0),
                    Child = new TextBlock { Text = Nexus.Resources.Strings.stock_tooltip_out_of_stock, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x1B, 0x1B)) }
                });
            }

            var rightCol = new StackPanel();
            rightCol.Children.Add(txtRef);
            rightCol.Children.Add(txtDes);
            rightCol.Children.Add(detailGrid);
            rightCol.Children.Add(priceBorder);
            rightCol.Children.Add(badgePanel);

            var mainGrid = new Grid { MinWidth = 220 };
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(imgBorder, 0);
            Grid.SetColumn(rightCol, 1);
            mainGrid.Children.Add(imgBorder);
            mainGrid.Children.Add(rightCol);

            var outerBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 270,
                    ShadowDepth = 2,
                    BlurRadius = 8,
                    Opacity = 0.08
                },
                Child = mainGrid
            };

            return new ToolTip
            {
                MaxWidth = 420,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = outerBorder
            };
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_searchSuspended) return;

            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            try { await Task.Delay(250, token); } // âœ… slightly increased debounce for better perf
            catch (TaskCanceledException) { return; }

            _currentSearch = txtSearch?.Text?.Trim().ToLower() ?? "";
            await LoadStockAsync(replace: true, refreshBrands: false);
        }

        private async void CmbMarqueFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbMarqueFilter != null && cmbMarqueFilter.SelectedItem is string selected)
                _currentBrand = selected;
            await LoadStockAsync(replace: false, refreshBrands: false);
        }

        private async void CmbCategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbCategoryFilter != null && cmbCategoryFilter.SelectedItem is string selected)
                _currentCategory = selected;
            await LoadStockAsync(replace: false, refreshBrands: false);
        }

        private async void CbStockState_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cbStockState != null)
                _currentStockState = cbStockState.SelectedIndex;
            await LoadStockAsync(replace: false, refreshBrands: false);
        }

        private async void CmbExpiryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbExpiryFilter != null)
                _currentExpiryFilter = cmbExpiryFilter.SelectedIndex;
            await LoadStockAsync(replace: false, refreshBrands: false);
        }

        private async void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            _searchSuspended = true;
            try
            {
                txtSearch.Text = "";
                _currentSearch = "";
                await LoadStockAsync(replace: true, refreshBrands: false);
            }
            finally { _searchSuspended = false; }
        }

        private void BtnGenerateSingleBarcode_Click(object sender, RoutedEventArgs e)
        {
            StockRow? row = sender is Button btn && btn.Tag is StockRow r ? r
                : dgvStock.SelectedItem as StockRow;
            if (row != null)
                OpenBarcodeDialog(row);
        }

        private void TxtBarcode_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is TextBlock txt && txt.Tag is StockRow row)
                OpenBarcodeDialog(row);
        }

        private async void OpenBarcodeDialog(StockRow row)
        {
            var dialog = new BarcodeDialog(row.IdArticle, row.Reference, row.Designation, row.PrixDetail, row.PrixGros, (int)row.Quant);
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();
            var dt = await DatabaseService.QueryAsync(
                "SELECT Code_barres FROM Stock WHERE ID_Article = @id",
                new[] { new FbParameter("@id", row.IdArticle) });
            if (dt.Rows.Count > 0)
            {
                string newCode = dt.Rows[0]["Code_barres"]?.ToString() ?? "";
                if (newCode != row.CodeBarres)
                {
                    row.CodeBarres = newCode;
                    row.OnPropertyChanged(nameof(StockRow.CodeBarres));
                    if (_indexById.TryGetValue(row.IdArticle, out var trgIdx))
                        trgIdx.CodeBarres = newCode;
                }
            }
        }

        private async void BtnAddProduct_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new PurchaseDialog();
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
            {
                _indexDirty = true;
                await LoadStockAsync(replace: true, refreshBrands: true);
            }
        }

        private void DgvStock_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (dgvStock.SelectedItem is StockRow row)
                {
                    e.Handled = true;
                    OpenEditProduct(row);
                }
            }
        }

        private async void OpenEditProduct(StockRow row)
        {
            var imageData = row.ImageData ?? await LoadProductImageAsync(row.IdArticle);
            var dialog = new ProductDialog(
                row.IdArticle, row.Reference, row.CodeBarres, row.Designation,
                row.Marque, row.Category, row.Unit, row.Quant, (decimal)row.StockMin,
                row.PrixAchat, row.PrixGros, row.PrixDetail,
                row.Prix3, row.Prix4, row.Tva, imageData);
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
                await UpdateProductAsync(dialog);
        }

        private void DgvStock_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as FrameworkElement;
            if (element == null) return;

            var row = FindParent<DataGridRow>(element);
            if (row == null) return;

            var cell = FindParent<DataGridCell>(element);
            if (cell != null && cell.Column.DisplayIndex == 0)
                return;

            if (row.Item is StockRow stockRow)
                OpenEditProduct(stockRow);
        }

        private T? FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject parentObject = VisualTreeHelper.GetParent(child);
            if (parentObject == null) return null;
            if (parentObject is T parent) return parent;
            return FindParent<T>(parentObject);
        }

        private async Task SaveNewProductAsync(ProductDialog dialog)
        {
            try
            {
                string reference = dialog.ProductReference;
                decimal newQty = dialog.Quantite;

                var existing = await DatabaseService.QueryAsync("SELECT ID_Article, Quant FROM Stock WHERE Reference = @ref",
                    new[] { new FbParameter("@ref", reference) });

                if (existing.Rows.Count > 0)
                {
                    decimal currentQty = existing.Rows[0]["Quant"] == DBNull.Value ? 0 : Convert.ToDecimal(existing.Rows[0]["Quant"]);
                    int id = Convert.ToInt32(existing.Rows[0]["ID_Article"]);
                    int updateResult = await DatabaseService.ExecuteAsync("UPDATE Stock SET Quant = @q WHERE ID_Article = @id",
                        new[] { new FbParameter("@q", currentQty + newQty), new FbParameter("@id", id) });
                    if (updateResult <= 0)
                    {
                        MessageBox.Show(Strings.error_failure, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, AffectedColumn, NewValue, UserID) VALUES (@table, @op, @affId, @col, @newVal, @userId)",
                        new[] {
                            new FbParameter("@table", "Stock"),
                            new FbParameter("@op", "UPDATE"),
                            new FbParameter("@affId", id),
                            new FbParameter("@col", "Quant"),
                            new FbParameter("@newVal", (currentQty + newQty).ToString("F2")),
                            new FbParameter("@userId", UserSession.UserID)
                        });
                    if (_indexById.TryGetValue(id, out var idx))
                        idx.Quant = currentQty + newQty;
                    MessageBox.Show(Strings.stock_qty_added, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    if (!LicenseService.CheckProductLimit())
                    {
                        MessageBox.Show(string.Format(Strings.license_trial_product_limit, LicenseService.TRIAL_MAX_PRODUCTS),
                            Strings.license_trial_limit_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    bool hasTva = await StockHasTvaColumnAsync();
                    string tvaCols = hasTva ? ", TVA" : "";
                    string tvaParams = hasTva ? ", @tva" : "";
                    var insertParms = new List<FbParameter>
                    {
                        new FbParameter("@ref", reference),
                        new FbParameter("@des", dialog.ProductDesignation),
                        new FbParameter("@marque", dialog.ProductMarque),
                        new FbParameter("@category", dialog.ProductCategory),
                        new FbParameter("@cb", dialog.ProductCodeBarres),
                        new FbParameter("@unite", dialog.ProductUnite),
                        new FbParameter("@quant", newQty),
                        new FbParameter("@smin", dialog.StockMin),
                        new FbParameter("@pa", dialog.PrixAchat),
                        new FbParameter("@pg", dialog.PrixGros),
                        new FbParameter("@pd", dialog.PrixDetail),
                        new FbParameter("@p3", dialog.Prix3),
                        new FbParameter("@p4", dialog.Prix4)
                    };
                    if (hasTva) insertParms.Add(new FbParameter("@tva", dialog.Tva));
                    insertParms.Add(new FbParameter("@img",
                        (object?)(dialog.ProductImageData != null ? Convert.ToBase64String(dialog.ProductImageData) : null) ?? DBNull.Value));
                    int newId = await DatabaseService.ExecuteScalarAsync<int>(
                        "INSERT INTO Stock (Reference, Designation, Marque, Category, Code_barres, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4" + tvaCols + ", Imag) " +
                        "VALUES (@ref, @des, @marque, @category, @cb, @unite, @quant, @smin, @pa, @pg, @pd, @p3, @p4" + tvaParams + ", @img) RETURNING ID_Article",
                        insertParms.ToArray());
                    if (_indexReady)
                    {
                        var added = new IndexedProduct
                        {
                            Id = newId,
                            CodeBarres = dialog.ProductCodeBarres ?? "",
                            Reference = dialog.ProductReference ?? "",
                            Designation = dialog.ProductDesignation ?? "",
                            Marque = dialog.ProductMarque ?? "",
                            Category = dialog.ProductCategory ?? "",
                            Quant = dialog.Quantite,
                            StockMin = dialog.StockMin
                        };
                        _index.Insert(0, added);
                        _indexById[newId] = added;
                        _knownCheckMaxId = Math.Max(_knownCheckMaxId, newId);
                        _knownCheckCount++;
                        _knownCheckSum += added.Quant;
                    }
                    await DatabaseService.ExecuteAsync(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)",
                        new[] {
                            new FbParameter("@table", "Stock"),
                            new FbParameter("@op", "INSERT"),
                            new FbParameter("@affId", newId),
                            new FbParameter("@newVal", newQty.ToString("F2")),
                            new FbParameter("@userId", UserSession.UserID)
                        });
                    MessageBox.Show(Strings.stock_product_added, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }

                await LoadStockAsync(replace: true, refreshBrands: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ShowSuccessFeedback()
        {
            successFeedbackBorder.Visibility = Visibility.Visible;
            successFeedbackBorder.Opacity = 0;
            successScaleTransform.ScaleX = 0.5;
            successScaleTransform.ScaleY = 0.5;

            var opacityAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            var scaleXAnimation = new DoubleAnimation
            {
                From = 0.5,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            var scaleYAnimation = new DoubleAnimation
            {
                From = 0.5,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            successFeedbackBorder.BeginAnimation(OpacityProperty, opacityAnimation);
            successScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnimation);
            successScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnimation);

            await Task.Delay(1000);

            var fadeOutAnimation = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(200)
            };
            successFeedbackBorder.BeginAnimation(OpacityProperty, fadeOutAnimation);

            await Task.Delay(200);
            successFeedbackBorder.Visibility = Visibility.Collapsed;
        }

        private async Task UpdateProductAsync(ProductDialog dialog)
        {
            try
            {
                bool hasTva = await StockHasTvaColumnAsync();
                int result = await Task.Run(() =>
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
                        return cmd.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show(ex.Message, "Main UPDATE Error",
                            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                        return -1;
                    }
                });

                if (result <= 0)
                    return;

                if (dialog.ProductImageData != null)
                {
                    string imgBase64 = Convert.ToBase64String(dialog.ProductImageData);
                    int imgResult = await DatabaseService.ExecuteAsync(
                        "UPDATE Stock SET Imag = @img WHERE ID_Article = @id",
                        new FbParameter[]
                        {
                            new FbParameter("@id", dialog.ProductId),
                            new FbParameter("@img", imgBase64)
                        });
                    if (imgResult <= 0) return;
                }

                await DatabaseService.ExecuteAsync(
                    "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, UserID) VALUES (@table, @op, @affId, @userId)",
                    new[] {
                        new FbParameter("@table", "Stock"),
                        new FbParameter("@op", "UPDATE"),
                        new FbParameter("@affId", dialog.ProductId),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                if (_indexById.TryGetValue(dialog.ProductId, out var idxP))
                {
                    idxP.CodeBarres = dialog.ProductCodeBarres ?? "";
                    idxP.Reference = dialog.ProductReference ?? "";
                    idxP.Designation = dialog.ProductDesignation ?? "";
                    idxP.Marque = dialog.ProductMarque ?? "";
                    idxP.Category = dialog.ProductCategory ?? "";
                    idxP.Quant = dialog.Quantite;
                    idxP.StockMin = dialog.StockMin;
                }

                await ShowSuccessFeedback();

                var existing = _rows?.FirstOrDefault(r => r.IdArticle == dialog.ProductId);
                if (existing != null)
                {
                    existing.Reference = dialog.ProductReference;
                    existing.CodeBarres = dialog.ProductCodeBarres;
                    existing.Designation = dialog.ProductDesignation;
                    existing.Marque = dialog.ProductMarque;
                    existing.Category = dialog.ProductCategory;
                    existing.Unit = dialog.ProductUnite;
                    existing.StockMin = dialog.StockMin;
                    existing.PrixAchat = dialog.PrixAchat;
                    existing.PrixGros = dialog.PrixGros;
                    existing.PrixDetail = dialog.PrixDetail;
                    existing.Prix3 = dialog.Prix3;
                    existing.Prix4 = dialog.Prix4;
                    existing.Quant = dialog.Quantite;
                    if (dialog.ProductImageData != null)
                        existing.ImageData = dialog.ProductImageData;
                    existing.OnPropertyChanged(nameof(StockRow.Reference));
                    existing.OnPropertyChanged(nameof(StockRow.CodeBarres));
                    existing.OnPropertyChanged(nameof(StockRow.Designation));
                    existing.OnPropertyChanged(nameof(StockRow.Marque));
                    existing.OnPropertyChanged(nameof(StockRow.Category));
                    existing.OnPropertyChanged(nameof(StockRow.Unit));
                    existing.OnPropertyChanged(nameof(StockRow.Unite));
                    existing.OnPropertyChanged(nameof(StockRow.UnitDisplay));
                    existing.OnPropertyChanged(nameof(StockRow.StockMin));
                    existing.OnPropertyChanged(nameof(StockRow.PrixAchat));
                    existing.OnPropertyChanged(nameof(StockRow.PrixGros));
                    existing.OnPropertyChanged(nameof(StockRow.PrixDetail));
                    existing.OnPropertyChanged(nameof(StockRow.Prix3));
                    existing.OnPropertyChanged(nameof(StockRow.Prix4));
                    existing.OnPropertyChanged(nameof(StockRow.Quant));
                    existing.OnPropertyChanged(nameof(StockRow.IsOutOfStock));
                    existing.OnPropertyChanged(nameof(StockRow.IsLowStock));
                    existing.OnPropertyChanged(nameof(StockRow.HasImage));
                    existing.OnPropertyChanged(nameof(StockRow.ImageSource));
                }
                else
                {
                    await LoadPageAsync(0);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (dgvStock.SelectedItem is not StockRow row)
            {
                MessageBox.Show(Strings.stock_select_delete, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (MessageBox.Show($"ط­ط°ظپ ط§ظ„ظ…ظ†طھط¬ \"{row.Reference}\"?", Strings.dialog_confirm,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            pnlLoading.Visibility = Visibility.Visible;

            try
            {
                // Check if product has sales
                int salesCount = await DatabaseService.ExecuteScalarAsync<int>(
                    "SELECT (SELECT COUNT(*) FROM VentesG WHERE ID_Article = @id OR Reference = (SELECT s.Reference FROM Stock s WHERE s.ID_Article = @id)) FROM RDB$DATABASE",
                    new[] { new FbParameter("@id", row.IdArticle) });

                if (salesCount > 0)
                {
                    MessageBox.Show("ظ„ط§ ظٹظ…ظƒظ† ط­ط°ظپ ظ‡ط°ط§ ط§ظ„ظ…ظ†طھط¬ ظ„ط£ظ†ظ‡ ظ…ط±طھط¨ط· ط¨ظ…ط¨ظٹط¹ط§طھ.", Strings.error_failure, MessageBoxButton.OK, MessageBoxImage.Stop);
                    return;
                }

                await Task.Run(() =>
                {
                    using var conn = new FirebirdSql.Data.FirebirdClient.FbConnection(DatabaseService.ConnStr);
                    conn.Open();
                    using var tx = conn.BeginTransaction();
                    using var cmd1 = new FirebirdSql.Data.FirebirdClient.FbCommand(
                        "DELETE FROM Stock WHERE ID_Article = @Id", conn, tx);
                    cmd1.Parameters.Add(new FirebirdSql.Data.FirebirdClient.FbParameter("@Id", row.IdArticle));
                    cmd1.ExecuteNonQuery();

                    using var cmd2 = new FirebirdSql.Data.FirebirdClient.FbCommand(
                        "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)", conn, tx);
                    cmd2.Parameters.AddRange(new[]
                    {
                        new FirebirdSql.Data.FirebirdClient.FbParameter("@table", "Stock"),
                        new FirebirdSql.Data.FirebirdClient.FbParameter("@op", "DELETE"),
                        new FirebirdSql.Data.FirebirdClient.FbParameter("@affId", row.IdArticle),
                        new FirebirdSql.Data.FirebirdClient.FbParameter("@newVal", row.Reference),
                        new FirebirdSql.Data.FirebirdClient.FbParameter("@userId", UserSession.UserID)
                    });
                    cmd2.ExecuteNonQuery();
                    tx.Commit();
                });

                _indexById.Remove(row.IdArticle);
                int idxR = _index.FindIndex(p => p.Id == row.IdArticle);
                if (idxR >= 0) _index.RemoveAt(idxR);
                _knownCheckCount--;
                _knownCheckSum -= row.Quant;

                MessageBox.Show($"طھظ… ط­ط°ظپ ط§ظ„ظ…ظ†طھط¬ \"{row.Reference}\" ط¨ظ†ط¬ط§ط­!", Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);

                await LoadStockAsync(replace: true, refreshBrands: true);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadStockAsync(replace: true, refreshBrands: true);

        private void BtnEditProduct_Click(object sender, RoutedEventArgs e)
        {
            if (dgvStock.SelectedItem is StockRow row)
                OpenEditProduct(row);
            else
                MessageBox.Show(Strings.stock_select_products, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnProductHistory_Click(object sender, RoutedEventArgs e)
        {
            if (dgvStock?.SelectedItem is not StockRow selected)
            {
                MessageBox.Show(Strings.stock_select_products, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var window = new ProductHistoryWindow(selected.IdArticle,
                selected.Designation ?? selected.Reference ?? "");
            window.Owner = Window.GetWindow(this);
            window.ShowDialog();
        }

        private async void BtnEditUnit_Click(object sender, RoutedEventArgs e)
        {
            if (dgvStock.SelectedItem is not StockRow row)
            {
                MessageBox.Show(Strings.stock_select_products, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new EditUnitDialog(1);
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true && !string.IsNullOrEmpty(dialog.SelectedUnit))
            {
                string newUnit = dialog.SelectedUnit;

                await DatabaseService.ExecuteAsync(
                    "UPDATE Stock SET Unit = @Unit WHERE ID_Article = @Id",
                    new[]
                    {
                        new FbParameter("@Unit", newUnit),
                        new FbParameter("@Id", row.IdArticle)
                    });

                MessageBox.Show(string.Format(Strings.stock_unit_updated, 1, newUnit), Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);

                string englishUnit = UnitHelper.GetEnglishName(newUnit);
                row.Unit = englishUnit;
                row.OnPropertyChanged(nameof(StockRow.Unit));
                row.OnPropertyChanged(nameof(StockRow.Unite));
                row.OnPropertyChanged(nameof(StockRow.UnitDisplay));
            }
        }

        private async void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            StockRow? row = dgvStock.SelectedItem is StockRow sr ? sr
                : dgvStock.CurrentItem as StockRow;

            if (row == null)
            {
                MessageBox.Show(Strings.stock_select_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var dialog = new Views.BarcodeDialog(row.IdArticle, row.Reference, row.Designation, row.PrixDetail, row.PrixGros, (int)row.Quant);
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();
            var dt = await DatabaseService.QueryAsync(
                "SELECT Code_barres FROM Stock WHERE ID_Article = @id",
                new[] { new FbParameter("@id", row.IdArticle) });
            if (dt.Rows.Count > 0)
            {
                string newCode = dt.Rows[0]["Code_barres"]?.ToString() ?? "";
                if (newCode != row.CodeBarres)
                {
                    row.CodeBarres = newCode;
                    row.OnPropertyChanged(nameof(StockRow.CodeBarres));
                    if (_indexById.TryGetValue(row.IdArticle, out var trgIdx))
                        trgIdx.CodeBarres = newCode;
                }
            }
        }

        private async void BtnPrintStock_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;

                var items = await GetFilteredStockItemsAsync();

                if (items.Count == 0)
                {
                    MessageBox.Show(Strings.stock_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var shop = await GetShopSettings();
                string searchText = txtSearch?.Text?.Trim() ?? "";
                string brandName = cmbMarqueFilter?.SelectedItem as string ?? "";
                int stateIdx = cbStockState?.SelectedIndex ?? _currentStockState;
                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(Path.GetTempPath(), $"Inventaire_Stock_{uniqueId}.pdf");

                await Task.Run(() =>
                {
                    var parts = new List<string>();
                    if (!string.IsNullOrEmpty(searchText))
                        parts.Add(string.Format(Strings.stock_search_label, searchText));
                    if (!string.IsNullOrEmpty(brandName) && brandName != Strings.stock_all_brands)
                        parts.Add(string.Format(Strings.stock_brand_label, brandName));
                    if (stateIdx >= 1 && stateIdx <= 3)
                        parts.Add(stateIdx switch
                        {
                            1 => Strings.stock_reports_status_out_of_stock,
                            2 => Strings.stock_reports_status_alert,
                            3 => Strings.stock_reports_status_available,
                            _ => ""
                        });
                    var desc = parts.Count > 0 ? string.Join(" | ", parts) : Strings.stock_all_products;
                    var report = new Reports.InventoryReport(shop,
                        () => Strings.stock_inventory_title,
                        () => desc,
                        items);
                    report.GeneratePdf(path);
                });

                var pdfViewer = new PdfViewerWindow(path, Strings.stock_inventory_title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                pnlLoading.Visibility = Visibility.Visible;

                var items = await GetFilteredStockItemsAsync();

                if (items.Count == 0)
                {
                    MessageBox.Show(Strings.stock_nothing_export, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "Excel Files (*.xlsx)|*.xlsx",
                    DefaultExt = ".xlsx",
                    FileName = $"Inventaire_Stock_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    var headers = new List<string>
                    {
                        Strings.stock_col_reference,
                        Strings.excel_col_code,
                        Strings.stock_col_designation,
                        Strings.stock_col_brand,
                        Strings.stock_col_category,
                        Strings.stock_col_unit,
                        Strings.report_col_qty,
                        Strings.stock_col_min_stock,
                        Strings.stock_col_purchase_price,
                        Strings.stock_col_wholesale_price,
                        Strings.stock_col_retail_price
                    };

                    var rows = items.Select(it => (IReadOnlyList<object>)new object[]
                    {
                        it.Reference,
                        it.CodeBarres,
                        it.Designation,
                        it.Rayon,
                        it.Category,
                        it.Unit,
                        it.Quant,
                        it.StockMin,
                        it.PrixAchat,
                        it.PrixGros,
                        it.PrixVente
                    }).ToList();

                    ExcelExportService.Export(saveDialog.FileName, headers, rows);
                    MessageBox.Show(Strings.stock_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        // âœ… FIX: Single reusable method for Print, Export, and Helper - no more code duplication
        private async Task<List<Reports.StockReportItem>> GetFilteredStockItemsAsync()
        {
            string search = txtSearch?.Text?.Trim() ?? "";
            string brand = cmbMarqueFilter?.SelectedItem as string ?? Strings.stock_all_brands;
            string category = cmbCategoryFilter?.SelectedItem as string ?? Strings.stock_all_categories;
            int stateIndex = cbStockState?.SelectedIndex ?? _currentStockState;
            var parms = new List<FbParameter>();
            string sql = "SELECT Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail FROM Stock WHERE 1=1";

            if (!string.IsNullOrEmpty(search))
            {
                sql += " AND (Code_barres = @search OR Reference STARTING WITH @search OR Designation CONTAINING @search)";
                parms.Add(new FbParameter("@search", search));
            }

            if (brand != Strings.stock_all_brands)
            {
                sql += " AND Marque = @brand";
                parms.Add(new FbParameter("@brand", brand));
            }

            if (category != Strings.stock_all_categories)
            {
                sql += " AND Category = @category";
                parms.Add(new FbParameter("@category", category));
            }

            if (stateIndex == 1)
                sql += " AND Quant <= 0";
            else if (stateIndex == 2)
                sql += " AND Quant <= Stock_Min";
            else if (stateIndex == 3)
                sql += " AND Quant > Stock_Min";

            sql += " ORDER BY Reference";

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            var items = new List<Reports.StockReportItem>(dt.Rows.Count);
            foreach (DataRow r in dt.Rows)
            {
                items.Add(new Reports.StockReportItem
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
            return items;
        }

        private string GetFilterDescription()
        {
            string search = txtSearch?.Text?.Trim() ?? "";
            string brand = cmbMarqueFilter?.SelectedItem as string ?? Strings.stock_all_brands;
            string category = cmbCategoryFilter?.SelectedItem as string ?? Strings.stock_all_categories;
            int stateIndex = cbStockState?.SelectedIndex ?? _currentStockState;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(search))
                parts.Add(string.Format(Strings.stock_search_label, search));
            if (brand != Strings.stock_all_brands)
                parts.Add(string.Format(Strings.stock_brand_label, brand));
            if (category != Strings.stock_all_categories)
                parts.Add(string.Format("{0}: {1}", Strings.stock_col_category, category));
            if (stateIndex >= 1 && stateIndex <= 3)
                parts.Add(stateIndex switch
                {
                    1 => Strings.stock_reports_status_out_of_stock,
                    2 => Strings.stock_reports_status_alert,
                    3 => Strings.stock_reports_status_available,
                    _ => ""
                });

            return parts.Count > 0 ? string.Join(" | ", parts) : Strings.stock_all_products;
        }

        private async Task<Reports.ShopInfo> GetShopSettings()
        {
            return await DatabaseService.GetShopInfoAsync();
        }

        private async void Page_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.F2:
                    if (dgvStock.SelectedItem is StockRow editRow)
                    {
                        e.Handled = true;
                        OpenEditProduct(editRow);
                    }
                    break;
                case Key.F3:
                    e.Handled = true;
                    BtnAddProduct_Click(sender, e);
                    break;
                case Key.F4:
                    e.Handled = true;
                    BtnEditUnit_Click(sender, e);
                    break;
                case Key.F5:
                    e.Handled = true;
                    BtnRefresh_Click(sender, e);
                    break;
                case Key.F7:
                    e.Handled = true;
                    BtnProductHistory_Click(sender, e);
                    break;
                case Key.F:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        txtSearch.Focus();
                        txtSearch.SelectAll();
                    }
                    break;
                case Key.B:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        if (dgvStock.SelectedItem is StockRow barcodeRow)
                            OpenBarcodeDialog(barcodeRow);
                    }
                    break;
                case Key.P:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        BtnPrintStock_Click(sender, e);
                    }
                    break;
                case Key.F6:
                    e.Handled = true;
                    cmbMarqueFilter?.Focus();
                    cmbMarqueFilter?.IsDropDownOpen = true;
                    break;
                case Key.E:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        BtnExport_Click(sender, e);
                    }
                    break;
                case Key.Delete:
                    e.Handled = true;
                    BtnDelete_Click(sender, e);
                    break;
            }
        }
    }

    public class StockRow : INotifyPropertyChanged
    {
        public int IdArticle { get; set; }
        public int Id => IdArticle;
        public string CodeBarres { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public decimal Quant { get; set; }
        public decimal StockMin { get; set; }
        public string Unit { get; set; } = "";
        public string Unite => Unit;
        public string UnitDisplay => Helpers.UnitHelper.GetLocalizedName(Unit);
        public decimal PrixAchat { get; set; }
        public decimal PrixGros { get; set; }
        public decimal PrixDetail { get; set; }
        public decimal Prix3 { get; set; }
        public decimal Prix4 { get; set; }
        public decimal Tva { get; set; }
        public byte[]? ImageData { get; set; }

        public DateTime? DatePeremption { get; set; }
        public string ExpiryDateDisplay => DatePeremption.HasValue ? DatePeremption.Value.ToString("dd/MM/yyyy") : "";
        public bool HasExpiryDate => DatePeremption.HasValue;

        // Expiry Status: 0 = Normal, 1 = Expiring Soon, 2 = Expired
        public int ExpiryStatus { get; set; }

        public Brush ExpiryBadgeBackground => ExpiryStatus switch
        {
            2 => new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2)),
            1 => new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEB)),
            _ => new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5))
        };

        public Brush ExpiryBadgeForeground => ExpiryStatus switch
        {
            2 => new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)),
            1 => new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09)),
            _ => new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57))
        };

        public Brush ExpiryBadgeBorder => ExpiryStatus switch
        {
            2 => new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA)),
            1 => new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A)),
            _ => new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0))
        };

        public bool IsOutOfStock => Quant <= 0;
        public bool IsLowStock => Quant > 0 && Quant <= StockMin;

        private static System.Windows.Media.ImageSource? _noImageSource;
        private System.Windows.Media.ImageSource? _cachedImageSource;

        public bool HasImage => ImageData != null && ImageData.Length > 0;

        public System.Windows.Media.ImageSource? ImageSource
        {
            get
            {
                if (_cachedImageSource == null)
                {
                    if (HasImage)
                        _cachedImageSource = LoadImageFromBytes(ImageData!);
                    else
                        _cachedImageSource = NoImageSource;
                }
                return _cachedImageSource;
            }
        }

        private static System.Windows.Media.ImageSource NoImageSource
        {
            get
            {
                if (_noImageSource == null)
                {
                    try
                    {
                        var path = System.IO.Path.Combine(System.AppContext.BaseDirectory, "Resources", "no_image.png");
                        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                        bitmap.BeginInit();
                        bitmap.UriSource = new Uri(path, UriKind.Absolute);
                        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        _noImageSource = bitmap;
                    }
                    catch { }
                }
                return _noImageSource!;
            }
        }

        private static System.Windows.Media.ImageSource LoadImageFromBytes(byte[] data)
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = new System.IO.MemoryStream(data);
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 120;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch { return NoImageSource; }
        }

        public Brush StatusBrush { get; set; } = Brushes.SeaGreen;
        public bool HasBarcode => !string.IsNullOrWhiteSpace(CodeBarres);

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
