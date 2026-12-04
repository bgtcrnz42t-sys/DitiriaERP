using FirebirdSql.Data.FirebirdClient;
using MahApps.Metro.IconPacks;
using Nexus.Helpers;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Data;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nexus.Views
{
    public partial class WholesalePage : Page, IRefreshableTab
    {
        private ObservableCollection<ProductItem> _allProducts = new();
        private List<SelectedProductItem> _selectedProducts = new();
        private bool _isPageLoaded = false;

        private const int PageSize = 50;
        private int _currentPage = 0;
        private int _totalCount = 0;
        private bool _isLoadingMore = false;
        private List<IndexedProduct> _index = new();
        private Dictionary<int, IndexedProduct> _indexById = new();
        private bool _indexReady = false;
        private bool _indexBuilding = false;
        private List<int> _filteredIds = new();
        private int _loadGeneration = 0;
        private long _knownCheckMaxId;
        private int _knownCheckCount;
        private decimal _knownCheckSum;
        private int _refreshRunning;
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
            public decimal SoldePct;
            public DateTime? SoldeEnd;
        }

        private string _searchTerm = "";
        private string _brandFilter = "";
        private string _categoryFilter = "";
        private bool _lowStockOnly = false;
        private bool _soldeOnly = false;
        private bool _isDiscountEnabled = true;

        private bool _isLoading;
        private readonly SemaphoreSlim _loadLock = new(1, 1);

        private string _currentInvoiceNumber = "001";
        private List<CustomerItem>? _customers;
        private CustomerItem? _selectedClient;
        private bool _isSaving;

        public WholesalePage()
        {
            this.Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US");

            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            _stockRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _stockRefreshTimer.Tick += async (s, e) => await RefreshStockIfChangedAsync();

            lblCurrentTime.Text = DateTime.Now.ToString("HH:mm");
            lblCurrentDate.Text = DateTime.Now.ToString("dd/MM/yyyy");

            this.Loaded += WholesalePage_Loaded;
            this.Unloaded += WholesalePage_Unloaded;
            this.PreviewKeyDown += Page_PreviewKeyDown;
        }

        private async void WholesalePage_Loaded(object sender, RoutedEventArgs e)
        {
            _stockRefreshTimer.Start();
            await ApplyDiscountSettingAsync();
            await InitializeAsync();
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            txtSearchProduct.Focus();
            InitPriceTypeCombo();
            ApplyFilterVisibility();
        }

        private async Task ApplyDiscountSettingAsync()
        {
            try
            {
                bool enabled = await DatabaseService.IsDiscountEnabledAsync();
                _isDiscountEnabled = enabled;
                if (btnFilterSolde != null)
                    btnFilterSolde.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                if (!enabled && _soldeOnly)
                {
                    _soldeOnly = false;
                    UpdateSoldeFilterButtonVisual();
                }
                foreach (var prod in _allProducts)
                    prod.DiscountFeaturesEnabled = enabled;
                foreach (var cart in _selectedProducts)
                {
                    cart.DiscountFeaturesEnabled = enabled;
                    if (!enabled && cart.DiscountPercent != 0m)
                        cart.DiscountPercent = 0m;
                }
                UpdateTotalLabelsOnly();
            }
            catch { }
        }

        private void ApplyFilterVisibility()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();
                if (btnFilter != null)
                    btnFilter.Visibility = hidden.ContainsKey("Stock_Marque") ? Visibility.Collapsed : Visibility.Visible;
                if (btnFilterCategory != null)
                    btnFilterCategory.Visibility = hidden.ContainsKey("Stock_Category") ? Visibility.Collapsed : Visibility.Visible;
            }
            catch { /* Keep all filter buttons visible on any error */ }
        }

        private void WholesalePage_Unloaded(object sender, RoutedEventArgs e)
        {
            _stockRefreshTimer.Stop();
            this.Loaded -= WholesalePage_Loaded;
            _loadLock?.Dispose();
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded) return;
            try
            {
                await ApplyDiscountSettingAsync();
                await LoadCustomersAsync();
                await RefreshStockIfChangedAsync();
            }
            catch { }
        }

        public void FocusDefaultElement()
        {
            if (txtSearchProduct != null)
            {
                txtSearchProduct.Focus();
                Keyboard.Focus(txtSearchProduct);
            }
            else
            {
                this.Focusable = true;
                this.Focus();
            }
        }

        private async Task InitializeAsync()
        {
            SetNewInvoiceNumber();
            await LoadCustomersAsync();
            await LoadProductsAsync();
            LoadPrinters();
            _isPageLoaded = true;
            UpdateUIState();
        }

        #region Data Classes
        public class ProductItem : INotifyPropertyChanged
        {
            public int ID_Article { get; set; }
            public string CodeBarres { get; set; } = "";
            public string Reference { get; set; } = "";
            public string Designation { get; set; } = "";
            public string Marque { get; set; } = "";
            public string Category { get; set; } = "";
            public decimal Quant { get; set; }
            public decimal StockMin { get; set; }
            public string Unit { get; set; } = "";
            public string UnitDisplay => Helpers.UnitHelper.GetLocalizedName(Unit);
            public decimal PrixAchat { get; set; }
            public decimal PrixGros { get; set; }
            public decimal PrixDetail { get; set; }
            public decimal Prix3 { get; set; }
            public decimal Prix4 { get; set; }
            public decimal SoldePct { get; set; }
            public DateTime? SoldeEnd { get; set; }
            public bool IsSelected { get; set; }
            public byte[]? ImageData { get; set; }

            private string _priceType = "PrixDetail";
            public string PriceType
            {
                get => _priceType;
                set
                {
                    if (_priceType != value)
                    {
                        _priceType = value;
                        OnPropertyChanged(nameof(PriceType));
                        OnPropertyChanged(nameof(CatalogPrice));
                        OnPropertyChanged(nameof(CurrentPrice));
                        OnPropertyChanged(nameof(ShowCatalogStrikethrough));
                    }
                }
            }

            private bool _discountFeaturesEnabled = true;
            public bool DiscountFeaturesEnabled
            {
                get => _discountFeaturesEnabled;
                set
                {
                    if (_discountFeaturesEnabled != value)
                    {
                        _discountFeaturesEnabled = value;
                        OnPropertyChanged(nameof(DiscountFeaturesEnabled));
                        OnPropertyChanged(nameof(HasActiveSolde));
                        OnPropertyChanged(nameof(SoldeBadgeText));
                        OnPropertyChanged(nameof(CurrentPrice));
                        OnPropertyChanged(nameof(ShowCatalogStrikethrough));
                    }
                }
            }

            public bool HasActiveSolde => DiscountFeaturesEnabled && SalesService.IsSoldeActive(SoldePct, SoldeEnd);
            public string SoldeBadgeText => HasActiveSolde ? string.Format(Strings.solde_badge_fmt, SoldePct) : "";

            public decimal CatalogPrice => PriceType switch
            {
                "PrixDetail" => PrixDetail,
                "Prix3" => Prix3,
                "Prix4" => Prix4,
                _ => PrixGros
            };

            public decimal CurrentPrice => HasActiveSolde
                ? SalesService.ComputeDiscountedUnitPrice(CatalogPrice, SoldePct)
                : CatalogPrice;

            public bool ShowCatalogStrikethrough => HasActiveSolde && CurrentPrice < CatalogPrice;

            private System.Windows.Media.ImageSource? _cachedImage;

            public System.Windows.Media.ImageSource? ImageSource
            {
                get
                {
                    if (_cachedImage == null)
                    {
                        if (ImageData != null && ImageData.Length > 0)
                            _cachedImage = LoadImageFromBytes(ImageData);
                        else
                            _cachedImage = NoImageSource;
                    }
                    return _cachedImage;
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public void OnPropertyChanged(string propertyName) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public class SelectedProductItem : INotifyPropertyChanged
        {
            public int ID_Article { get; set; }
            public string CodeBarres { get; set; } = "";
            public string Reference { get; set; } = "";
            public string Designation { get; set; } = "";
            public string Marque { get; set; } = "";
            public string Category { get; set; } = "";
            public string Unit { get; set; } = "";
            public byte[]? ImageData { get; set; }

            private System.Windows.Media.ImageSource? _cachedImage;

            public System.Windows.Media.ImageSource? ImageSource
            {
                get
                {
                    if (_cachedImage == null)
                    {
                        if (ImageData != null && ImageData.Length > 0)
                            _cachedImage = LoadImageFromBytes(ImageData);
                        else
                            _cachedImage = NoImageSource;
                    }
                    return _cachedImage;
                }
            }
            public decimal PrixAchat { get; set; }
            public decimal PrixGros { get; set; }
            public decimal PrixDetail { get; set; }
            public decimal Prix3 { get; set; }
            public decimal Prix4 { get; set; }

            private bool _discountFeaturesEnabled = true;
            public bool DiscountFeaturesEnabled
            {
                get => _discountFeaturesEnabled;
                set
                {
                    if (_discountFeaturesEnabled != value)
                    {
                        _discountFeaturesEnabled = value;
                        OnPropertyChanged(nameof(DiscountFeaturesEnabled));
                        OnPropertyChanged(nameof(HasDiscount));
                    }
                }
            }

            private string _priceType = "PrixGros";
            public string PriceType
            {
                get => _priceType;
                set
                {
                    if (_priceType != value)
                    {
                        _priceType = value;
                        OnPropertyChanged(nameof(PriceType));
                        OnPropertyChanged(nameof(CatalogUnitPrice));
                        OnPropertyChanged(nameof(CurrentPrice));
                        OnPropertyChanged(nameof(Montant));
                        OnPropertyChanged(nameof(IsBelowCost));
                    }
                }
            }

            public Action? OnCartPricingChanged { get; set; }

            private decimal _discountPercent;
            private string _discountPercentInput = "0";

            public decimal DiscountPercent
            {
                get => _discountPercent;
                set
                {
                    decimal clamped = Math.Round(Math.Clamp(value, 0m, 100m), 2, MidpointRounding.AwayFromZero);
                    if (_discountPercent != clamped || _discountPercentInput != clamped.ToString("0.##", CultureInfo.InvariantCulture))
                    {
                        _discountPercent = clamped;
                        _discountPercentInput = clamped.ToString("0.##", CultureInfo.InvariantCulture);
                        NotifyPricingChanged();
                    }
                }
            }

            public string DiscountPercentInput
            {
                get => _discountPercentInput;
                set
                {
                    string clean = (value ?? "").Trim();
                    if (_discountPercentInput == clean) return;
                    _discountPercentInput = clean;
                    OnPropertyChanged(nameof(DiscountPercentInput));

                    string norm = clean.Replace(',', '.');
                    decimal parsed = string.IsNullOrEmpty(norm)
                        ? 0m
                        : (decimal.TryParse(norm, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 0m, 100m) : _discountPercent);
                    parsed = Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
                    if (_discountPercent != parsed)
                    {
                        _discountPercent = parsed;
                        NotifyPricingChanged(skipInputNotify: true);
                    }
                }
            }

            private void NotifyPricingChanged(bool skipInputNotify = false)
            {
                OnPropertyChanged(nameof(DiscountPercent));
                if (!skipInputNotify) OnPropertyChanged(nameof(DiscountPercentInput));
                OnPropertyChanged(nameof(HasDiscount));
                OnPropertyChanged(nameof(CurrentPrice));
                OnPropertyChanged(nameof(Montant));
                OnPropertyChanged(nameof(LineSavings));
                OnPropertyChanged(nameof(IsBelowCost));
                OnCartPricingChanged?.Invoke();
            }

            public decimal MaxStock { get; set; }

            private decimal _selectedQuant = 1;
            public decimal SelectedQuant
            {
                get => _selectedQuant;
                set
                {
                    decimal val = value;

                    // 1. Prevent exceeding stock
                    if (val > MaxStock) val = MaxStock;
                    if (val < 0) val = 0;

                    // 2. Enforce Integer for Piece Units
                    if (IsPieceUnit)
                    {
                        val = Math.Round(val, 0);
                        if (val < 1 && MaxStock >= 1) val = 1; // Minimum 1 for pieces if stock allows
                    }
                    else
                    {
                        val = Math.Round(val, 3); // 3 decimals for weights/meters
                    }

                    _selectedQuant = val;
                    OnPropertyChanged(nameof(SelectedQuant));
                    OnPropertyChanged(nameof(Montant));
                    OnPropertyChanged(nameof(LineSavings));
                    OnPropertyChanged(nameof(DisplayQuantWithUnit));
                    OnCartPricingChanged?.Invoke();
                }
            }

            public decimal CatalogUnitPrice => PriceType switch
            {
                "PrixDetail" => PrixDetail,
                "Prix3" => Prix3,
                "Prix4" => Prix4,
                _ => PrixGros
            };

            public decimal CurrentPrice => SalesService.ComputeDiscountedUnitPrice(CatalogUnitPrice, DiscountPercent);
            public bool HasDiscount => DiscountFeaturesEnabled && DiscountPercent > 0m && CurrentPrice < CatalogUnitPrice;
            public bool IsBelowCost => PrixAchat > 0m && CurrentPrice < PrixAchat;
            public decimal Montant => CurrentPrice * SelectedQuant;
            public decimal LineSavings => Math.Max(0m, (CatalogUnitPrice - CurrentPrice) * SelectedQuant);
            public string DisplayQuantWithUnit => UnitHelper.DisplayQuantWithUnit(SelectedQuant, Unit);

            public bool IsPieceUnit => UnitHelper.IsPieceUnit(Unit);

            public decimal Step => UnitHelper.GetStep(Unit);

            public string QtyFormat => UnitHelper.QtyFormat(Unit);

            public event PropertyChangedEventHandler? PropertyChanged;
            protected void OnPropertyChanged(string propertyName) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private static System.Windows.Media.ImageSource? _noImageSource;
        private static System.Windows.Media.ImageSource NoImageSource
        {
            get
            {
                if (_noImageSource == null)
                {
                    try
                    {
                        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "no_image.png");
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(path, UriKind.Absolute);
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        _noImageSource = bmp;
                    }
                    catch { _noImageSource = null; }
                }
                return _noImageSource!;
            }
        }

        private static System.Windows.Media.ImageSource LoadImageFromBytes(byte[] data)
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new System.IO.MemoryStream(data);
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 120;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        public class CustomerItem
        {
            public int ID_Client { get; set; }
            public string Nom_Client { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Email { get; set; } = "";
            public string NIF { get; set; } = "";
            public string ICE { get; set; } = "";
            public string RC { get; set; } = "";
            public string NIS { get; set; } = "";
            public decimal Remise { get; set; }
        }
        #endregion

        #region Invoice Number Generation
        private bool _isWholesale => _selectedClient != null && _selectedClient.ID_Client > 0;

        private static string GenerateInvoiceNumber()
        {
            return DateTime.Now.ToString("yyMMddHHmmss") + Random.Shared.Next(0, 10000).ToString("D4");
        }

        private void SetNewInvoiceNumber()
        {
            _currentInvoiceNumber = GenerateInvoiceNumber();
            lblInvoiceNumber.Text = _currentInvoiceNumber;
        }
        #endregion

        #region Data Loading
        private async Task LoadCustomersAsync()
        {
            try
            {
                DatabaseService.EnsureGmailSettingsColumns();
                DataTable dt = await DatabaseService.QueryAsync("SELECT ID_Client, Nom_Client, Telephone, Email, NIF, ICE, RC, NIS, Remise FROM Clients WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom_Client");
                var customers = new List<CustomerItem>();

                foreach (DataRow row in dt.Rows)
                {
                    customers.Add(new CustomerItem
                    {
                        ID_Client = Convert.ToInt32(row["ID_Client"]),
                        Nom_Client = row["Nom_Client"] == DBNull.Value ? "" : row["Nom_Client"].ToString() ?? "",
                        Phone = dt.Columns.Contains("Telephone") ? (row["Telephone"] == DBNull.Value ? "" : row["Telephone"].ToString() ?? "") : "",
                        Email = dt.Columns.Contains("Email") ? (row["Email"] == DBNull.Value ? "" : row["Email"].ToString() ?? "") : "",
                        NIF = dt.Columns.Contains("NIF") ? (row["NIF"] == DBNull.Value ? "" : row["NIF"].ToString() ?? "") : "",
                        ICE = dt.Columns.Contains("ICE") ? (row["ICE"] == DBNull.Value ? "" : row["ICE"].ToString() ?? "") : "",
                        RC = dt.Columns.Contains("RC") ? (row["RC"] == DBNull.Value ? "" : row["RC"].ToString() ?? "") : "",
                        NIS = dt.Columns.Contains("NIS") ? (row["NIS"] == DBNull.Value ? "" : row["NIS"].ToString() ?? "") : "",
                        Remise = dt.Columns.Contains("Remise") && row["Remise"] != DBNull.Value ? Convert.ToDecimal(row["Remise"]) : 0m
                    });
                }

                customers.Insert(0, new CustomerItem { ID_Client = 0, Nom_Client = Strings.pos_no_client });
                _customers = customers;
                _selectedClient = customers[0];
                if (lblSelectedClient != null) lblSelectedClient.Text = Strings.pos_no_client;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_load_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ItemsProducts_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!_isPageLoaded) return;
            if (_isLoading || _isLoadingMore) return;
            if (e.VerticalChange <= 0) return;

            var sv = sender as ScrollViewer ?? FindScrollViewer(itemsProducts);
            if (sv == null) return;

            if (sv.VerticalOffset >= sv.ScrollableHeight - 300)
            {
                if (_allProducts.Count >= _totalCount) return;
                _ = LoadPageAsync(_currentPage + 1, append: true);
            }
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer sv) return sv;
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }

        private async Task LoadProductsAsync()
        {
            _isLoading = true;
            UpdateLoadingState();
            if (!_indexReady && !_indexBuilding)
            {
                _indexBuilding = true;
                _ = FinishIndexBuildAsync();
            }
            await LoadPageAsync(0);
        }

        private async Task LoadPageAsync(int page, bool append = false)
        {
            int generation = ++_loadGeneration;
            await _loadLock.WaitAsync(); try
            {
                if (!_indexReady)
                {
                    await LoadPageLegacyAsync(page, append, generation);
                    return;
                }

                _isLoading = !append || _allProducts.Count == 0;
                if (append) _isLoadingMore = true;
                UpdateLoadingState();

                if (!append)
                {
                    _allProducts.Clear();
                    _currentPage = 0;
                    _filteredIds.Clear();
                    foreach (var p in _index)
                        if (MatchesFilter(p)) _filteredIds.Add(p.Id);
                    _totalCount = _filteredIds.Count;
                }

                int skip = page * PageSize;
                var pageIds = new List<int>(PageSize);
                for (int i = skip; i < _filteredIds.Count && i < skip + PageSize; i++)
                    pageIds.Add(_filteredIds[i]);

                var products = new List<ProductItem>(pageIds.Count);
                if (pageIds.Count > 0)
                {
                    var idParams = pageIds.Select((_, i) => $"@id{i}").ToArray();
                    var pars = pageIds.Select((id, i) => new FbParameter($"@id{i}", id)).ToArray();
                    bool hasSolde = await StockService.HasSoldeColumnsAsync();
                    string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
                    string query = $@"SELECT ID_Article, Code_barres, Reference, Designation, Marque, Category,
                                        Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4, Imag{soldeCols}
                                        FROM Stock WHERE ID_Article IN ({string.Join(",", idParams)})";
                    DataTable dt = await DatabaseService.QueryAsync(query, pars);

                    if (generation != _loadGeneration) return;

                    var lookup = new Dictionary<int, ProductItem>(pageIds.Count);
                    string activeTier = cmbPriceType?.SelectedValue?.ToString() ?? "PrixDetail";
                    bool discOn = _isDiscountEnabled;
                    foreach (DataRow row in dt.Rows)
                    {
                        var item = BuildProduct(row, activeTier, discOn);
                        lookup[item.ID_Article] = item;
                    }
                    foreach (int id in pageIds)
                    {
                        if (lookup.TryGetValue(id, out var found))
                            products.Add(found);
                    }
                }

                if (generation != _loadGeneration) return;

                if (append)
                {
                    foreach (var p in products)
                        _allProducts.Add(p);
                }
                else
                {
                    foreach (var p in products)
                        _allProducts.Add(p);
                    itemsProducts.ItemsSource = _allProducts;
                }

                _currentPage = page;
                lblProductStatus.Text = string.Format(Strings.wholesale_item_count, _totalCount);
            }
            catch (Exception ex)
            {
                if (generation == _loadGeneration)
                    MessageBox.Show(string.Format(Strings.wholesale_load_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { _loadLock.Release(); _isLoading = false; _isLoadingMore = false; UpdateLoadingState(); }
        }

        private async Task LoadPageLegacyAsync(int page, bool append, int generation)
        {
            _isLoading = !append || _allProducts.Count == 0;
            if (append) _isLoadingMore = true;
            UpdateLoadingState();

            if (!append)
            {
                _allProducts.Clear();
                _currentPage = 0;
            }
            int skip = page * PageSize;
            string where = "Quant > 0";
            var pars = new List<FbParameter>();
            if (!string.IsNullOrEmpty(_brandFilter))
            {
                where += " AND Marque = @brand";
                pars.Add(new FbParameter("@brand", _brandFilter));
            }
            if (!string.IsNullOrEmpty(_categoryFilter))
            {
                where += " AND Category = @category";
                pars.Add(new FbParameter("@category", _categoryFilter));
            }
            if (_lowStockOnly)
            {
                where += " AND Quant < Stock_Min";
            }
            bool hasSolde = await StockService.HasSoldeColumnsAsync();
            if (_soldeOnly && hasSolde)
            {
                where += " AND COALESCE(SOLDE_PCT, 0) > 0 AND (SOLDE_END IS NULL OR SOLDE_END >= CURRENT_DATE)";
            }
            if (!string.IsNullOrEmpty(_searchTerm))
            {
                where += @" AND (LOWER(Reference) LIKE @search OR LOWER(Designation) LIKE @search OR LOWER(Marque) LIKE @search OR LOWER(Category) LIKE @search OR LOWER(Code_barres) LIKE @search)";
                pars.Add(new FbParameter("@search", "%" + _searchTerm.ToLowerInvariant() + "%"));
            }

            string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
            string query = $@"SELECT FIRST {PageSize} SKIP {skip} ID_Article, Code_barres, Reference, Designation, Marque, Category, 
                                Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4, Imag{soldeCols}
                                FROM Stock WHERE {where} ORDER BY Reference, ID_Article";
            DataTable dt = await DatabaseService.QueryAsync(query, pars.ToArray());

            if (generation != _loadGeneration) return;

            string activeTier = cmbPriceType?.SelectedValue?.ToString() ?? "PrixDetail";
            bool discOn = _isDiscountEnabled;
            var products = await Task.Run(() =>
            {
                var list = new List<ProductItem>(dt.Rows.Count);
                foreach (DataRow row in dt.Rows)
                    list.Add(BuildProduct(row, activeTier, discOn));
                return list;
            });

            if (generation != _loadGeneration) return;

            if (append)
            {
                foreach (var p in products)
                    _allProducts.Add(p);
            }
            else
            {
                foreach (var p in products)
                    _allProducts.Add(p);
                itemsProducts.ItemsSource = _allProducts;
            }

            if (!append && _indexReady)
                _totalCount = await GetFilteredCountAsync();

            if (generation != _loadGeneration) return;
            _currentPage = page;
            lblProductStatus.Text = string.Format(Strings.wholesale_item_count, _totalCount);
        }

        private bool MatchesFilter(IndexedProduct p)
        {
            if (!string.IsNullOrEmpty(_brandFilter) && !string.Equals(p.Marque, _brandFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(_categoryFilter) && !string.Equals(p.Category, _categoryFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (_lowStockOnly && !(p.Quant < p.StockMin))
                return false;
            if (_soldeOnly && !SalesService.IsSoldeActive(p.SoldePct, p.SoldeEnd))
                return false;
            if (!string.IsNullOrEmpty(_searchTerm))
            {
                string s = _searchTerm;
                if (p.CodeBarres.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.Reference.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.Designation.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.Marque.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.Category.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }
            return true;
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? string.Empty : Convert.ToString(v) ?? string.Empty;
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);

        private static ProductItem BuildProduct(DataRow row, string priceType = "PrixDetail", bool discountFeaturesEnabled = true)
        {
            byte[]? imageData = null;
            if (row["Imag"] is byte[] imgBytes && imgBytes.Length > 0)
                imageData = imgBytes;
            else if (row["Imag"] is string imgStr && !string.IsNullOrEmpty(imgStr))
            { try { imageData = Convert.FromBase64String(imgStr); } catch { } }

            decimal soldePct = row.Table.Columns.Contains("SOLDE_PCT") ? ToDec(row["SOLDE_PCT"]) : 0m;
            DateTime? soldeEnd = row.Table.Columns.Contains("SOLDE_END") && row["SOLDE_END"] != DBNull.Value
                ? Convert.ToDateTime(row["SOLDE_END"]) : null;

            return new ProductItem
            {
                ID_Article = Convert.ToInt32(row["ID_Article"]),
                CodeBarres = row["Code_barres"]?.ToString() ?? "",
                Reference = row["Reference"]?.ToString() ?? "",
                Designation = row["Designation"]?.ToString() ?? "",
                Marque = row["Marque"]?.ToString() ?? "",
                Category = row.Table.Columns.Contains("Category") && row["Category"] != DBNull.Value ? row["Category"].ToString() ?? "" : "",
                Quant = row["Quant"] == DBNull.Value ? 0 : Convert.ToDecimal(row["Quant"]),
                StockMin = row["Stock_Min"] == DBNull.Value ? 0 : Convert.ToDecimal(row["Stock_Min"]),
                Unit = row["Unit"]?.ToString() ?? "",
                PrixAchat = row["Prix_Achat"] == DBNull.Value ? 0 : Convert.ToDecimal(row["Prix_Achat"]),
                PrixGros = row["Prix_Gros"] == DBNull.Value ? 0 : Convert.ToDecimal(row["Prix_Gros"]),
                PrixDetail = row["Prix_Detail"] == DBNull.Value ? 0 : Convert.ToDecimal(row["Prix_Detail"]),
                Prix3 = row.Table.Columns.Contains("Prix_3") && row["Prix_3"] != DBNull.Value ? Convert.ToDecimal(row["Prix_3"]) : 0,
                Prix4 = row.Table.Columns.Contains("Prix_4") && row["Prix_4"] != DBNull.Value ? Convert.ToDecimal(row["Prix_4"]) : 0,
                SoldePct = soldePct,
                SoldeEnd = soldeEnd,
                DiscountFeaturesEnabled = discountFeaturesEnabled,
                PriceType = priceType,
                ImageData = imageData
            };
        }

        private async Task LoadIndexAsync()
        {
            try
            {
                bool hasSolde = await StockService.HasSoldeColumnsAsync();
                string cols = hasSolde
                    ? "ID_Article, Code_barres, Reference, Designation, Marque, Category, Quant, Stock_Min, COALESCE(SOLDE_PCT, 0), SOLDE_END"
                    : "ID_Article, Code_barres, Reference, Designation, Marque, Category, Quant, Stock_Min";
                DataTable probe = await DatabaseService.QueryAsync(
                    "SELECT MIN(ID_Article) AS Mn, MAX(ID_Article) AS Mx, COUNT(*) AS C FROM Stock WHERE Quant > 0");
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
                    _knownCheckMaxId = 0;
                    _knownCheckCount = 0;
                    _knownCheckSum = 0m;
                    return;
                }

                static DateTime? ReadNullableDate(FbDataReader rd, int colIdx)
                {
                    if (rd.FieldCount <= colIdx || rd.IsDBNull(colIdx)) return null;
                    try { return Convert.ToDateTime(rd.GetValue(colIdx)); } catch { return null; }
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
                        $"SELECT {cols} FROM Stock WHERE Quant > 0 AND ID_Article >= @lo AND ID_Article <= @hi",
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
                                SoldePct = hasSolde && reader.FieldCount > 8 ? ToDec(reader.GetValue(8)) : 0m,
                                SoldeEnd = hasSolde ? ReadNullableDate(reader, 9) : null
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
                        DatabaseService.Read(
                            $"SELECT {cols} FROM Stock WHERE Quant > 0",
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
                                    SoldePct = hasSolde && reader.FieldCount > 8 ? ToDec(reader.GetValue(8)) : 0m,
                                    SoldeEnd = hasSolde ? ReadNullableDate(reader, 9) : null
                                });
                            });
                        if (full.Count > built.Count)
                            built = full;
                    }

                    built.Sort((a, b) =>
                    {
                        int c = string.CompareOrdinal(a.Reference, b.Reference);
                        return c != 0 ? c : a.Id.CompareTo(b.Id);
                    });
                    var byId = new Dictionary<int, IndexedProduct>(built.Count);
                    long knownMax = 0;
                    decimal csum = 0m;
                    foreach (var p in built)
                    {
                        byId[p.Id] = p;
                        if (p.Id > knownMax) knownMax = p.Id;
                        csum += p.Quant;
                    }
                    return (built, byId, knownMax, csum);
                });

                _index = result.built;
                _indexById = result.byId;
                _indexReady = true;
                _knownCheckMaxId = result.knownMax;
                _knownCheckCount = result.built.Count;
                _knownCheckSum = result.csum;
            }
            catch
            {
                _indexReady = false;
            }
        }

        private async Task FinishIndexBuildAsync()
        {
            try
            {
                await LoadIndexAsync();
                if (_indexReady)
                {
                    ApplyIndexToUi();
                    await RefreshVisibleCardsAsync();
                }
            }
            catch
            {
                // Best-effort — the UI keeps working through the direct query path.
            }
            finally
            {
                _indexBuilding = false;
            }
        }

        private async Task RefreshVisibleCardsAsync()
        {
            try
            {
                var cards = _allProducts.ToList();
                if (cards.Count == 0) return;
                var visibleIds = cards.Select(p => p.ID_Article).Distinct().ToList();
                var idParams = new string[visibleIds.Count];
                var pars = new FbParameter[visibleIds.Count];
                for (int i = 0; i < visibleIds.Count; i++)
                {
                    idParams[i] = $"@id{i}";
                    pars[i] = new FbParameter($"@id{i}", visibleIds[i]);
                }
                bool hasSolde = await StockService.HasSoldeColumnsAsync();
                string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
                string sql = $"""
                    SELECT ID_Article, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4{soldeCols}
                    FROM Stock WHERE ID_Article IN ({string.Join(",", idParams)})
                    """;
                DataTable dt = await DatabaseService.QueryAsync(sql, pars);
                var freshById = new Dictionary<int, (decimal q, decimal sm, decimal pa, decimal pg, decimal pd, decimal p3, decimal p4, decimal spct, DateTime? send)>(dt.Rows.Count);
                foreach (DataRow r in dt.Rows)
                {
                    int id = ToInt(r["ID_Article"]);
                    decimal spct = hasSolde && dt.Columns.Contains("SOLDE_PCT") ? ToDec(r["SOLDE_PCT"]) : 0m;
                    DateTime? send = hasSolde && dt.Columns.Contains("SOLDE_END") && r["SOLDE_END"] != DBNull.Value ? Convert.ToDateTime(r["SOLDE_END"]) : null;
                    freshById[id] = (ToDec(r["Quant"]), ToDec(r["Stock_Min"]), ToDec(r["Prix_Achat"]),
                        ToDec(r["Prix_Gros"]), ToDec(r["Prix_Detail"]), ToDec(r["Prix_3"]), ToDec(r["Prix_4"]), spct, send);
                }

                foreach (var card in cards)
                {
                    if (!freshById.TryGetValue(card.ID_Article, out var fresh)) continue;
                    card.Quant = fresh.q;
                    card.StockMin = fresh.sm;
                    card.PrixAchat = fresh.pa;
                    card.PrixGros = fresh.pg;
                    card.PrixDetail = fresh.pd;
                    card.Prix3 = fresh.p3;
                    card.Prix4 = fresh.p4;
                    card.SoldePct = fresh.spct;
                    card.SoldeEnd = fresh.send;
                    card.OnPropertyChanged(nameof(ProductItem.Quant));
                    card.OnPropertyChanged(nameof(ProductItem.StockMin));
                    card.OnPropertyChanged(nameof(ProductItem.PrixAchat));
                    card.OnPropertyChanged(nameof(ProductItem.PrixGros));
                    card.OnPropertyChanged(nameof(ProductItem.PrixDetail));
                    card.OnPropertyChanged(nameof(ProductItem.Prix3));
                    card.OnPropertyChanged(nameof(ProductItem.Prix4));
                    card.OnPropertyChanged(nameof(ProductItem.SoldePct));
                    card.OnPropertyChanged(nameof(ProductItem.SoldeEnd));
                    card.OnPropertyChanged(nameof(ProductItem.HasActiveSolde));
                    card.OnPropertyChanged(nameof(ProductItem.SoldeBadgeText));
                    card.OnPropertyChanged(nameof(ProductItem.CatalogPrice));
                    card.OnPropertyChanged(nameof(ProductItem.CurrentPrice));
                    card.OnPropertyChanged(nameof(ProductItem.ShowCatalogStrikethrough));
                }
            }
            catch
            {
                // Best-effort — visible cards stay as-is on any failure.
            }
        }

        private void ApplyIndexToUi()
        {
            _filteredIds.Clear();
            foreach (var p in _index)
                if (MatchesFilter(p)) _filteredIds.Add(p.Id);
            _totalCount = _filteredIds.Count;
            if (lblProductStatus != null)
                lblProductStatus.Text = string.Format(Strings.wholesale_item_count, _totalCount);
        }

        private async Task RefreshStockIfChangedAsync()
        {
            if (_indexBuilding || Interlocked.Exchange(ref _refreshRunning, 1) != 0) return;
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT MAX(ID_Article) AS M, COUNT(*) AS C, COALESCE(SUM(Quant),0) AS S FROM Stock WHERE Quant > 0");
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
                    ApplyIndexToUi();
                    await RefreshVisibleCardsAsync();
                }
            }
            catch
            {
                // Best-effort background refresh — never disrupts the UI.
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRunning, 0);
            }
        }

        private async Task<int> GetFilteredCountAsync()
        {
            try
            {
                string where = "Quant > 0";
                var pars = new List<FbParameter>();
                if (!string.IsNullOrEmpty(_brandFilter))
                {
                    where += " AND Marque = @brand";
                    pars.Add(new FbParameter("@brand", _brandFilter));
                }
                if (!string.IsNullOrEmpty(_categoryFilter))
                {
                    where += " AND Category = @category";
                    pars.Add(new FbParameter("@category", _categoryFilter));
                }
                if (_lowStockOnly)
                {
                    where += " AND Quant < Stock_Min";
                }
                if (_soldeOnly && await StockService.HasSoldeColumnsAsync())
                {
                    where += " AND COALESCE(SOLDE_PCT, 0) > 0 AND (SOLDE_END IS NULL OR SOLDE_END >= CURRENT_DATE)";
                }
                if (!string.IsNullOrEmpty(_searchTerm))
                {
                    where += @" AND (LOWER(Reference) LIKE @search OR LOWER(Designation) LIKE @search OR LOWER(Marque) LIKE @search OR LOWER(Category) LIKE @search OR LOWER(Code_barres) LIKE @search)";
                    pars.Add(new FbParameter("@search", "%" + _searchTerm.ToLowerInvariant() + "%"));
                }

                string countQuery = $"SELECT COUNT(*) FROM Stock WHERE {where}";
                var dt = await DatabaseService.QueryAsync(countQuery, pars.ToArray());
                if (dt.Rows.Count > 0 && dt.Rows[0][0] != DBNull.Value)
                    return Convert.ToInt32(dt.Rows[0][0]);
            }
            catch { }
            return _allProducts.Count;
        }

        private async Task UpdateSoldQuantitiesAsync(List<int> soldArticleIds)
        {
            if (soldArticleIds.Count == 0) return;
            try
            {
                var placeholders = soldArticleIds.Select((_, i) => $"@p{i}").ToList();
                var pars = soldArticleIds.Select((id, i) => new FbParameter($"@p{i}", id)).ToArray();
                string query = $"SELECT ID_Article, Quant FROM Stock WHERE ID_Article IN ({string.Join(",", placeholders)})";
                DataTable dt = await DatabaseService.QueryAsync(query, pars);
                var lookup = dt.Rows.Cast<DataRow>()
                    .ToDictionary(r => Convert.ToInt32(r["ID_Article"]), r => r["Quant"] == DBNull.Value ? 0m : Convert.ToDecimal(r["Quant"]));
                foreach (var p in _allProducts)
                    if (lookup.TryGetValue(p.ID_Article, out var q))
                        p.Quant = q;
                foreach (var kv in lookup)
                {
                    if (_indexById.TryGetValue(kv.Key, out var idx))
                        idx.Quant = kv.Value;
                }
                var view = CollectionViewSource.GetDefaultView(itemsProducts.ItemsSource);
                view?.Refresh();
            }
            catch { }
        }
        #endregion

        #region Price Type
        private async void InitPriceTypeCombo()
        {
            cmbPriceType.Items.Clear();
            cmbPriceType.Items.Add(new KeyValuePair<string, string>("PrixGros", Strings.sale_price1));
            cmbPriceType.Items.Add(new KeyValuePair<string, string>("PrixDetail", Strings.sale_price2));

            bool show3 = true, show4 = true;
            try
            {
                var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 ShowPrice3, ShowPrice4 FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    var r = dt.Rows[0];
                    show3 = !dt.Columns.Contains("ShowPrice3") || Convert.ToBoolean(r["ShowPrice3"]);
                    show4 = !dt.Columns.Contains("ShowPrice4") || Convert.ToBoolean(r["ShowPrice4"]);
                }
            }
            catch { }

            if (show3) cmbPriceType.Items.Add(new KeyValuePair<string, string>("Prix3", Strings.sale_price3));
            if (show4) cmbPriceType.Items.Add(new KeyValuePair<string, string>("Prix4", Strings.sale_price4));

            cmbPriceType.DisplayMemberPath = "Value";
            cmbPriceType.SelectedValuePath = "Key";
            cmbPriceType.SelectedValue = "PrixDetail";
        }

        private void CmbPriceType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string priceType = cmbPriceType.SelectedValue?.ToString() ?? "PrixGros";
            foreach (var item in _selectedProducts)
                item.PriceType = priceType;
            foreach (var item in _allProducts)
                item.PriceType = priceType;
            UpdateUIState();
        }

        private async void BtnPickClient_Click(object sender, RoutedEventArgs e)
        {
            await PickClientAsync();
        }

        private async Task PickClientAsync()
        {
            if (_customers == null)
                await LoadCustomersAsync();
            if (_customers == null || _customers.Count == 0) return;

            var items = _customers.Select(c => new EntityPickerDialog.EntityItem
            {
                Id = c.ID_Client,
                Name = c.Nom_Client,
                Detail = c.Phone
            });

            var dialog = new EntityPickerDialog(
                Strings.wholesale_customer_picker_title,
                items,
                Strings.wholesale_customer_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.wholesale_customer_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                addLabel: Strings.wholesale_customer_picker_add,
                reloadItems: async () =>
                {
                    await LoadCustomersAsync();
                    return (_customers ?? new List<CustomerItem>())
                        .Select(c => new EntityPickerDialog.EntityItem
                        {
                            Id = c.ID_Client,
                            Name = c.Nom_Client,
                            Detail = c.Phone
                        });
                },
                kind: EntityPickerDialog.PickerKind.Client)
            { Owner = Window.GetWindow(this) };

            if (dialog.ShowDialog() == true && dialog.SelectedItem != null)
            {
                _selectedClient = _customers.FirstOrDefault(c => c.ID_Client == dialog.SelectedItem.Id);
                if (_selectedClient != null && lblSelectedClient != null)
                    lblSelectedClient.Text = _selectedClient.Nom_Client;
                await UpdateSelectedClientDebtAlertAsync();
            }
        }
        #endregion

        #region Search & Filtering
        private System.Windows.Threading.DispatcherTimer? _searchDebounce;

        private void TxtSearchProduct_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isPageLoaded) return;

            _searchDebounce?.Stop();
            _searchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _searchDebounce.Tick += async (s, args) =>
            {
                _searchDebounce.Stop();
                await ApplySearchAsync(txtSearchProduct.Text);
            };
            _searchDebounce.Start();
        }

        private async Task ApplySearchAsync(string rawSearch)
        {
            string search = rawSearch?.Trim() ?? "";

            if (_scannerMode && search.Length >= 3)
            {
                var scanMatch = await FindProductByCodeAsync(search);
                if (scanMatch != null)
                {
                    if (await IsProductExpiredAsync(scanMatch.ID_Article, scanMatch.Designation))
                    {
                        txtSearchProduct.Text = "";
                        return;
                    }
                    AddProductToCart(scanMatch);
                    txtSearchProduct.Text = "";
                    btnClearSearch.Visibility = Visibility.Collapsed;
                    lblStatusText.Text = Strings.stock_ready;
                    lblProductStatus.Text = string.Format(Strings.wholesale_item_count, _totalCount);
                    return;
                }
            }

            bool changed = _searchTerm != search;
            _searchTerm = search;
            btnClearSearch.Visibility = string.IsNullOrEmpty(search) ? Visibility.Collapsed : Visibility.Visible;
            lblStatusText.Text = string.IsNullOrEmpty(search) ? Strings.stock_ready : search;

            if (changed)
                await LoadPageAsync(0);
            else
                lblProductStatus.Text = string.Format(Strings.wholesale_item_count, _totalCount);
        }

        private async Task<ProductItem?> FindProductByCodeAsync(string code)
        {
            try
            {
                bool hasSolde = await StockService.HasSoldeColumnsAsync();
                string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
                string query = $@"SELECT FIRST 1 ID_Article, Code_barres, Reference, Designation, Marque, Category,
                                    Quant, Stock_Min, Unit, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4, Imag{soldeCols}
                                    FROM Stock WHERE Quant > 0 AND (Code_barres = @c OR Reference = @c)";
                DataTable dt = await DatabaseService.QueryAsync(query, new[] { new FbParameter("@c", code) });
                if (dt.Rows.Count == 0) return null;
                string activeTier = cmbPriceType?.SelectedValue?.ToString() ?? "PrixDetail";
                return BuildProduct(dt.Rows[0], activeTier, _isDiscountEnabled);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_load_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearchProduct.Text = "";
            _searchTerm = "";
            btnClearSearch.Visibility = Visibility.Collapsed;
            txtSearchProduct.Focus();
            lblStatusText.Text = Strings.stock_ready;
            _ = LoadPageAsync(0);
        }

        private bool _scannerMode = false;

        private void BtnScannerMode_Click(object sender, RoutedEventArgs e)
        {
            _scannerMode = !_scannerMode;

            var btn = sender as Button ?? btnScannerMode;
            if (_scannerMode)
            {
                btn.Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
                btn.ToolTip = Strings.settings_scanner_mode_tooltip;
                lblStatusText.Text = Strings.settings_scanner_mode;
            }
            else
            {
                btn.Background = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
                btn.ToolTip = Strings.sale_scanner_off_tooltip;
                lblStatusText.Text = Strings.stock_ready;
            }

            txtSearchProduct.Focus();
            txtSearchProduct.SelectAll();
        }

        public void ProcessRemoteBarcode(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode)) return;

            _scannerMode = true;
            if (btnScannerMode != null)
                btnScannerMode.Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            txtSearchProduct.Text = barcode;
            lblStatusText.Text = string.Format(Strings.sale_remote_scanner, barcode);
        }

        private void BtnFilter_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;

            ContextMenu cm = new ContextMenu();

            // 1. All Products
            MenuItem miAll = new MenuItem { Header = Strings.stock_all_products, Icon = new PackIconFontAwesome { Kind = PackIconFontAwesomeKind.ListSolid, Width = 10 } };
            miAll.Click += (s, ex) =>
            {
                _brandFilter = "";
                _categoryFilter = "";
                _lowStockOnly = false;
                _soldeOnly = false;
                UpdateSoldeFilterButtonVisual();
                txtSearchProduct.Text = "";
                _searchTerm = "";
                lblStatusText.Text = Strings.stock_ready;
                _ = LoadPageAsync(0);
            };
            cm.Items.Add(miAll);
            cm.Items.Add(new Separator());

            // 2. Filter by Stock Level
            MenuItem miLowStock = new MenuItem { Header = Strings.settings_filter_low_stock, Icon = new PackIconFontAwesome { Kind = PackIconFontAwesomeKind.TriangleExclamationSolid, Width = 10, Foreground = Brushes.Orange } };
            miLowStock.Click += (s, ex) =>
            {
                _brandFilter = "";
                _categoryFilter = "";
                _lowStockOnly = true;
                _soldeOnly = false;
                UpdateSoldeFilterButtonVisual();
                lblStatusText.Text = Strings.settings_filter_low_stock;
                _ = LoadPageAsync(0);
            };
            cm.Items.Add(miLowStock);
            cm.Items.Add(new Separator());

            // 3. Dynamic Brands
            BuildBrandFilterMenu(cm, btn);
        }

        private async void BuildBrandFilterMenu(ContextMenu cm, Button btn)
        {
            try
            {
                cm.MaxHeight = 420;
                System.Windows.Controls.ScrollViewer.SetVerticalScrollBarVisibility(cm, System.Windows.Controls.ScrollBarVisibility.Auto);
                var dt = await DatabaseService.QueryAsync("SELECT DISTINCT Marque FROM Stock WHERE Quant > 0 AND Marque IS NOT NULL AND Marque <> '' ORDER BY Marque");
                var brands = dt.Rows.Cast<DataRow>()
                    .Select(r => r["Marque"]?.ToString() ?? "")
                    .Where(b => !string.IsNullOrEmpty(b));

                foreach (var brand in brands)
                {
                    MenuItem miBrand = new MenuItem { Header = brand };
                    string capturedBrand = brand;
                    miBrand.Click += (s, ex) =>
                    {
                        _brandFilter = capturedBrand;
                        _categoryFilter = "";
                        _lowStockOnly = false;
                        lblStatusText.Text = string.Format(Strings.sale_brand_filter, capturedBrand);
                        _ = LoadPageAsync(0);
                    };
                    cm.Items.Add(miBrand);
                }

                cm.PlacementTarget = btn;
                cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                cm.IsOpen = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_load_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnFilterCategory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;

            ContextMenu cm = new ContextMenu();

            // 1. All Products
            MenuItem miAll = new MenuItem { Header = Strings.stock_all_products, Icon = new PackIconFontAwesome { Kind = PackIconFontAwesomeKind.ListSolid, Width = 10 } };
            miAll.Click += (s, ex) =>
            {
                _categoryFilter = "";
                _soldeOnly = false;
                UpdateSoldeFilterButtonVisual();
                txtSearchProduct.Text = "";
                _searchTerm = "";
                lblStatusText.Text = Strings.stock_ready;
                _ = LoadPageAsync(0);
            };
            cm.Items.Add(miAll);
            cm.Items.Add(new Separator());

            // 2. Dynamic Categories
            BuildCategoryFilterMenu(cm, btn);
        }

        private async void BuildCategoryFilterMenu(ContextMenu cm, Button btn)
        {
            try
            {
                cm.MaxHeight = 420;
                System.Windows.Controls.ScrollViewer.SetVerticalScrollBarVisibility(cm, System.Windows.Controls.ScrollBarVisibility.Auto);
                var dt = await DatabaseService.QueryAsync("SELECT DISTINCT Category FROM Stock WHERE Quant > 0 AND Category IS NOT NULL AND Category <> '' ORDER BY Category");
                var categories = dt.Rows.Cast<DataRow>()
                    .Select(r => r["Category"]?.ToString() ?? "")
                    .Where(c => !string.IsNullOrEmpty(c));

                foreach (var category in categories)
                {
                    MenuItem miCategory = new MenuItem { Header = category };
                    string capturedCategory = category;
                    miCategory.Click += (s, ex) =>
                    {
                        _categoryFilter = capturedCategory;
                        _brandFilter = "";
                        _lowStockOnly = false;
                        lblStatusText.Text = string.Format(Strings.sale_category_filter, capturedCategory);
                        _ = LoadPageAsync(0);
                    };
                    cm.Items.Add(miCategory);
                }

                cm.PlacementTarget = btn;
                cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                cm.IsOpen = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_load_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnFilterSolde_Click(object sender, RoutedEventArgs e)
        {
            _soldeOnly = !_soldeOnly;
            UpdateSoldeFilterButtonVisual();
            lblStatusText.Text = _soldeOnly ? Strings.solde_filter_only : Strings.stock_ready;
            _ = LoadPageAsync(0);
        }

        private void UpdateSoldeFilterButtonVisual()
        {
            if (btnFilterSolde == null) return;
            btnFilterSolde.Background = _soldeOnly
                ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26))
                : new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
        }
        #endregion

        #region Product Selection
        private async void BtnAddFromCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is ProductItem selected)
            {
                if (await IsProductExpiredAsync(selected.ID_Article, selected.Designation)) return;
                AddProductToCart(selected);
            }
        }

        private void AddProductToCart(ProductItem selected)
        {
            var existing = _selectedProducts.FirstOrDefault(p => p.ID_Article == selected.ID_Article);
            if (existing != null)
            {
                existing.SelectedQuant++;
                UpdateUIState();
                return;
            }

            string priceType = cmbPriceType.SelectedValue?.ToString() ?? "PrixGros";
            decimal initialDiscount = (_isDiscountEnabled && selected.HasActiveSolde) ? selected.SoldePct : 0m;
            _selectedProducts.Add(new SelectedProductItem
            {
                ID_Article = selected.ID_Article,
                CodeBarres = selected.CodeBarres,
                Reference = selected.Reference,
                Designation = selected.Designation,
                Marque = selected.Marque,
                Category = selected.Category ?? "",
                Unit = selected.Unit,
                ImageData = selected.ImageData,
                PrixAchat = selected.PrixAchat,
                PrixGros = selected.PrixGros,
                PrixDetail = selected.PrixDetail,
                Prix3 = selected.Prix3,
                Prix4 = selected.Prix4,
                PriceType = priceType,
                MaxStock = selected.Quant,
                SelectedQuant = 1,
                DiscountFeaturesEnabled = _isDiscountEnabled,
                DiscountPercent = initialDiscount,
                OnCartPricingChanged = UpdateTotalLabelsOnly
            });
            selected.IsSelected = true;
            UpdateUIState();
        }

        private void DgvProducts_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Main interaction is now via the (+) button on cards
        }
        #endregion

        #region Cart Management
        private void UpdateTotalLabelsOnly()
        {
            decimal netTotal = _selectedProducts.Sum(p => p.Montant);
            decimal totalSavings = _selectedProducts.Sum(p => p.LineSavings);
            if (pnlTotalSavings != null && lblTotalSavings != null)
            {
                if (_isDiscountEnabled && totalSavings > 0.005m)
                {
                    pnlTotalSavings.Visibility = Visibility.Visible;
                    lblTotalSavings.Text = string.Format(Strings.solde_savings_fmt, totalSavings);
                }
                else
                {
                    pnlTotalSavings.Visibility = Visibility.Collapsed;
                    lblTotalSavings.Text = "";
                }
            }
            if (lblTotalAmount != null)
                lblTotalAmount.Text = $"{netTotal:N2} DA";
        }

        private void BtnQuickDiscountChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is SelectedProductItem item &&
                decimal.TryParse(btn.CommandParameter?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal pct))
            {
                item.DiscountPercent = pct;
            }
        }

        private void DiscountPct_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                if (!char.IsDigit(c) && c != '.' && c != ',')
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        private async void BtnPinSolde_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not SelectedProductItem item) return;
            try
            {
                decimal pct = Math.Round(Math.Clamp(item.DiscountPercent, 0m, 100m), 2);
                await SalesService.SetProductSoldeAsync(item.ID_Article, pct, null);

                var catCard = _allProducts.FirstOrDefault(p => p.ID_Article == item.ID_Article);
                if (catCard != null)
                {
                    catCard.SoldePct = pct;
                    catCard.SoldeEnd = null;
                    catCard.OnPropertyChanged(nameof(ProductItem.SoldePct));
                    catCard.OnPropertyChanged(nameof(ProductItem.SoldeEnd));
                    catCard.OnPropertyChanged(nameof(ProductItem.HasActiveSolde));
                    catCard.OnPropertyChanged(nameof(ProductItem.SoldeBadgeText));
                    catCard.OnPropertyChanged(nameof(ProductItem.CurrentPrice));
                    catCard.OnPropertyChanged(nameof(ProductItem.ShowCatalogStrikethrough));
                }
                if (_indexById.TryGetValue(item.ID_Article, out var idxP))
                {
                    idxP.SoldePct = pct;
                    idxP.SoldeEnd = null;
                }

                lblStatusText.Text = string.Format(Strings.solde_pinned_success_fmt, pct);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_save_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateUIState()
        {
            itemsCart.ItemsSource = null;
            itemsCart.ItemsSource = _selectedProducts;
            lblSelectedCount.Text = string.Format(Strings.wholesale_cart_count, _selectedProducts.Count);
            UpdateTotalLabelsOnly();
            btnSave.IsEnabled = true;

            // Update status bar counters
            UpdateStatusBarCounters();
        }

        private void UpdateStatusBarCounters()
        {
            int itemCount = _selectedProducts.Count;
            decimal pieceCount = _selectedProducts.Sum(p => p.SelectedQuant);

            lblItemCount.Text = string.Format(Strings.wholesale_item_count, itemCount);
            lblPieceCount.Text = string.Format(Strings.wholesale_piece_count, pieceCount);

            // Update status text
            if (itemCount == 0)
                lblStatusText.Text = Strings.stock_ready;
            else
                lblStatusText.Text = string.Format(Strings.sale_cart_item_count, itemCount);
        }

        private void BtnPlus_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is SelectedProductItem item)
            {
                if (item.SelectedQuant < item.MaxStock)
                {
                    item.SelectedQuant += item.Step;

                    if (item.SelectedQuant > item.MaxStock)
                        item.SelectedQuant = item.MaxStock;

                    item.SelectedQuant = Math.Round(item.SelectedQuant, 3);
                    UpdateUIState();
                }
                else
                {
                    MessageBox.Show(Strings.wholesale_stock_max, Strings.wholesale_title_stock, MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }

        private void BtnMinus_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is SelectedProductItem item)
            {
                if (item.SelectedQuant > item.Step)
                {
                    item.SelectedQuant -= item.Step;
                    item.SelectedQuant = Math.Round(item.SelectedQuant, 3);
                    UpdateUIState();
                }
                else if (item.IsPieceUnit && item.SelectedQuant > 1)
                {
                    item.SelectedQuant--;
                    UpdateUIState();
                }
            }
        }

        private void BtnDeleteItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SelectedProductItem item)
            {
                _selectedProducts.Remove(item);

                var product = _allProducts.FirstOrDefault(p => p.ID_Article == item.ID_Article);
                if (product != null)
                    product.IsSelected = false;

                itemsProducts.Items.Refresh();
                UpdateUIState();
            }
        }

        private void TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb) tb.SelectAll();
        }

        private void TextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (sender is TextBox tb)
                {
                    var binding = tb.GetBindingExpression(TextBox.TextProperty);
                    binding?.UpdateSource();
                    Keyboard.ClearFocus();
                    UpdateUIState();
                }
            }
        }

        private void TextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is TextBox tb)
            {
                var item = tb.Tag as SelectedProductItem;
                bool allowDecimal = item == null || UnitHelper.AllowDecimals(item.Unit);

                bool isDot = (e.Text == "." || e.Text == ",");

                if (isDot)
                {
                    if (!allowDecimal)
                    {
                        e.Handled = true;
                        return;
                    }

                    // Convert comma to dot for consistency
                    if (e.Text == ",")
                    {
                        int caret = tb.CaretIndex;
                        tb.Text = tb.Text.Insert(caret, ".");
                        tb.CaretIndex = caret + 1;
                        e.Handled = true;
                        return;
                    }

                    // Don't allow more than one dot
                    if (tb.Text.Contains("."))
                    {
                        e.Handled = true;
                    }
                }
                else if (!char.IsDigit(e.Text, 0))
                {
                    e.Handled = true;
                }
            }
        }
        #endregion

        #region Silent Feedback Animation
        private async Task ShowSuccessFeedback()
        {
            successFeedbackBorder.Visibility = Visibility.Visible;
            successFeedbackBorder.Opacity = 0;
            successScaleTransform.ScaleX = 0.5;
            successScaleTransform.ScaleY = 0.5;

            // Animate opacity and scale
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

            // Keep visible for 1 second
            await Task.Delay(1000);

            // Fade out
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
        #endregion

        #region Actions
        private async void BtnCancelSale_Click(object sender, RoutedEventArgs e)
        {
            await CancelSaleAsync();
        }

        private async Task CancelSaleAsync()
        {
            if (_isSaving) return;

            if (_selectedProducts.Count > 0)
            {
                var result = MessageBox.Show(Strings.wholesale_confirm_cancel,
                    Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result == MessageBoxResult.No) return;
            }

            _selectedProducts.Clear();

            foreach (var p in _allProducts)
                p.IsSelected = false;

            itemsProducts.Items.Refresh();

            if (bdClientDebt != null) bdClientDebt.Visibility = Visibility.Collapsed;
            SetNewInvoiceNumber();
            UpdateUIState();
            lblStatusText.Text = Strings.stock_ready;
        }

        private void ChkPrintTicket_Checked(object sender, RoutedEventArgs e)
        {
            if (cbPrinters != null) cbPrinters.IsEnabled = true;
        }

        private void ChkPrintTicket_Unchecked(object sender, RoutedEventArgs e)
        {
            if (cbPrinters != null) cbPrinters.IsEnabled = false;
        }

        private void LoadPrinters()
        {
            try
            {
                cbPrinters.Items.Clear();
                foreach (string printer in PrinterSettings.InstalledPrinters)
                {
                    cbPrinters.Items.Add(printer);
                }

                // Select default printer if available
                PrinterSettings settings = new PrinterSettings();
                if (cbPrinters.Items.Contains(settings.PrinterName))
                {
                    cbPrinters.SelectedItem = settings.PrinterName;
                }
                else if (cbPrinters.Items.Count > 0)
                {
                    cbPrinters.SelectedIndex = 0;
                }
            }
            catch { }
        }

        private async Task PrintTicketAsync(List<WholesaleSaleItem> items, string transactionId, string selectedPrinter, Func<string>? ticketTitle = null, Func<string>? ticketRef = null)
        {
            try
            {
                var shop = await DatabaseService.GetShopInfoAsync();

                var printSettings = PrintSettingsManager.GetSettings();
                float pageWidth = printSettings.TicketWidth > 0
                    ? printSettings.TicketWidth * 72f / 25.4f
                    : GetThermalPageWidth(selectedPrinter ?? "");
                if (pageWidth < 0) pageWidth = 227f;
                float qrSize = printSettings.QrSize;
                string path = Path.Combine(Path.GetTempPath(), $"Ticket_{string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()))}.pdf");

                await Task.Run(() =>
                {
                    var doc = new ThermalTicketReport(items, shop,
                        ticketTitle ?? (() => Strings.sale_ticket_wholesale),
                        ticketRef ?? (() => Strings.rpt_ticket_facture + transactionId),
                        pageWidth: pageWidth, qrSize: qrSize);
                    doc.GeneratePdf(path);

                    if (!string.IsNullOrEmpty(selectedPrinter))
                    {
                        using (var pdfDoc = PdfiumViewer.PdfDocument.Load(path))
                        {
                            using (var printDoc = pdfDoc.CreatePrintDocument())
                            {
                                printDoc.PrinterSettings.PrinterName = selectedPrinter;

                                int targetWidth = (int)(pageWidth / 72f * 100);
                                PaperSize? bestSize = null;
                                int bestDiff = int.MaxValue;
                                foreach (PaperSize size in printDoc.PrinterSettings.PaperSizes)
                                {
                                    int diff = Math.Abs(size.Width - targetWidth);
                                    if (diff < bestDiff)
                                    {
                                        bestDiff = diff;
                                        bestSize = size;
                                    }
                                }

                                if (bestSize != null && bestDiff < 40)
                                {
                                    printDoc.DefaultPageSettings.PaperSize = bestSize;
                                }

                                printDoc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
                                printDoc.Print();
                            }
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_save_error, ex.Message), Strings.wholesale_title_print, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private List<WholesaleSaleItem> BuildTicketItems(string invoiceNo, decimal? paidAmount = null, decimal? remainingAmount = null)
        {
            string clientName = _isWholesale ? Strings.sale_wholesale_default_client : Strings.sale_retail_passenger;
            string clientNIF = "", clientICE = "", clientRC = "", clientNIS = "";
            if (_isWholesale && _selectedClient is CustomerItem c)
            {
                clientName = c.Nom_Client;
                clientNIF = c.NIF;
                clientICE = c.ICE;
                clientRC = c.RC;
                clientNIS = c.NIS;
            }

            return _selectedProducts.Select(p => new WholesaleSaleItem
            {
                InvoiceNo = invoiceNo,
                Designation = p.Designation,
                Reference = p.Reference,
                Marque = p.Marque,
                Category = p.Category ?? "",
                CodeBarres = p.CodeBarres ?? "",
                Client = clientName,
                NIF = clientNIF,
                ClientICE = clientICE,
                ClientRC = clientRC,
                ClientNIS = clientNIS,
                Qty = p.SelectedQuant,
                Price = p.CurrentPrice,
                OriginalPrice = p.CatalogUnitPrice,
                DiscountPercent = p.DiscountPercent,
                Unit = p.Unit,
                Date = DateTime.Now,
                MontantPaye = paidAmount ?? 0m,
                MontantRestant = remainingAmount ?? 0m
            }).ToList();
        }

        private async void PreviewTicket(string transactionId)
        {
            try
            {
                if (_selectedProducts.Count == 0)
                {
                    MessageBox.Show(Strings.wholesale_cart_empty, Strings.wholesale_title_print, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var shop = await DatabaseService.GetShopInfoAsync();
                string selectedPrinter = cbPrinters.SelectedItem?.ToString() ?? "";
                float pageWidth = GetThermalPageWidth(selectedPrinter);
                if (pageWidth < 0) pageWidth = 227f;
                string path = Path.Combine(Path.GetTempPath(), $"Ticket_{string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()))}.pdf");
                var items = BuildTicketItems(transactionId);

                await Task.Run(() =>
                {
                    var doc = new ThermalTicketReport(items, shop,
                        () => Strings.sale_wholesale_ticket_title,
                        () => string.Format(Strings.sale_invoice_ref, transactionId),
                        pageWidth: pageWidth);
                    doc.GeneratePdf(path);
                });

                decimal totalTicket = items.Sum(i => i.Qty * i.Price);
                decimal paidTicket = items.Count > 0 && items[0].MontantPaye > 0 ? items[0].MontantPaye : totalTicket;
                decimal remTicket = items.Count > 0 ? items[0].MontantRestant : 0m;
                var pdfViewer = new PdfViewerWindow(path, string.Format(Strings.sale_ticket_ref, transactionId), ticketPdfPath: path,
                    saleInvoiceContext: new PdfViewerWindow.SaleInvoiceContext
                    {
                        Items = items,
                        Shop = shop,
                        TitleFactory = () => Strings.sale_wholesale_ticket_title,
                        SubTitleFactory = () => string.Format(Strings.sale_invoice_ref, transactionId),
                        Paid = paidTicket,
                        Remaining = remTicket
                    });
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_save_error, ex.Message), Strings.wholesale_title_print, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private float GetThermalPageWidth(string printerName)
        {
            if (string.IsNullOrEmpty(printerName)) return -1f;

            string lower = printerName.ToLower();
            bool isThermal = lower.Contains("thermal") || lower.Contains("pos") ||
                             lower.Contains("xprinter") || lower.Contains("receipt") ||
                             lower.Contains("ticket") || lower.Contains("epson") ||
                             lower.Contains("star") || lower.Contains("bixolon");
            if (!isThermal) return -1f;

            var printer = new PrinterSettings { PrinterName = printerName };
            float minWidth = float.MaxValue;
            foreach (PaperSize size in printer.PaperSizes)
            {
                if (size.Width > 400) continue;
                if (size.Width < minWidth) minWidth = size.Width;
            }
            if (minWidth == float.MaxValue) return 227f;
            if (minWidth <= 130) return 125f;
            if (minWidth <= 180) return 165f;
            if (minWidth <= 220) return 216f;
            return 227f;
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            if (!LicenseService.CheckInvoiceLimit())
            {
                MessageBox.Show(string.Format(Strings.license_trial_invoice_limit, LicenseService.TRIAL_MAX_INVOICES),
                    Strings.license_trial_limit_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveSale();
        }

        private async void SaveSale()
        {
            if (_isSaving) return;

            if (_selectedProducts.Count == 0)
            {
                MessageBox.Show(Strings.sale_no_products, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var invalid = _selectedProducts.FirstOrDefault(p => p.SelectedQuant <= 0);
            if (invalid != null)
            {
                MessageBox.Show(string.Format(Strings.sale_invalid_qty, invalid.Reference), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int idClient = _selectedClient != null ? _selectedClient.ID_Client : 0;
            string nFacture = _currentInvoiceNumber;

            // 1. Expiry date check
            var hiddenCols = DatabaseService.LoadColumnVisibility();
            if (!hiddenCols.ContainsKey("ExpiryAlertsEnabled"))
            {
                foreach (var p in _selectedProducts)
                {
                    if (await IsProductExpiredAsync(p.ID_Article, p.Designation))
                    {
                        return;
                    }
                }
            }

            decimal netTotal = _selectedProducts.Sum(p => p.Montant);
            decimal oldDebt = 0m;
            decimal paidAmount = netTotal;
            string? paymentNote = null;

            // 2. Customer Checkout Modal (only when a named customer is selected; walk-in saves direct cash)
            if (_selectedClient != null && _selectedClient.ID_Client > 0)
            {
                oldDebt = _selectedClient.Remise;
                try
                {
                    var dtDebt = await DatabaseService.QueryAsync(
                        "SELECT COALESCE(Remise, 0) FROM Clients WHERE ID_Client = @id",
                        new[] { new FbParameter("@id", _selectedClient.ID_Client) });
                    if (dtDebt != null && dtDebt.Rows.Count > 0 && dtDebt.Rows[0][0] != DBNull.Value)
                        oldDebt = Convert.ToDecimal(dtDebt.Rows[0][0], CultureInfo.InvariantCulture);
                }
                catch { }

                var payDlg = new CheckoutPaymentDialog(_selectedClient.Nom_Client, nFacture, oldDebt, netTotal, netTotal)
                {
                    Owner = Window.GetWindow(this)
                };
                if (payDlg.ShowDialog() != true)
                    return;

                paidAmount = payDlg.PaidAmount;
                paymentNote = payDlg.PaymentNote;

                // Credit Ceiling check when this invoice adds unpaid debt
                decimal invoiceUnpaid = Math.Max(0m, netTotal - paidAmount);
                decimal projectedDebt = oldDebt + invoiceUnpaid;
                if (invoiceUnpaid > 0m)
                {
                    try
                    {
                        var policy = await SalesService.GetCreditPolicyAsync();
                        if (policy is { AlertEnabled: true } p && projectedDebt > p.CreditCeiling)
                        {
                            if (p.BlockPolicy == 0)
                            {
                                var ans = MessageBox.Show(string.Format(Strings.sale_confirm_credit_continue, projectedDebt, p.CreditCeiling),
                                    Strings.sale_alert_credit_exceeded_title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
                                if (ans != MessageBoxResult.Yes) return;
                            }
                            else if (p.BlockPolicy == 1)
                            {
                                MessageBox.Show(Strings.sale_admin_override_required,
                                    Strings.sale_alert_credit_exceeded_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                                bool auth = await VerifyAdminPasswordAsync();
                                if (!auth) return;
                            }
                        }
                    }
                    catch { }
                }
            }

            _isSaving = true;
            btnSave.IsEnabled = false;

            try
            {
                var saleLines = _selectedProducts.Select(p =>
                    new SaleLineInput(p.ID_Article, p.SelectedQuant, p.Unit ?? "", p.CurrentPrice, p.CatalogUnitPrice, p.DiscountPercent)).ToList();

                await SalesService.RecordSaleWithPaymentAsync(nFacture, idClient, UserSession.UserID, saleLines, 0m, paidAmount, paymentNote);

                lblStatusText.Text = string.Format(Strings.sale_recorded, nFacture);
                await ShowSuccessFeedback();

                if (chkPrintTicket.IsChecked == true)
                {
                    string selectedPrinter = cbPrinters.SelectedItem?.ToString() ?? "";
                    decimal ticketRemaining = idClient > 0 ? Math.Max(0m, oldDebt + netTotal - paidAmount) : 0m;
                    var items = BuildTicketItems(nFacture, paidAmount, ticketRemaining);
                    _ = PrintTicketAsync(items, nFacture, selectedPrinter,
                        () => Strings.sale_ticket_wholesale,
                        () => string.Format(Strings.sale_invoice_ref, nFacture));
                }

                var soldArticleIds = _selectedProducts.Select(p => p.ID_Article).ToList();
                _selectedProducts.Clear();
                _selectedClient = null;
                if (lblSelectedClient != null) lblSelectedClient.Text = Strings.pos_no_client;
                if (bdClientDebt != null) bdClientDebt.Visibility = Visibility.Collapsed;
                await UpdateSoldQuantitiesAsync(soldArticleIds);

                SetNewInvoiceNumber();
                UpdateUIState();
                lblStatusText.Text = Strings.stock_ready;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.wholesale_save_error, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isSaving = false;
                btnSave.IsEnabled = true;
            }
        }

        private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.T:
                        chkPrintTicket.IsChecked = !chkPrintTicket.IsChecked;
                        e.Handled = true;
                        return;
                    case Key.P:
                        cbPrinters.Focus();
                        cbPrinters.IsDropDownOpen = true;
                        e.Handled = true;
                        return;
                    case Key.F:
                        txtSearchProduct.Focus();
                        txtSearchProduct.SelectAll();
                        e.Handled = true;
                        return;
                }
            }

            switch (e.Key)
            {
                case Key.F2:
                    _ = CancelSaleAsync();
                    e.Handled = true;
                    break;

                case Key.F3:
                    {
                        PreviewTicket(_currentInvoiceNumber);
                        e.Handled = true;
                    }
                    break;

                case Key.F5:
                    SaveSale();
                    e.Handled = true;
                    break;

                case Key.F4:
                    BtnScannerMode_Click(btnScannerMode, new RoutedEventArgs());
                    e.Handled = true;
                    break;

                case Key.F6:
                    if (btnFilter.Visibility == Visibility.Visible)
                        BtnFilter_Click(btnFilter, new RoutedEventArgs());
                    e.Handled = true;
                    break;

                case Key.F8:
                    if (btnFilterCategory.Visibility == Visibility.Visible)
                        BtnFilterCategory_Click(btnFilterCategory, new RoutedEventArgs());
                    e.Handled = true;
                    break;

                case Key.F7:
                    _ = PickClientAsync();
                    e.Handled = true;
                    break;

                case Key.F9:
                    BtnRefresh_Click(btnRefresh, new RoutedEventArgs());
                    e.Handled = true;
                    break;
            }
        }

        // Legacy methods for compatibility
        private void BtnAddSale_Click(object sender, RoutedEventArgs e) { }
        private void BtnDelete_Click(object sender, RoutedEventArgs e) { }
        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) { await LoadProductsAsync(); }
        private void DgvWholesale_SelectionChanged(object sender, SelectionChangedEventArgs e) { }
        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { }
        #endregion

        private void UpdateLoadingState()
        {
            if (pnlLoading != null)
                pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (pnlLoadMore != null)
                pnlLoadMore.Visibility = _isLoadingMore ? Visibility.Visible : Visibility.Collapsed;
        }
    
        private async void BtnSendInvoice_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_selectedProducts.Count == 0)
                {
                    MessageBox.Show(Strings.wholesale_cart_empty, Strings.wholesale_title_print, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var shop = await DatabaseService.GetShopInfoAsync();
                string clientName = _isWholesale ? Strings.sale_wholesale_default_client : Strings.sale_retail_passenger;
                string clientPhone = "";
                string clientEmail = "";
                int clientId = 0;

                if (_selectedClient is CustomerItem c && c.ID_Client > 0)
                {
                    clientName = c.Nom_Client;
                    clientPhone = c.Phone;
                    clientEmail = c.Email;
                    clientId = c.ID_Client;
                }

                string transactionId = _currentInvoiceNumber;
                string path = Path.Combine(Path.GetTempPath(), $"Facture_{string.Join("_", transactionId.Split(Path.GetInvalidFileNameChars()))}.pdf");

                var items = BuildTicketItems(transactionId);

                await Task.Run(() =>
                {
                    var doc = new WholesaleSummaryReport(items, shop,
                        () => Strings.sale_wholesale_ticket_title,
                        () => string.Format(Strings.sale_invoice_ref, transactionId),
                        isInvoiceMode: true);
                    doc.GeneratePdf(path);
                });

                decimal total = items.Sum(p => p.Qty * p.Price);
                decimal paid = total;
                decimal remaining = 0m;
                decimal ancienCredit = 0m;
                decimal creditApres = 0m;

                var fin = await DatabaseService.GetInvoiceFinancialsAsync(transactionId, clientId, clientName);
                if (fin != null && fin.Total > 0)
                {
                    total = fin.Total;
                    paid = fin.Paid;
                    remaining = fin.Remaining;
                    ancienCredit = fin.AncienCredit;
                    creditApres = fin.CreditApres;
                }

                var dlg = new SendInvoiceDialog(
                    transactionId,
                    path,
                    clientId: clientId,
                    customerName: clientName,
                    phone: clientPhone,
                    email: clientEmail,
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
        private async Task UpdateSelectedClientDebtAlertAsync()
        {
            if (_selectedClient != null && _selectedClient.ID_Client > 0 && _selectedClient.Remise > 0)
            {
                if (lblClientDebt != null) lblClientDebt.Text = $"{_selectedClient.Remise:N0} DA";
                if (bdClientDebt != null) bdClientDebt.Visibility = Visibility.Visible;

                try
                {
                    DataTable appDt = await DatabaseService.QueryAsync("SELECT FIRST 1 CreditCeiling, CustomerCreditAlert FROM AppSettings");
                    if (appDt.Rows.Count > 0)
                    {
                        decimal ceiling = appDt.Columns.Contains("CreditCeiling") && appDt.Rows[0]["CreditCeiling"] != DBNull.Value ? Convert.ToDecimal(appDt.Rows[0]["CreditCeiling"]) : 0m;
                        bool alert = appDt.Columns.Contains("CustomerCreditAlert") && appDt.Rows[0]["CustomerCreditAlert"] != DBNull.Value && Convert.ToBoolean(appDt.Rows[0]["CustomerCreditAlert"]);
                        if (alert && _selectedClient.Remise > ceiling)
                        {
                            System.Media.SystemSounds.Exclamation.Play();
                            new NotificationPopup(Strings.sale_alert_credit_exceeded_title,
                                string.Format(Strings.sale_alert_credit_exceeded_msg, _selectedClient.Nom_Client, ceiling, _selectedClient.Remise)).Show();
                        }
                    }
                }
                catch { }
            }
            else
            {
                if (bdClientDebt != null) bdClientDebt.Visibility = Visibility.Collapsed;
            }
        }

        private async Task<bool> IsProductExpiredAsync(int productId, string designation)
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();
                if (hidden.ContainsKey("ExpiryAlertsEnabled")) return false; // Alerts disabled

                DateTime? expDate = await SalesService.GetProductExpiryDateAsync(productId);
                if (expDate.HasValue && expDate.Value.Date < DateTime.Today)
                {
                    MessageBox.Show(string.Format(Strings.sale_product_expired_warning, $"{designation} ({expDate.Value:dd/MM/yyyy})"),
                        Strings.error_warning, MessageBoxButton.OK, MessageBoxImage.Stop);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private async Task<bool> VerifyAdminPasswordAsync()
        {
            var dialog = new AdminPasswordDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                DataTable dt = await DatabaseService.QueryAsync("SELECT PasswordHash FROM Users WHERE IsMainAdmin = 1");
                if (dt.Rows.Count == 0)
                {
                    dt = await DatabaseService.QueryAsync("SELECT PasswordHash FROM Users WHERE UserRole = 'Admin'");
                }
                if (dt.Rows.Count > 0)
                {
                    string storedHash = dt.Rows[0]["PasswordHash"].ToString() ?? "";
                    if (PasswordHasher.Verify(dialog.Password, storedHash)) return true;
                }
                MessageBox.Show(Strings.settings_incorrect_password, Strings.settings_security, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return false;
        }
    }
}
