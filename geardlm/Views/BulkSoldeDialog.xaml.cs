using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class BulkSoldeDialog : Window
    {
        private readonly ObservableCollection<PickedProductChipUI> _pickedChips = new();
        private readonly int[] _filteredIds;
        private List<int> _expiringIds = new();

        private readonly string? _initialCategoryFilter;
        private readonly string? _initialBrandFilter;
        private readonly int _defaultExpiryAlertDays;

        private readonly bool _showCategory;
        private readonly bool _showBrand;
        private readonly bool _showReference;
        private readonly bool _showExpiry;
        private readonly SoldePriceColumnPreference _pricePref;

        private CancellationTokenSource? _previewCts;
        private CancellationTokenSource? _pickSearchCts;
        private CancellationTokenSource? _expiringCts;
        private CancellationTokenSource? _activeSearchCts;
        private CancellationTokenSource? _toastCts;

        private int _lastPreviewCount = 0;
        private bool _isInitializing = true;

        public bool HasChanges { get; private set; }
        public string ResultMessage { get; private set; } = "";

        private sealed class PickedProductChipUI
        {
            public int IdArticle { get; init; }
            public string Designation { get; init; } = "";
            public decimal CurrentPct { get; init; }
            public DateTime? CurrentEnd { get; init; }
            public string DisplayText => CurrentPct > 0m
                ? $"{Designation} (-{CurrentPct:0.##}%)"
                : Designation;
        }

        private sealed class PickSearchResultUI
        {
            public ActiveSoldeItem Item { get; init; } = null!;
            public bool ShowReference { get; init; }
            public bool ShowBrand { get; init; }
            public string Designation => Item.Designation;
            public string SubLabel
            {
                get
                {
                    string code = ShowReference
                        ? (!string.IsNullOrEmpty(Item.Reference) ? Item.Reference : Item.CodeBarres)
                        : (!string.IsNullOrEmpty(Item.CodeBarres) ? Item.CodeBarres : Item.Reference);
                    if (ShowBrand && !string.IsNullOrEmpty(Item.Marque))
                        return string.IsNullOrEmpty(code) ? Item.Marque : $"{code} · {Item.Marque}";
                    return code;
                }
            }
            public string PriceDisplay => $"{Item.SalePrice:N2} DA";
            public bool HasSolde => Item.SoldePct > 0m;
            public Visibility HasSoldeVis => HasSolde ? Visibility.Visible : Visibility.Collapsed;
            public string SoldeTag => $"-{Item.SoldePct:0.##}%";
        }

        private sealed class ActiveSoldeRowUI : INotifyPropertyChanged
        {
            private decimal _origPct;
            private DateTime? _origEndDate;
            private string _editPctText = "";
            private DateTime? _editEndDate;

            public event PropertyChangedEventHandler? PropertyChanged;

            public ActiveSoldeItem Item { get; init; } = null!;
            public bool ShowReference { get; init; }
            public bool ShowBrand { get; init; }

            public int IdArticle => Item.IdArticle;
            public string Designation => Item.Designation;
            public string SubLabel
            {
                get
                {
                    string code = ShowReference
                        ? (!string.IsNullOrEmpty(Item.Reference) ? Item.Reference : Item.CodeBarres)
                        : (!string.IsNullOrEmpty(Item.CodeBarres) ? Item.CodeBarres : Item.Reference);
                    if (ShowBrand && !string.IsNullOrEmpty(Item.Marque))
                        return string.IsNullOrEmpty(code) ? Item.Marque : $"{code} · {Item.Marque}";
                    return code;
                }
            }
            public string SalePriceDisplay => $"{Item.SalePrice:N2}";

            public string EditPctText
            {
                get => _editPctText;
                set
                {
                    if (_editPctText == value) return;
                    _editPctText = value;
                    Notify(nameof(EditPctText));
                    Notify(nameof(NetPriceDisplay));
                    Notify(nameof(IsDirty));
                    Notify(nameof(SaveIconBrush));
                }
            }

            public DateTime? EditEndDate
            {
                get => _editEndDate;
                set
                {
                    DateTime? norm = value?.Date;
                    if (_editEndDate == norm) return;
                    _editEndDate = norm;
                    Notify(nameof(EditEndDate));
                    Notify(nameof(IsDirty));
                    Notify(nameof(SaveIconBrush));
                }
            }

            public bool TryGetValidPct(out decimal pct)
            {
                string raw = (_editPctText ?? "").Trim().Replace(',', '.');
                return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out pct)
                    && pct > 0m && pct <= 100m;
            }

            public string NetPriceDisplay
            {
                get
                {
                    decimal pct = TryGetValidPct(out decimal p) ? p : Item.SoldePct;
                    decimal net = SalesService.ComputeDiscountedUnitPrice(Item.SalePrice, pct);
                    return $"{net:N2}";
                }
            }

            public bool IsDirty =>
                (TryGetValidPct(out decimal pct) && Math.Round(pct, 2) != Math.Round(_origPct, 2)) ||
                _editEndDate != _origEndDate;

            public Brush SaveIconBrush => IsDirty
                ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A))
                : new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));

            public void InitBaseline()
            {
                _origPct = Item.SoldePct;
                _origEndDate = Item.SoldeEnd?.Date;
                _editPctText = Item.SoldePct.ToString("0.##", CultureInfo.InvariantCulture);
                _editEndDate = _origEndDate;
            }

            public void CommitSaved(decimal savedPct, DateTime? savedEnd)
            {
                _origPct = Math.Round(savedPct, 2);
                _origEndDate = savedEnd?.Date;
                _editPctText = _origPct.ToString("0.##", CultureInfo.InvariantCulture);
                _editEndDate = _origEndDate;
                Notify(nameof(EditPctText));
                Notify(nameof(EditEndDate));
                Notify(nameof(NetPriceDisplay));
                Notify(nameof(IsDirty));
                Notify(nameof(SaveIconBrush));
            }

            private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public BulkSoldeDialog(
            int[]? selectedArticleIds = null,
            string? selectedLabel = null,
            decimal currentSoldePct = 0m,
            DateTime? currentSoldeEnd = null,
            int[]? filteredArticleIds = null,
            string? activeCategoryFilter = null,
            string? activeBrandFilter = null,
            int defaultExpiryAlertDays = 20)
        {
            var initialSelectedIds = selectedArticleIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
            _filteredIds = filteredArticleIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
            _initialCategoryFilter = string.IsNullOrWhiteSpace(activeCategoryFilter) ? null : activeCategoryFilter.Trim();
            _initialBrandFilter = string.IsNullOrWhiteSpace(activeBrandFilter) ? null : activeBrandFilter.Trim();
            _defaultExpiryAlertDays = defaultExpiryAlertDays > 0 ? defaultExpiryAlertDays : 20;

            var hidden = DatabaseService.LoadColumnVisibility();
            _showCategory = !hidden.ContainsKey("Stock_Category");
            _showBrand = !hidden.ContainsKey("Stock_Marque");
            _showReference = !hidden.ContainsKey("Stock_Reference");
            _showExpiry = !hidden.ContainsKey("ExpiryAlertsEnabled") && !hidden.ContainsKey("Stock_Expiry");
            _pricePref = SalesService.ResolvePricePreference(hidden);

            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            icPickedChips.ItemsSource = _pickedChips;

            txtExpiryDays.Text = _defaultExpiryAlertDays.ToString(CultureInfo.InvariantCulture);
            dpEndDate.DisplayDateStart = DateTime.Today;
            if (currentSoldeEnd.HasValue)
            {
                if (currentSoldeEnd.Value.Date < DateTime.Today)
                    dpEndDate.DisplayDateStart = currentSoldeEnd.Value.Date;
                dpEndDate.SelectedDate = currentSoldeEnd.Value.Date;
            }

            foreach (int id in initialSelectedIds)
            {
                _pickedChips.Add(new PickedProductChipUI
                {
                    IdArticle = id,
                    Designation = initialSelectedIds.Length == 1 && !string.IsNullOrWhiteSpace(selectedLabel)
                        ? selectedLabel
                        : $"#{id}",
                    CurrentPct = initialSelectedIds.Length == 1 ? currentSoldePct : 0m,
                    CurrentEnd = initialSelectedIds.Length == 1 ? currentSoldeEnd : null
                });
            }

            ApplyVisibilityLayout();
            ConfigureInitialScope(initialSelectedIds, selectedLabel, currentSoldePct);
            UpdateScopePanelsVisibility();
            UpdatePickedChipsUi();
            UpdatePctChipHighlight();
            UpdateDurationChipHighlight();
            UpdateExpiryDayChipHighlight();
            UpdateTabVisuals(showActiveTab: false);

            _isInitializing = false;
            Loaded += async (_, _) => await InitializeAsync();
        }

        private void ApplyVisibilityLayout()
        {
            rbCategory.Visibility = _showCategory ? Visibility.Visible : Visibility.Collapsed;
            pnlCategoryPicker.Visibility = _showCategory ? Visibility.Visible : Visibility.Collapsed;

            rbBrand.Visibility = _showBrand ? Visibility.Visible : Visibility.Collapsed;
            pnlBrandPicker.Visibility = _showBrand ? Visibility.Visible : Visibility.Collapsed;

            rbExpiringSoon.Visibility = _showExpiry ? Visibility.Visible : Visibility.Collapsed;
            if (_showExpiry)
                rbExpiringSoon.Content = string.Format(Strings.solde_scope_expiring_fmt, 0);

            if (!_showCategory && !_showBrand)
            {
                pnlLookupSelectors.Visibility = Visibility.Collapsed;
            }
            else if (_showCategory && !_showBrand)
            {
                Grid.SetColumn(pnlCategoryPicker, 0);
                Grid.SetColumnSpan(pnlCategoryPicker, 3);
            }
            else if (!_showCategory && _showBrand)
            {
                Grid.SetColumn(pnlBrandPicker, 0);
                Grid.SetColumnSpan(pnlBrandPicker, 3);
            }
        }

        private void ConfigureInitialScope(int[] initialSelectedIds, string? selectedLabel, decimal currentSoldePct)
        {
            if (_filteredIds.Length > 0)
            {
                rbFiltered.Content = string.Format(Strings.solde_scope_filtered_fmt, _filteredIds.Length);
                rbFiltered.Visibility = Visibility.Visible;
            }

            if (initialSelectedIds.Length > 0)
            {
                rbSelected.IsChecked = true;
                if (currentSoldePct > 0m)
                    txtSoldePct.Text = currentSoldePct.ToString("0.##", CultureInfo.InvariantCulture);
                lblSubtitle.Text = initialSelectedIds.Length == 1 && !string.IsNullOrWhiteSpace(selectedLabel)
                    ? selectedLabel
                    : string.Format(Strings.solde_scope_selected_count_fmt, initialSelectedIds.Length);
            }
            else if (_filteredIds.Length > 0)
            {
                rbFiltered.IsChecked = true;
            }
            else if (_showBrand && _initialBrandFilter != null && (!_showCategory || _initialCategoryFilter == null))
            {
                rbBrand.IsChecked = true;
            }
            else if (_showCategory)
            {
                rbCategory.IsChecked = true;
            }
            else if (_showBrand)
            {
                rbBrand.IsChecked = true;
            }
            else if (_showExpiry)
            {
                rbExpiringSoon.IsChecked = true;
            }
            else
            {
                rbSelected.IsChecked = true;
            }
        }

        private void UpdateScopePanelsVisibility()
        {
            if (pnlSelectedPicker != null)
                pnlSelectedPicker.Visibility = rbSelected?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (pnlExpiringOptions != null)
                pnlExpiringOptions.Visibility = (_showExpiry && rbExpiringSoon?.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
            UpdateLookupEnablement();
        }

        private void UpdatePickedChipsUi()
        {
            rbSelected.Content = string.Format(Strings.solde_scope_selected_count_fmt, _pickedChips.Count);
            lblNoProductsPicked.Visibility = _pickedChips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task InitializeAsync()
        {
            await LoadLookupsAsync();
            await HydrateInitialSelectedChipsAsync();
            if (_showExpiry)
                await RefreshExpiringIdsAsync();
            UpdateScopePanelsVisibility();
            await RefreshPreviewAsync();
            await LoadActiveCountBadgeAsync();
        }

        private async Task HydrateInitialSelectedChipsAsync()
        {
            if (_pickedChips.Count == 0) return;
            try
            {
                var ids = _pickedChips.Select(c => c.IdArticle).ToList();
                var full = await SalesService.GetProductsByIdsForSoldeAsync(ids, _pricePref);
                var byId = full.ToDictionary(x => x.IdArticle);
                _pickedChips.Clear();
                foreach (int id in ids)
                {
                    if (byId.TryGetValue(id, out var item))
                    {
                        _pickedChips.Add(new PickedProductChipUI
                        {
                            IdArticle = item.IdArticle,
                            Designation = item.Designation,
                            CurrentPct = item.SoldePct,
                            CurrentEnd = item.SoldeEnd
                        });
                    }
                }
                UpdatePickedChipsUi();
            }
            catch { }
        }

        private async Task LoadLookupsAsync()
        {
            try
            {
                if (_showCategory)
                {
                    DataTable dtCat = await DatabaseService.QueryAsync(
                        "SELECT DISTINCT Category FROM Stock WHERE Category IS NOT NULL AND Category <> '' ORDER BY Category");
                    var cats = dtCat.Rows.Cast<DataRow>()
                        .Select(r => r["Category"]?.ToString()?.Trim() ?? "")
                        .Where(s => s.Length > 0)
                        .ToList();
                    cmbCategory.ItemsSource = cats;
                    if (_initialCategoryFilter != null && cats.Contains(_initialCategoryFilter))
                        cmbCategory.SelectedItem = _initialCategoryFilter;
                    else if (cats.Count > 0)
                        cmbCategory.SelectedIndex = 0;
                }

                if (_showBrand)
                {
                    DataTable dtBrand = await DatabaseService.QueryAsync(
                        "SELECT DISTINCT Marque FROM Stock WHERE Marque IS NOT NULL AND Marque <> '' ORDER BY Marque");
                    var brands = dtBrand.Rows.Cast<DataRow>()
                        .Select(r => r["Marque"]?.ToString()?.Trim() ?? "")
                        .Where(s => s.Length > 0)
                        .ToList();
                    cmbBrand.ItemsSource = brands;
                    if (_initialBrandFilter != null && brands.Contains(_initialBrandFilter))
                        cmbBrand.SelectedItem = _initialBrandFilter;
                    else if (brands.Count > 0)
                        cmbBrand.SelectedIndex = 0;
                }
            }
            catch { }
        }

        private void UpdateLookupEnablement()
        {
            if (cmbCategory != null) cmbCategory.IsEnabled = _showCategory && rbCategory?.IsChecked == true;
            if (cmbBrand != null) cmbBrand.IsEnabled = _showBrand && rbBrand?.IsChecked == true;
        }

        private void ScopeChanged(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateScopePanelsVisibility();
            HideValidation();
            QueuePreviewRefresh();
        }

        private void LookupSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            QueuePreviewRefresh();
        }

        private void CategoryPicker_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_showCategory && rbCategory.IsChecked != true)
            {
                rbCategory.IsChecked = true;
                UpdateScopePanelsVisibility();
            }
        }

        private void BrandPicker_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_showBrand && rbBrand.IsChecked != true)
            {
                rbBrand.IsChecked = true;
                UpdateScopePanelsVisibility();
            }
        }

        // ---- Product Picker in Tab 1 ----

        private void TxtPickSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = txtPickSearch.Text ?? "";
            lblPickHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnClearPickSearch.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            _pickSearchCts?.Cancel();
            _pickSearchCts?.Dispose();
            if (string.IsNullOrWhiteSpace(q))
            {
                brdPickResults.Visibility = Visibility.Collapsed;
                lstPickResults.ItemsSource = null;
                return;
            }
            var cts = _pickSearchCts = new CancellationTokenSource();
            _ = DebouncedPickSearchAsync(q, cts.Token);
        }

        private async Task DebouncedPickSearchAsync(string query, CancellationToken ct)
        {
            try
            {
                await Task.Delay(140, ct);
                if (ct.IsCancellationRequested) return;
                await RunPickSearchAsync(query, autoAddSingleExact: false, ct);
            }
            catch (TaskCanceledException) { }
        }

        private async void TxtPickSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            string q = txtPickSearch.Text?.Trim() ?? "";
            if (!string.IsNullOrEmpty(q))
                await RunPickSearchAsync(q, autoAddSingleExact: true);
        }

        private async Task RunPickSearchAsync(string query, bool autoAddSingleExact, CancellationToken ct = default)
        {
            try
            {
                var found = await SalesService.SearchProductsForSoldeAsync(query, _pricePref, limit: 15);
                if (ct.IsCancellationRequested) return;

                if (autoAddSingleExact && found.Count > 0)
                {
                    var exact = found.FirstOrDefault(x =>
                        string.Equals(x.CodeBarres, query, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(x.Reference, query, StringComparison.OrdinalIgnoreCase));
                    if (exact != null || found.Count == 1)
                    {
                        AddPickedItem(exact ?? found[0]);
                        txtPickSearch.Text = "";
                        brdPickResults.Visibility = Visibility.Collapsed;
                        return;
                    }
                }

                var ui = found.Select(x => new PickSearchResultUI
                {
                    Item = x,
                    ShowReference = _showReference,
                    ShowBrand = _showBrand
                }).ToList();
                lstPickResults.ItemsSource = ui;
                brdPickResults.Visibility = ui.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private void BtnClearPickSearch_Click(object sender, RoutedEventArgs e)
        {
            txtPickSearch.Text = "";
            brdPickResults.Visibility = Visibility.Collapsed;
            txtPickSearch.Focus();
        }

        private void BtnAddPickResult_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not PickSearchResultUI res) return;
            AddPickedItem(res.Item);
            txtPickSearch.Text = "";
            brdPickResults.Visibility = Visibility.Collapsed;
            txtPickSearch.Focus();
        }

        private void AddPickedItem(ActiveSoldeItem item)
        {
            if (_pickedChips.Any(c => c.IdArticle == item.IdArticle))
                return;

            bool wasEmpty = _pickedChips.Count == 0;
            _pickedChips.Add(new PickedProductChipUI
            {
                IdArticle = item.IdArticle,
                Designation = item.Designation,
                CurrentPct = item.SoldePct,
                CurrentEnd = item.SoldeEnd
            });

            if (wasEmpty && item.SoldePct > 0m)
            {
                txtSoldePct.Text = item.SoldePct.ToString("0.##", CultureInfo.InvariantCulture);
                if (item.SoldeEnd.HasValue)
                {
                    if (item.SoldeEnd.Value < DateTime.Today)
                        dpEndDate.DisplayDateStart = item.SoldeEnd.Value;
                    dpEndDate.SelectedDate = item.SoldeEnd.Value;
                }
            }

            UpdatePickedChipsUi();
            HideValidation();
            QueuePreviewRefresh();
        }

        private void BtnRemovePickedChip_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not int id) return;
            var match = _pickedChips.FirstOrDefault(c => c.IdArticle == id);
            if (match != null)
            {
                _pickedChips.Remove(match);
                UpdatePickedChipsUi();
                QueuePreviewRefresh();
            }
        }

        // ---- Expiring Soon Options ----

        private void IntOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                if (!char.IsDigit(c))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        private void TxtExpiryDays_GotFocus(object sender, RoutedEventArgs e)
        {
            txtExpiryDays?.Dispatcher.BeginInvoke(new Action(() => txtExpiryDays.SelectAll()));
        }

        private void TxtExpiryDays_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing || !_showExpiry) return;
            UpdateExpiryDayChipHighlight();
            QueueExpiringRefresh();
        }

        private void ExpiryDayChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string d)
                txtExpiryDays.Text = d;
        }

        private void ChkIncludeExpired_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing || !_showExpiry) return;
            QueueExpiringRefresh();
        }

        private void UpdateExpiryDayChipHighlight()
        {
            if (pnlExpiryDayChips == null || txtExpiryDays == null) return;
            bool valid = int.TryParse(txtExpiryDays.Text?.Trim(), out int days);
            foreach (var btn in pnlExpiryDayChips.Children.OfType<Button>())
            {
                bool match = valid && int.TryParse(btn.Tag?.ToString(), out int chipDays) && chipDays == days;
                btn.Background = match ? new SolidColorBrush(Color.FromRgb(0xFE, 0xF3, 0xC7)) : new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
                btn.Foreground = match ? new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09)) : new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
                btn.BorderBrush = match ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)) : new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
            }
        }

        private void QueueExpiringRefresh()
        {
            _expiringCts?.Cancel();
            _expiringCts?.Dispose();
            var cts = _expiringCts = new CancellationTokenSource();
            _ = DebouncedExpiringRefreshAsync(cts.Token);
        }

        private async Task DebouncedExpiringRefreshAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(120, ct);
                if (!ct.IsCancellationRequested)
                {
                    await RefreshExpiringIdsAsync(ct);
                    if (rbExpiringSoon?.IsChecked == true)
                        await RefreshPreviewAsync(ct);
                }
            }
            catch (TaskCanceledException) { }
        }

        private async Task RefreshExpiringIdsAsync(CancellationToken ct = default)
        {
            if (!_showExpiry) return;
            try
            {
                int days = int.TryParse(txtExpiryDays.Text?.Trim(), out int parsed) && parsed >= 0 ? parsed : _defaultExpiryAlertDays;
                bool includeExpired = chkIncludeExpired?.IsChecked == true;
                var ids = await SalesService.GetExpiringArticleIdsAsync(days, includeExpired);
                if (ct.IsCancellationRequested) return;
                _expiringIds = ids;
                rbExpiringSoon.Content = string.Format(Strings.solde_scope_expiring_fmt, _expiringIds.Count);
            }
            catch { }
        }

        // ---- Discount Percentage & Schedule ----

        private void QuickChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string pct)
            {
                txtSoldePct.Text = pct;
                HideValidation();
            }
        }

        private void BtnPctMinus_Click(object sender, RoutedEventArgs e) => AdjustPct(-5m);
        private void BtnPctPlus_Click(object sender, RoutedEventArgs e) => AdjustPct(5m);

        private void AdjustPct(decimal delta)
        {
            decimal current = TryParsePct(out decimal parsed) ? parsed : 0m;
            decimal next = Math.Clamp(current + delta, 0m, 100m);
            txtSoldePct.Text = next.ToString("0.##", CultureInfo.InvariantCulture);
            HideValidation();
        }

        private void TxtSoldePct_GotFocus(object sender, RoutedEventArgs e)
        {
            txtSoldePct?.Dispatcher.BeginInvoke(new Action(() => txtSoldePct.SelectAll()));
        }

        private void TxtSoldePct_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdatePctChipHighlight();
            HideValidation();
            QueuePreviewRefresh();
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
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

        private void DurationChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int days))
                return;

            dpEndDate.DisplayDateStart = DateTime.Today;
            dpEndDate.SelectedDate = days <= 0 ? null : DateTime.Today.AddDays(days);
            UpdateDurationChipHighlight();
        }

        private void DpEndDate_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateDurationChipHighlight();
        }

        private void BtnClearDate_Click(object sender, RoutedEventArgs e)
        {
            dpEndDate.SelectedDate = null;
            UpdateDurationChipHighlight();
        }

        private void UpdatePctChipHighlight()
        {
            if (pnlPctChips == null) return;
            bool valid = TryParsePct(out decimal pct);
            foreach (var btn in pnlPctChips.Children.OfType<Button>())
            {
                bool match = valid && decimal.TryParse(btn.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal chipVal) && chipVal == pct;
                btn.Background = match ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)) : new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                btn.Foreground = match ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
                btn.BorderBrush = match ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)) : new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
            }
        }

        private void UpdateDurationChipHighlight()
        {
            if (pnlDurationChips == null || dpEndDate == null) return;
            int? selectedDays = dpEndDate.SelectedDate.HasValue
                ? (int)(dpEndDate.SelectedDate.Value.Date - DateTime.Today).TotalDays
                : 0;

            foreach (var btn in pnlDurationChips.Children.OfType<Button>())
            {
                bool match = int.TryParse(btn.Tag?.ToString(), out int chipDays) && selectedDays == chipDays;
                btn.Background = match ? new SolidColorBrush(Color.FromRgb(0xFE, 0xE2, 0xE2)) : new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
                btn.Foreground = match ? new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)) : new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
                btn.BorderBrush = match ? new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)) : new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
            }
        }

        private void QueuePreviewRefresh()
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            var cts = _previewCts = new CancellationTokenSource();
            _ = DebouncedPreviewAsync(cts.Token);
        }

        private async Task DebouncedPreviewAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(90, ct);
                if (!ct.IsCancellationRequested)
                    await RefreshPreviewAsync(ct);
            }
            catch (TaskCanceledException) { }
        }

        private async Task RefreshPreviewAsync(CancellationToken ct = default)
        {
            try
            {
                var (scope, filterVal, ids) = ResolveTarget();
                decimal pct = TryParsePct(out decimal p) && p >= 0m && p <= 100m ? p : 0m;
                var preview = await SalesService.GetSoldeImpactPreviewAsync(scope, filterVal, ids, pct, _pricePref);
                if (ct.IsCancellationRequested) return;

                _lastPreviewCount = preview.TotalCount;

                if (preview.TotalCount <= 0)
                {
                    lblPreviewCount.Text = Strings.solde_preview_empty;
                    lblPreviewSample.Visibility = Visibility.Collapsed;
                    pnlBelowCostWarn.Visibility = Visibility.Collapsed;
                    return;
                }

                lblPreviewCount.Text = string.Format(Strings.solde_preview_count_fmt, preview.TotalCount);

                if (!string.IsNullOrEmpty(preview.SampleName) && preview.SamplePrice > 0m && pct > 0m)
                {
                    lblPreviewSample.Text = string.Format(
                        Strings.solde_preview_example_fmt,
                        preview.SampleName,
                        preview.SamplePrice,
                        preview.SampleSoldePrice);
                    lblPreviewSample.Visibility = Visibility.Visible;
                }
                else
                {
                    lblPreviewSample.Visibility = Visibility.Collapsed;
                }

                if (preview.BelowCostCount > 0 && pct > 0m)
                {
                    lblBelowCostWarn.Text = string.Format(Strings.solde_preview_below_cost_fmt, preview.BelowCostCount);
                    pnlBelowCostWarn.Visibility = Visibility.Visible;
                }
                else
                {
                    pnlBelowCostWarn.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private bool TryParsePct(out decimal pct)
        {
            string raw = (txtSoldePct?.Text ?? "").Trim().Replace(',', '.');
            return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out pct);
        }

        private (SoldeScope Scope, string? FilterVal, int[]? Ids) ResolveTarget()
        {
            if (rbSelected.IsChecked == true)
                return (SoldeScope.SelectedIds, null, _pickedChips.Select(c => c.IdArticle).ToArray());
            if (rbFiltered.IsChecked == true && _filteredIds.Length > 0)
                return (SoldeScope.SelectedIds, null, _filteredIds);
            if (_showExpiry && rbExpiringSoon.IsChecked == true)
                return (SoldeScope.SelectedIds, null, _expiringIds.ToArray());
            if (_showCategory && rbCategory.IsChecked == true)
                return (SoldeScope.Category, cmbCategory.SelectedItem?.ToString(), null);
            if (_showBrand && rbBrand.IsChecked == true)
                return (SoldeScope.Brand, cmbBrand.SelectedItem?.ToString(), null);
            return (SoldeScope.All, null, null);
        }

        private void ShowValidation(string message)
        {
            lblValidation.Text = message;
            brdValidation.Visibility = Visibility.Visible;
        }

        private void HideValidation()
        {
            if (brdValidation != null)
                brdValidation.Visibility = Visibility.Collapsed;
        }

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParsePct(out decimal pct) || pct < 0m || pct > 100m)
            {
                ShowValidation(Strings.solde_pct_range_err);
                txtSoldePct.Focus();
                return;
            }
            if (pct == 0m)
            {
                ShowValidation(Strings.solde_zero_use_clear);
                txtSoldePct.Focus();
                return;
            }

            await ExecuteSoldeUpdateAsync(pct, dpEndDate.SelectedDate, isClear: false);
        }

        private async void BtnClearSolde_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteSoldeUpdateAsync(0m, null, isClear: true);
        }

        private async Task ExecuteSoldeUpdateAsync(decimal pct, DateTime? endDate, bool isClear)
        {
            try
            {
                var (scope, filterVal, ids) = ResolveTarget();
                if (scope == SoldeScope.SelectedIds && (ids == null || ids.Length == 0))
                {
                    ShowValidation(Strings.solde_preview_empty);
                    return;
                }
                if ((scope == SoldeScope.Category || scope == SoldeScope.Brand) && string.IsNullOrWhiteSpace(filterVal))
                    return;

                bool needsConfirm = scope == SoldeScope.All || (_lastPreviewCount > 1 && (scope != SoldeScope.SelectedIds || (ids?.Length ?? 0) > 1));
                if (needsConfirm && _lastPreviewCount > 0)
                {
                    string prompt = isClear
                        ? string.Format(Strings.solde_confirm_clear_fmt, _lastPreviewCount)
                        : string.Format(Strings.solde_confirm_bulk_fmt, pct, _lastPreviewCount);
                    if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return;
                }

                btnApply.IsEnabled = false;
                btnClearSolde.IsEnabled = false;

                int count = await SalesService.ApplyBulkSoldeAsync(scope, filterVal, ids, pct, endDate);
                HasChanges = true;
                ResultMessage = string.Format(Strings.solde_updated_count_fmt, count);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                ShowValidation($"{Strings.error_generic}: {ex.Message}");
            }
            finally
            {
                btnApply.IsEnabled = true;
                btnClearSolde.IsEnabled = true;
            }
        }

        // ---- Tab 2: Active Soldes Inline Editor ----

        private void BtnTabApply_Click(object sender, RoutedEventArgs e) => UpdateTabVisuals(showActiveTab: false);

        private async void BtnTabActive_Click(object sender, RoutedEventArgs e)
        {
            UpdateTabVisuals(showActiveTab: true);
            await LoadActiveSoldesAsync(txtActiveSearch.Text);
        }

        private void UpdateTabVisuals(bool showActiveTab)
        {
            pnlTabApply.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            pnlTabActive.Visibility = showActiveTab ? Visibility.Visible : Visibility.Collapsed;
            btnApply.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            btnClearSolde.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            lblShortcutsHint.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            btnApply.IsDefault = !showActiveTab;

            btnTabApply.Background = showActiveTab ? Brushes.Transparent : Brushes.White;
            btnTabApply.Foreground = showActiveTab ? new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)) : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

            btnTabActive.Background = showActiveTab ? Brushes.White : Brushes.Transparent;
            btnTabActive.Foreground = showActiveTab ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)) : new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        }

        private async Task LoadActiveSoldesAsync(string? filter = null)
        {
            try
            {
                var items = await SalesService.GetActiveSoldeItemsAsync(filter, pricePref: _pricePref);
                var uiRows = items.Select(x =>
                {
                    var row = new ActiveSoldeRowUI
                    {
                        Item = x,
                        ShowReference = _showReference,
                        ShowBrand = _showBrand
                    };
                    row.InitBaseline();
                    return row;
                }).ToList();
                dgActiveSoldes.ItemsSource = uiRows;
                pnlNoActiveSoldes.Visibility = uiRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (string.IsNullOrWhiteSpace(filter))
                    btnTabActive.Content = string.Format(Strings.solde_tab_active_fmt, uiRows.Count);
            }
            catch { }
        }

        private void TxtActiveSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = txtActiveSearch.Text ?? "";
            lblActiveSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnClearActiveSearch.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            _activeSearchCts?.Cancel();
            _activeSearchCts?.Dispose();
            var cts = _activeSearchCts = new CancellationTokenSource();
            _ = DebouncedActiveSearchAsync(q, cts.Token);
        }

        private async Task DebouncedActiveSearchAsync(string query, CancellationToken ct)
        {
            try
            {
                await Task.Delay(160, ct);
                if (!ct.IsCancellationRequested)
                    await LoadActiveSoldesAsync(query);
            }
            catch (TaskCanceledException) { }
        }

        private void BtnClearActiveSearch_Click(object sender, RoutedEventArgs e)
        {
            txtActiveSearch.Text = "";
        }

        private void BtnRowClearEndDate_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ActiveSoldeRowUI row)
                row.EditEndDate = null;
        }

        private async void BtnSaveActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            if (!row.TryGetValidPct(out decimal pct))
            {
                MessageBox.Show(this, Strings.solde_pct_range_err, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await SalesService.SetProductSoldeAsync(row.IdArticle, pct, row.EditEndDate);
            row.CommitSaved(pct, row.EditEndDate);
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, 1);
            ShowInlineSavedToast();
        }

        private async void BtnStopActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            await SalesService.SetProductSoldeAsync(row.IdArticle, 0m, null);
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, 1);
            await LoadActiveSoldesAsync(txtActiveSearch.Text);
            await LoadActiveCountBadgeAsync();
            ShowInlineSavedToast();
        }

        private void ShowInlineSavedToast()
        {
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            var cts = _toastCts = new CancellationTokenSource();
            brdInlineSavedToast.Visibility = Visibility.Visible;
            _ = HideToastAfterDelayAsync(cts.Token);
        }

        private async Task HideToastAfterDelayAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(1800, ct);
                if (!ct.IsCancellationRequested)
                    brdInlineSavedToast.Visibility = Visibility.Collapsed;
            }
            catch (TaskCanceledException) { }
        }

        private async Task LoadActiveCountBadgeAsync()
        {
            try
            {
                var all = await SalesService.GetActiveSoldeItemsAsync(null, pricePref: _pricePref);
                btnTabActive.Content = string.Format(Strings.solde_tab_active_fmt, all.Count);
            }
            catch { }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (brdPickResults.Visibility == Visibility.Visible)
                {
                    brdPickResults.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
                BtnClose_Click(sender, e);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (HasChanges)
                DialogResult = true;
            Close();
        }
    }
}
