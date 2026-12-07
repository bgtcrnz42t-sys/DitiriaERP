using System;
using System.Collections.Generic;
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
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class BulkSoldeDialog : Window
    {
        private enum StagedFilterMode { All, Included, BelowCost, AlreadySolded }
        private enum ActiveFilterMode { All, Active, EndingSoon, Expired, Permanent, Modified }

        private static class SoldeBrushes
        {
            public static readonly SolidColorBrush DangerRed = Frozen(0xDC, 0x26, 0x26);
            public static readonly SolidColorBrush DangerRedBg = Frozen(0xFE, 0xF2, 0xF2);
            public static readonly SolidColorBrush DangerRedBorder = Frozen(0xFE, 0xCA, 0xCA);
            public static readonly SolidColorBrush SuccessGreen = Frozen(0x16, 0xA3, 0x4A);
            public static readonly SolidColorBrush SuccessGreenBg = Frozen(0xDC, 0xFC, 0xE7);
            public static readonly SolidColorBrush SuccessGreenFg = Frozen(0x16, 0x65, 0x34);
            public static readonly SolidColorBrush Amber = Frozen(0xD9, 0x77, 0x06);
            public static readonly SolidColorBrush AmberText = Frozen(0xB4, 0x53, 0x09);
            public static readonly SolidColorBrush AmberBg = Frozen(0xFF, 0xFB, 0xEB);
            public static readonly SolidColorBrush AmberBorder = Frozen(0xF5, 0x9E, 0x0B);
            public static readonly SolidColorBrush Slate = Frozen(0x47, 0x55, 0x69);
            public static readonly SolidColorBrush SlateBg = Frozen(0xF1, 0xF5, 0xF9);
            public static readonly SolidColorBrush SlateBorder = Frozen(0xCB, 0xD5, 0xE1);
            public static readonly SolidColorBrush SlateLightBg = Frozen(0xF8, 0xFA, 0xFC);
            public static readonly SolidColorBrush Muted = Frozen(0x94, 0xA3, 0xB8);

            private static SolidColorBrush Frozen(byte r, byte g, byte b)
            {
                var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
                brush.Freeze();
                return brush;
            }
        }

        private abstract class SoldeRowBaseUI : INotifyPropertyChanged
        {
            private string _editPctText = "";
            private DateTime? _editEndDate;

            public event PropertyChangedEventHandler? PropertyChanged;

            public ActiveSoldeItem Item { get; init; } = null!;
            public bool ShowReference { get; init; }
            public bool ShowBrand { get; init; }

            public int IdArticle => Item.IdArticle;
            public string Designation => Item.Designation;
            public string SubLabel => FormatSubLabel(Item, ShowReference, ShowBrand);
            public string SalePriceDisplay => $"{Item.SalePrice:N2}";

            public string EditPctText
            {
                get => _editPctText;
                set
                {
                    if (_editPctText == value) return;
                    _editPctText = value;
                    OnPctTextChanged();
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
                    OnEndDateChanged();
                }
            }

            public static string FormatSubLabel(ActiveSoldeItem item, bool showRef, bool showBrand)
            {
                string code = showRef
                    ? (!string.IsNullOrEmpty(item.Reference) ? item.Reference : item.CodeBarres)
                    : (!string.IsNullOrEmpty(item.CodeBarres) ? item.CodeBarres : item.Reference);
                if (showBrand && !string.IsNullOrEmpty(item.Marque))
                    return string.IsNullOrEmpty(code) ? item.Marque : $"{code} · {item.Marque}";
                return code;
            }

            public static string FormatPct(decimal pct) => pct.ToString("0.##", CultureInfo.InvariantCulture);

            public bool TryGetValidPct(out decimal pct, bool allowZero)
            {
                string raw = (_editPctText ?? "").Trim().Replace(',', '.');
                bool parsed = decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out pct);
                if (!parsed) return false;
                return allowZero ? (pct >= 0m && pct <= 100m) : (pct > 0m && pct <= 100m);
            }

            protected abstract decimal ResolveDisplayPct();

            public decimal ComputedNetPrice => SalesService.ComputeDiscountedUnitPrice(Item.SalePrice, ResolveDisplayPct());

            public bool IsBelowCost
            {
                get
                {
                    decimal pct = ResolveDisplayPct();
                    return pct > 0m && Item.CostPrice > 0m && Item.SalePrice > 0m && ComputedNetPrice < Item.CostPrice;
                }
            }

            public string NetPriceDisplay => $"{ComputedNetPrice:N2}";
            public Visibility BelowCostVis => IsBelowCost ? Visibility.Visible : Visibility.Collapsed;
            public string BelowCostTip => IsBelowCost ? string.Format(Strings.solde_below_cost_row_tip_fmt, Item.CostPrice) : "";
            public Brush NetPriceBrush => IsBelowCost
                ? SoldeBrushes.DangerRed
                : (ResolveDisplayPct() > 0m ? SoldeBrushes.SuccessGreen : SoldeBrushes.Slate);

            protected void SetPctTextRaw(string val) => _editPctText = val;
            protected void SetEndDateRaw(DateTime? val) => _editEndDate = val?.Date;

            protected virtual void OnPctTextChanged()
            {
                Notify(nameof(EditPctText));
                NotifyPriceDerived();
            }

            protected virtual void OnEndDateChanged()
            {
                Notify(nameof(EditEndDate));
            }

            protected void NotifyPriceDerived()
            {
                Notify(nameof(NetPriceDisplay));
                Notify(nameof(BelowCostVis));
                Notify(nameof(BelowCostTip));
                Notify(nameof(NetPriceBrush));
            }

            protected void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private sealed class PickSearchResultUI
        {
            public ActiveSoldeItem Item { get; init; } = null!;
            public bool ShowReference { get; init; }
            public bool ShowBrand { get; init; }
            public string Designation => Item.Designation;
            public string SubLabel => SoldeRowBaseUI.FormatSubLabel(Item, ShowReference, ShowBrand);
            public string PriceDisplay => $"{Item.SalePrice:N2} DA";
            public bool HasSolde => Item.SoldePct > 0m;
            public Visibility HasSoldeVis => HasSolde ? Visibility.Visible : Visibility.Collapsed;
            public string SoldeTag => $"-{SoldeRowBaseUI.FormatPct(Item.SoldePct)}%";
        }

        private sealed class StagedSoldeRowUI : SoldeRowBaseUI
        {
            private readonly Action _onChanged;
            private bool _isIncluded = true;
            private bool _hasCustomOverride;
            private bool _isSyncing;

            public StagedSoldeRowUI(ActiveSoldeItem item, bool showRef, bool showBrand, bool showExpiry,
                decimal globalPct, DateTime? globalEnd, bool initialIncluded, Action onChanged)
            {
                Item = item;
                ShowReference = showRef;
                ShowBrand = showBrand;
                ShowProductExpiry = showExpiry && item.EffectiveExpiryDate.HasValue;
                _isIncluded = initialIncluded;
                _onChanged = onChanged;
                SetPctTextRaw(FormatPct(globalPct));
                SetEndDateRaw(globalPct > 0m ? globalEnd : null);
            }

            public bool ShowProductExpiry { get; }
            public Visibility ProductExpiryVis => ShowProductExpiry ? Visibility.Visible : Visibility.Collapsed;
            public string ProductExpiryText => Item.EffectiveExpiryDate.HasValue
                ? $"Exp {Item.EffectiveExpiryDate.Value:dd/MM/yy}" : "";

            public bool IsIncluded
            {
                get => _isIncluded;
                set
                {
                    if (_isIncluded == value) return;
                    _isIncluded = value;
                    Notify(nameof(IsIncluded));
                    Notify(nameof(RowOpacity));
                    if (!_isSyncing) _onChanged();
                }
            }

            public bool HasCustomOverride => _hasCustomOverride;
            public Visibility CustomOverrideVis => _hasCustomOverride ? Visibility.Visible : Visibility.Collapsed;
            public double RowOpacity => _isIncluded ? 1.0 : 0.48;

            public bool HasAnyCurrentSolde => Item.SoldePct > 0m;
            public string CurrentSoldeText => Item.SoldePct > 0m ? $"-{FormatPct(Item.SoldePct)}%" : "—";
            public Brush CurrentSoldeBg => Item.SoldePct <= 0m
                ? SoldeBrushes.SlateBg
                : (Item.IsExpired ? SoldeBrushes.AmberBg : SoldeBrushes.DangerRedBg);
            public Brush CurrentSoldeFg => Item.SoldePct <= 0m
                ? SoldeBrushes.Muted
                : (Item.IsExpired ? SoldeBrushes.AmberText : SoldeBrushes.DangerRed);

            public Brush PctBoxBg => _hasCustomOverride ? SoldeBrushes.AmberBg : SoldeBrushes.DangerRedBg;
            public Brush PctBoxBorder => _hasCustomOverride ? SoldeBrushes.AmberBorder : SoldeBrushes.DangerRedBorder;

            protected override decimal ResolveDisplayPct() => TryGetValidPct(out decimal p, allowZero: true) ? p : 0m;

            public void SyncToGlobalRule(decimal globalPct, DateTime? globalEnd, bool force)
            {
                if (_hasCustomOverride && !force) return;
                _isSyncing = true;
                try
                {
                    _hasCustomOverride = false;
                    SetPctTextRaw(FormatPct(globalPct));
                    SetEndDateRaw(globalPct > 0m ? globalEnd : null);
                    Notify(nameof(EditPctText));
                    Notify(nameof(EditEndDate));
                    NotifyOverrideVisuals();
                    NotifyPriceDerived();
                }
                finally { _isSyncing = false; }
            }

            public void SetIncludedSilent(bool included)
            {
                if (_isIncluded == included) return;
                _isSyncing = true;
                try
                {
                    _isIncluded = included;
                    Notify(nameof(IsIncluded));
                    Notify(nameof(RowOpacity));
                }
                finally { _isSyncing = false; }
            }

            protected override void OnPctTextChanged()
            {
                if (!_isSyncing)
                {
                    _hasCustomOverride = true;
                    NotifyOverrideVisuals();
                }
                base.OnPctTextChanged();
                if (!_isSyncing) _onChanged();
            }

            protected override void OnEndDateChanged()
            {
                if (!_isSyncing)
                {
                    _hasCustomOverride = true;
                    NotifyOverrideVisuals();
                }
                base.OnEndDateChanged();
                if (!_isSyncing) _onChanged();
            }

            private void NotifyOverrideVisuals()
            {
                Notify(nameof(HasCustomOverride));
                Notify(nameof(CustomOverrideVis));
                Notify(nameof(PctBoxBg));
                Notify(nameof(PctBoxBorder));
            }
        }

        private sealed class ActiveSoldeRowUI : SoldeRowBaseUI
        {
            private readonly Action _onChanged;
            private decimal _origPct;
            private DateTime? _origEndDate;
            private bool _isSelected;
            private bool _suppressNotify;

            public ActiveSoldeRowUI(ActiveSoldeItem item, bool showRef, bool showBrand, Action onChanged)
            {
                Item = item;
                ShowReference = showRef;
                ShowBrand = showBrand;
                _onChanged = onChanged;
                _origPct = item.SoldePct;
                _origEndDate = item.SoldeEnd?.Date;
                SetPctTextRaw(FormatPct(item.SoldePct));
                SetEndDateRaw(_origEndDate);
            }

            public bool IsSelected
            {
                get => _isSelected;
                set
                {
                    if (_isSelected == value) return;
                    _isSelected = value;
                    Notify(nameof(IsSelected));
                    if (!_suppressNotify) _onChanged();
                }
            }

            public SoldeStatus Status => SalesService.ClassifySoldeStatus(_origPct, _origEndDate);

            public string StatusLabel => Status switch
            {
                SoldeStatus.Expired => Strings.solde_status_expired,
                SoldeStatus.EndingSoon => Strings.solde_status_ending_soon,
                SoldeStatus.Permanent => Strings.solde_status_permanent,
                _ => Strings.solde_status_active
            };

            public Brush StatusBg => Status switch
            {
                SoldeStatus.Expired => SoldeBrushes.DangerRedBg,
                SoldeStatus.EndingSoon => SoldeBrushes.AmberBg,
                SoldeStatus.Permanent => SoldeBrushes.SlateBg,
                _ => SoldeBrushes.SuccessGreenBg
            };

            public Brush StatusFg => Status switch
            {
                SoldeStatus.Expired => SoldeBrushes.DangerRed,
                SoldeStatus.EndingSoon => SoldeBrushes.AmberText,
                SoldeStatus.Permanent => SoldeBrushes.Slate,
                _ => SoldeBrushes.SuccessGreenFg
            };

            public bool IsDirty =>
                (TryGetValidPct(out decimal pct, allowZero: false) && Math.Round(pct, 2) != Math.Round(_origPct, 2)) ||
                EditEndDate != _origEndDate;

            public Brush SaveIconBrush => IsDirty ? SoldeBrushes.SuccessGreen : SoldeBrushes.SlateBorder;
            public Brush RevertIconBrush => IsDirty ? SoldeBrushes.Amber : SoldeBrushes.SlateBorder;

            protected override decimal ResolveDisplayPct() =>
                TryGetValidPct(out decimal p, allowZero: false) ? p : _origPct;

            public void SetSelectedSilent(bool selected)
            {
                if (_isSelected == selected) return;
                _suppressNotify = true;
                try
                {
                    _isSelected = selected;
                    Notify(nameof(IsSelected));
                }
                finally { _suppressNotify = false; }
            }

            public void Revert()
            {
                ApplyBaseline(_origPct, _origEndDate);
            }

            public void CommitSaved(decimal savedPct, DateTime? savedEnd)
            {
                _origPct = Math.Round(savedPct, 2);
                _origEndDate = savedEnd?.Date;
                ApplyBaseline(_origPct, _origEndDate);
            }

            private void ApplyBaseline(decimal pct, DateTime? endDate)
            {
                _suppressNotify = true;
                try
                {
                    SetPctTextRaw(FormatPct(pct));
                    SetEndDateRaw(endDate);
                    Notify(nameof(EditPctText));
                    Notify(nameof(EditEndDate));
                    NotifyPriceDerived();
                    NotifyDirtyVisuals();
                    NotifyStatusVisuals();
                }
                finally { _suppressNotify = false; }
            }

            protected override void OnPctTextChanged()
            {
                base.OnPctTextChanged();
                NotifyDirtyVisuals();
                if (!_suppressNotify) _onChanged();
            }

            protected override void OnEndDateChanged()
            {
                base.OnEndDateChanged();
                NotifyDirtyVisuals();
                if (!_suppressNotify) _onChanged();
            }

            private void NotifyDirtyVisuals()
            {
                Notify(nameof(IsDirty));
                Notify(nameof(SaveIconBrush));
                Notify(nameof(RevertIconBrush));
            }

            private void NotifyStatusVisuals()
            {
                Notify(nameof(StatusLabel));
                Notify(nameof(StatusBg));
                Notify(nameof(StatusFg));
            }
        }

        private readonly List<int> _pickedIds = new();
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

        private readonly List<StagedSoldeRowUI> _stagedAllRows = new();
        private List<StagedSoldeRowUI> _stagedFilteredRows = new();
        private StagedFilterMode _stagedFilter = StagedFilterMode.All;
        private CheckBox? _chkStagedHeaderSelectAll;

        private readonly List<ActiveSoldeRowUI> _activeAllRows = new();
        private List<ActiveSoldeRowUI> _activeFilteredRows = new();
        private ActiveFilterMode _activeFilter = ActiveFilterMode.All;
        private CheckBox? _chkActiveHeaderSelectAll;

        private readonly DebounceSlot _pickSearchDebounce = new();
        private readonly DebounceSlot _expiringDebounce = new();
        private readonly DebounceSlot _stagedLoadDebounce = new();
        private readonly DebounceSlot _stagedFilterDebounce = new();
        private readonly DebounceSlot _activeSearchDebounce = new();
        private readonly DebounceSlot _toastDebounce = new();

        private bool _isInitializing = true;
        private bool _suppressStats = false;
        private bool _isActiveTab = false;

        public bool HasChanges { get; private set; }
        public string ResultMessage { get; private set; } = "";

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
            _pickedIds.AddRange(initialSelectedIds);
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

            ApplyDynamicPriceHeaders();

            txtExpiryDays.Text = _defaultExpiryAlertDays.ToString(CultureInfo.InvariantCulture);
            dpEndDate.DisplayDateStart = DateTime.Today;
            if (currentSoldeEnd.HasValue)
            {
                if (currentSoldeEnd.Value.Date < DateTime.Today)
                    dpEndDate.DisplayDateStart = currentSoldeEnd.Value.Date;
                dpEndDate.SelectedDate = currentSoldeEnd.Value.Date;
            }

            ApplyVisibilityLayout();
            ConfigureInitialScope(initialSelectedIds, selectedLabel, currentSoldePct);
            UpdateScopePanelsVisibility();
            UpdatePctChipHighlight();
            UpdateDurationChipHighlight();
            UpdateExpiryDayChipHighlight();
            UpdateStagedStats();
            UpdateTabVisuals(showActiveTab: false);

            _isInitializing = false;
            Loaded += async (_, _) => await InitializeAsync();
        }

        private void ApplyDynamicPriceHeaders()
        {
            string header = _pricePref switch
            {
                SoldePriceColumnPreference.WholesaleFirst => Strings.stock_col_wholesale_price,
                SoldePriceColumnPreference.DetailFirst => ModeStrings.RetailPriceLabel,
                _ => Strings.solde_col_sale_price_generic
            };
            colStagedSalePrice.Header = header;
            colActiveSalePrice.Header = header;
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
            rbSelected.Content = string.Format(Strings.solde_scope_selected_count_fmt, _pickedIds.Count);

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

        private async Task InitializeAsync()
        {
            await LoadLookupsAsync();
            if (_showExpiry)
                await RefreshExpiringIdsAsync();
            UpdateScopePanelsVisibility();
            await LoadStagedRowsAsync();
            await LoadActiveCountBadgeAsync();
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
            QueueStagedReload();
        }

        private void LookupSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            QueueStagedReload();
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

            if (string.IsNullOrWhiteSpace(q))
            {
                _pickSearchDebounce.Cancel();
                brdPickResults.Visibility = Visibility.Collapsed;
                lstPickResults.ItemsSource = null;
                return;
            }
            _ = _pickSearchDebounce.RunAsync(140, ct => RunPickSearchAsync(q, autoAddSingleExact: false, ct));
        }

        private async void TxtPickSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _pickSearchDebounce.Cancel();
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
            if (item.IdArticle <= 0) return;

            bool wasEmpty = _pickedIds.Count == 0;
            if (!_pickedIds.Contains(item.IdArticle))
                _pickedIds.Add(item.IdArticle);

            rbSelected.Content = string.Format(Strings.solde_scope_selected_count_fmt, _pickedIds.Count);

            if (wasEmpty && item.SoldePct > 0m)
            {
                txtSoldePct.Text = SoldeRowBaseUI.FormatPct(item.SoldePct);
                if (item.SoldeEnd.HasValue)
                {
                    if (item.SoldeEnd.Value < DateTime.Today)
                        dpEndDate.DisplayDateStart = item.SoldeEnd.Value;
                    dpEndDate.SelectedDate = item.SoldeEnd.Value;
                }
            }

            if (_stagedAllRows.All(r => r.IdArticle != item.IdArticle))
            {
                decimal globalPct = TryParsePct(out decimal p) && p >= 0m && p <= 100m ? p : 0m;
                _stagedAllRows.Add(new StagedSoldeRowUI(
                    item, _showReference, _showBrand, _showExpiry,
                    globalPct, dpEndDate?.SelectedDate, initialIncluded: true, OnStagedRowEdited));
            }

            HideValidation();
            ApplyStagedFilter();
        }

        // ---- Expiring Soon Options ----

        private void IntOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                if (!char.IsDigit(c)) { e.Handled = true; return; }
            }
        }

        private void TxtExpiryDays_GotFocus(object sender, RoutedEventArgs e)
        {
            txtExpiryDays?.Dispatcher.BeginInvoke(new Action(() => txtExpiryDays.SelectAll()));
        }

        private void TxtExpiryDays_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateExpiryDayChipHighlight();
            QueueExpiringRefresh();
        }

        private void ExpiryDayChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string daysStr)
            {
                txtExpiryDays.Text = daysStr;
                UpdateExpiryDayChipHighlight();
                QueueExpiringRefresh();
            }
        }

        private void ChkIncludeExpired_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            QueueExpiringRefresh();
        }

        private void UpdateExpiryDayChipHighlight()
        {
            if (pnlExpiryDayChips == null) return;
            bool valid = int.TryParse(txtExpiryDays?.Text?.Trim(), out int days);
            foreach (var btn in pnlExpiryDayChips.Children.OfType<Button>())
            {
                bool match = valid && int.TryParse(btn.Tag?.ToString(), out int chipDays) && chipDays == days;
                btn.Background = match ? SoldeBrushes.AmberBg : SoldeBrushes.SlateLightBg;
                btn.Foreground = match ? SoldeBrushes.AmberText : SoldeBrushes.Slate;
                btn.BorderBrush = match ? SoldeBrushes.AmberBorder : SoldeBrushes.SlateBorder;
            }
        }

        private void QueueExpiringRefresh()
        {
            _ = _expiringDebounce.RunAsync(120, async ct =>
            {
                await RefreshExpiringIdsAsync(ct);
                if (!ct.IsCancellationRequested && rbExpiringSoon?.IsChecked == true)
                    await LoadStagedRowsAsync(ct);
            });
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

        // ---- Global Solde Rule & Non-Destructive Form Reset ----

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
            txtSoldePct.Text = SoldeRowBaseUI.FormatPct(next);
            HideValidation();
        }

        private void TxtSoldePct_GotFocus(object sender, RoutedEventArgs e)
        {
            txtSoldePct?.Dispatcher.BeginInvoke(new Action(() => txtSoldePct.SelectAll()));
        }

        private void TxtSoldePct_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            HideValidation();
            UpdatePctChipHighlight();
            SyncNonOverriddenRowsToRule(force: false);
        }

        private void DurationChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int days)) return;
            dpEndDate.DisplayDateStart = DateTime.Today;
            dpEndDate.SelectedDate = days <= 0 ? null : DateTime.Today.AddDays(days);
            UpdateDurationChipHighlight();
        }

        private void DpEndDate_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateDurationChipHighlight();
            SyncNonOverriddenRowsToRule(force: false);
        }

        private void BtnClearDate_Click(object sender, RoutedEventArgs e)
        {
            dpEndDate.SelectedDate = null;
            UpdateDurationChipHighlight();
        }

        private void BtnResetForm_Click(object sender, RoutedEventArgs e)
        {
            _suppressStats = true;
            try
            {
                txtSoldePct.Text = "10";
                dpEndDate.DisplayDateStart = DateTime.Today;
                dpEndDate.SelectedDate = null;
                chkSkipAlreadySolded.IsChecked = false;
                txtStagedSearch.Text = "";
                rbStageFilterAll.IsChecked = true;

                decimal pct = 10m;
                foreach (var row in _stagedAllRows)
                {
                    row.SetIncludedSilent(true);
                    row.SyncToGlobalRule(pct, null, force: true);
                }
            }
            finally { _suppressStats = false; }

            HideValidation();
            UpdatePctChipHighlight();
            UpdateDurationChipHighlight();
            ApplyStagedFilter();
        }

        private void UpdatePctChipHighlight()
        {
            if (pnlPctChips == null) return;
            bool valid = TryParsePct(out decimal current);
            foreach (var btn in pnlPctChips.Children.OfType<Button>())
            {
                bool match = valid && decimal.TryParse(btn.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal chip) && chip == current;
                btn.Background = match ? SoldeBrushes.DangerRed : SoldeBrushes.DangerRedBg;
                btn.Foreground = match ? Brushes.White : SoldeBrushes.DangerRed;
                btn.BorderBrush = match ? SoldeBrushes.DangerRed : SoldeBrushes.DangerRedBorder;
            }
        }

        private void UpdateDurationChipHighlight()
        {
            if (pnlDurationChips == null) return;
            DateTime? sel = dpEndDate?.SelectedDate?.Date;
            int? matchingDays = sel == null ? 0 : (int?)(sel.Value - DateTime.Today).TotalDays;

            foreach (var btn in pnlDurationChips.Children.OfType<Button>())
            {
                bool match = int.TryParse(btn.Tag?.ToString(), out int days) && matchingDays == days;
                btn.Background = match ? SoldeBrushes.DangerRedBg : SoldeBrushes.SlateLightBg;
                btn.Foreground = match ? SoldeBrushes.DangerRed : SoldeBrushes.Slate;
                btn.BorderBrush = match ? SoldeBrushes.DangerRedBorder : SoldeBrushes.SlateBorder;
            }
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is not TextBox tb) return;
            string current = tb.Text ?? "";
            foreach (char c in e.Text)
            {
                bool isSep = c == '.' || c == ',';
                if (!char.IsDigit(c) && (!isSep || current.Contains('.') || current.Contains(',')))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        // ---- Tab 1 Pre-Confirm Staged Products Management ----

        private void QueueStagedReload()
        {
            _ = _stagedLoadDebounce.RunAsync(70, LoadStagedRowsAsync);
        }

        private async Task LoadStagedRowsAsync(CancellationToken ct = default)
        {
            try
            {
                var (scope, filterVal, ids) = ResolveTarget();
                List<ActiveSoldeItem> items;
                if (scope == SoldeScope.SelectedIds && (ids == null || ids.Length == 0))
                {
                    items = new List<ActiveSoldeItem>();
                }
                else
                {
                    items = await SalesService.ResolveStagedProductsForSoldeAsync(
                        scope, filterVal, ids, _pricePref, includeProductExpiry: _showExpiry, ct: ct);
                }
                if (ct.IsCancellationRequested) return;

                decimal globalPct = TryParsePct(out decimal p) && p >= 0m && p <= 100m ? p : 0m;
                DateTime? globalEnd = dpEndDate?.SelectedDate?.Date;
                bool skipAlready = chkSkipAlreadySolded?.IsChecked == true;

                _stagedAllRows.Clear();
                foreach (var item in items)
                {
                    bool included = !(skipAlready && item.SoldePct > 0m);
                    _stagedAllRows.Add(new StagedSoldeRowUI(
                        item, _showReference, _showBrand, _showExpiry,
                        globalPct, globalEnd, included, OnStagedRowEdited));
                }

                ApplyStagedFilter();
            }
            catch { }
        }

        private void OnStagedRowEdited()
        {
            if (_suppressStats) return;
            UpdateStagedStats();
        }

        private void SyncNonOverriddenRowsToRule(bool force)
        {
            decimal globalPct = TryParsePct(out decimal p) && p >= 0m && p <= 100m ? p : 0m;
            DateTime? globalEnd = dpEndDate?.SelectedDate?.Date;
            _suppressStats = true;
            try
            {
                foreach (var row in _stagedAllRows)
                    row.SyncToGlobalRule(globalPct, globalEnd, force);
            }
            finally { _suppressStats = false; }

            if (_stagedFilter == StagedFilterMode.BelowCost)
                ApplyStagedFilter();
            else
                UpdateStagedStats();
        }

        private void StagedFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            if (rbStageFilterIncluded.IsChecked == true) _stagedFilter = StagedFilterMode.Included;
            else if (rbStageFilterBelowCost.IsChecked == true) _stagedFilter = StagedFilterMode.BelowCost;
            else if (rbStageFilterAlready.IsChecked == true) _stagedFilter = StagedFilterMode.AlreadySolded;
            else _stagedFilter = StagedFilterMode.All;
            ApplyStagedFilter();
        }

        private void TxtStagedSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = txtStagedSearch.Text ?? "";
            lblStagedSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnClearStagedSearch.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = _stagedFilterDebounce.RunAsync(45, _ =>
            {
                ApplyStagedFilter();
                return Task.CompletedTask;
            });
        }

        private void BtnClearStagedSearch_Click(object sender, RoutedEventArgs e) => txtStagedSearch.Text = "";

        private void ApplyStagedFilter()
        {
            string q = (txtStagedSearch?.Text ?? "").Trim();
            _stagedFilteredRows = _stagedAllRows.Where(row =>
            {
                if (_stagedFilter == StagedFilterMode.Included && !row.IsIncluded) return false;
                if (_stagedFilter == StagedFilterMode.BelowCost && !row.IsBelowCost) return false;
                if (_stagedFilter == StagedFilterMode.AlreadySolded && !row.HasAnyCurrentSolde) return false;

                if (q.Length > 0)
                {
                    return row.Designation.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Reference.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.CodeBarres.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Marque.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
                }
                return true;
            }).ToList();

            dgStagedProducts.ItemsSource = _stagedFilteredRows;
            pnlStagedEmpty.Visibility = _stagedFilteredRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateStagedStats();
        }

        private void UpdateStagedStats()
        {
            int total = _stagedAllRows.Count;
            int includedCount = 0;
            int belowCostCount = 0;
            int alreadyCount = 0;
            int customCount = 0;
            int includedCurrentlySoldedCount = 0;

            foreach (var r in _stagedAllRows)
            {
                if (r.IsIncluded)
                {
                    includedCount++;
                    if (r.IsBelowCost) belowCostCount++;
                    if (r.HasAnyCurrentSolde) includedCurrentlySoldedCount++;
                }
                if (r.HasAnyCurrentSolde) alreadyCount++;
                if (r.HasCustomOverride) customCount++;
            }

            rbStageFilterAll.Content = string.Format(Strings.solde_filter_all_fmt, total);
            rbStageFilterIncluded.Content = string.Format(Strings.solde_filter_included_fmt, includedCount);
            rbStageFilterBelowCost.Content = string.Format(Strings.solde_filter_below_cost_fmt, belowCostCount);
            rbStageFilterBelowCost.Visibility = belowCostCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            rbStageFilterAlready.Content = string.Format(Strings.solde_filter_already_fmt, alreadyCount);
            rbStageFilterAlready.Visibility = alreadyCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            btnUncheckBelowCost.Visibility = belowCostCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            btnSyncAllToRule.Visibility = customCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            lblStagedSummary.Text = $"{includedCount} / {total}";

            if (_chkStagedHeaderSelectAll != null)
                _chkStagedHeaderSelectAll.IsChecked = _stagedFilteredRows.Count > 0 && _stagedFilteredRows.All(r => r.IsIncluded);

            lblApplyBtn.Text = string.Format(Strings.solde_apply_count_fmt, includedCount);
            btnApply.IsEnabled = includedCount > 0;

            lblClearSoldeBtn.Text = string.Format(Strings.solde_remove_checked_fmt, includedCurrentlySoldedCount);
            btnClearSolde.IsEnabled = includedCurrentlySoldedCount > 0;

            bool isZeroRule = TryParsePct(out decimal rulePct) && rulePct == 0m;
            if (isZeroRule && includedCurrentlySoldedCount > 0)
            {
                lblZeroPctHelp.Text = string.Format(Strings.solde_zero_remove_hint, includedCurrentlySoldedCount);
                lblQuickRemoveZero.Text = string.Format(Strings.solde_zero_remove_btn_fmt, includedCurrentlySoldedCount);
                brdZeroPctHelp.Visibility = Visibility.Visible;
            }
            else
            {
                brdZeroPctHelp.Visibility = Visibility.Collapsed;
            }
        }

        private void ChkStagedHeaderSelectAll_Loaded(object sender, RoutedEventArgs e)
        {
            _chkStagedHeaderSelectAll = sender as CheckBox;
            if (_chkStagedHeaderSelectAll != null)
                _chkStagedHeaderSelectAll.IsChecked = _stagedFilteredRows.Count > 0 && _stagedFilteredRows.All(r => r.IsIncluded);
        }

        private void ChkStagedHeaderSelectAll_Click(object sender, RoutedEventArgs e)
        {
            bool selectAll = (sender as CheckBox)?.IsChecked == true;
            _suppressStats = true;
            try
            {
                foreach (var r in _stagedFilteredRows)
                    r.SetIncludedSilent(selectAll);
            }
            finally { _suppressStats = false; }

            if (_stagedFilter == StagedFilterMode.Included)
                ApplyStagedFilter();
            else
                UpdateStagedStats();
        }

        private void ChkSkipAlreadySolded_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            bool skip = chkSkipAlreadySolded.IsChecked == true;
            _suppressStats = true;
            try
            {
                foreach (var r in _stagedAllRows)
                {
                    if (r.HasAnyCurrentSolde)
                        r.SetIncludedSilent(!skip);
                }
            }
            finally { _suppressStats = false; }

            if (_stagedFilter == StagedFilterMode.Included)
                ApplyStagedFilter();
            else
                UpdateStagedStats();
        }

        private void BtnUncheckBelowCost_Click(object sender, RoutedEventArgs e)
        {
            _suppressStats = true;
            try
            {
                foreach (var r in _stagedAllRows)
                {
                    if (r.IsIncluded && r.IsBelowCost)
                        r.SetIncludedSilent(false);
                }
            }
            finally { _suppressStats = false; }

            if (_stagedFilter == StagedFilterMode.Included || _stagedFilter == StagedFilterMode.BelowCost)
                ApplyStagedFilter();
            else
                UpdateStagedStats();
        }

        private void BtnSyncAllToRule_Click(object sender, RoutedEventArgs e) => SyncNonOverriddenRowsToRule(force: true);

        private void BtnStagedRowClearDate_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is StagedSoldeRowUI row)
                row.EditEndDate = null;
        }

        private void BtnStagedRowRevert_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not StagedSoldeRowUI row) return;
            decimal globalPct = TryParsePct(out decimal p) && p >= 0m && p <= 100m ? p : 0m;
            row.SyncToGlobalRule(globalPct, dpEndDate?.SelectedDate?.Date, force: true);
            UpdateStagedStats();
        }

        private void BtnStagedRowExclude_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not StagedSoldeRowUI row) return;
            if (rbSelected?.IsChecked == true)
            {
                _pickedIds.Remove(row.IdArticle);
                _stagedAllRows.Remove(row);
                rbSelected.Content = string.Format(Strings.solde_scope_selected_count_fmt, _pickedIds.Count);
                ApplyStagedFilter();
            }
            else
            {
                row.IsIncluded = false;
                if (_stagedFilter == StagedFilterMode.Included)
                    ApplyStagedFilter();
            }
        }

        private bool TryParsePct(out decimal pct)
        {
            string raw = (txtSoldePct?.Text ?? "").Trim().Replace(',', '.');
            return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out pct);
        }

        private (SoldeScope Scope, string? FilterVal, int[]? Ids) ResolveTarget()
        {
            if (rbSelected.IsChecked == true)
                return (SoldeScope.SelectedIds, null, _pickedIds.ToArray());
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

        // ---- Commit / Remove Execution in Tab 1 ----

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            var included = _stagedAllRows.Where(r => r.IsIncluded).ToList();
            if (included.Count == 0)
            {
                ShowValidation(Strings.solde_preview_empty);
                return;
            }

            var invalidRow = included.FirstOrDefault(r => !r.TryGetValidPct(out _, allowZero: true));
            if (invalidRow != null)
            {
                ShowValidation($"{invalidRow.Designation}: {Strings.solde_pct_range_err}");
                return;
            }

            var lines = new List<StagedSoldeCommitLine>(included.Count);
            int belowCostCount = 0;
            bool anyPositive = false;
            foreach (var r in included)
            {
                r.TryGetValidPct(out decimal rowPct, allowZero: true);
                if (rowPct > 0m) anyPositive = true;
                if (r.IsBelowCost) belowCostCount++;
                lines.Add(new StagedSoldeCommitLine(r.IdArticle, rowPct, r.EditEndDate));
            }

            if (!anyPositive)
            {
                await ExecuteClearCheckedSoldesAsync();
                return;
            }

            if (belowCostCount > 0)
            {
                string warn = string.Format(Strings.solde_confirm_apply_below_cost_fmt, included.Count, belowCostCount);
                if (MessageBox.Show(this, warn, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
            }
            else if (included.Count > 1)
            {
                decimal displayPct = TryParsePct(out decimal rp) ? rp : 0m;
                string prompt = string.Format(Strings.solde_confirm_bulk_fmt, displayPct, included.Count);
                if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }

            await CommitLinesAndCloseAsync(lines);
        }

        private async void BtnClearSolde_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteClearCheckedSoldesAsync();
        }

        private async Task ExecuteClearCheckedSoldesAsync()
        {
            var toClear = _stagedAllRows.Where(r => r.IsIncluded && r.HasAnyCurrentSolde).ToList();
            if (toClear.Count == 0)
            {
                ShowValidation(Strings.solde_none_solded_in_selection);
                return;
            }

            string prompt = string.Format(Strings.solde_confirm_clear_fmt, toClear.Count);
            if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var lines = toClear.Select(r => new StagedSoldeCommitLine(r.IdArticle, 0m, null)).ToList();
            await CommitLinesAndCloseAsync(lines);
        }

        private async Task CommitLinesAndCloseAsync(IReadOnlyList<StagedSoldeCommitLine> lines)
        {
            try
            {
                btnApply.IsEnabled = false;
                btnClearSolde.IsEnabled = false;

                int count = await SalesService.ApplyStagedSoldeAsync(lines);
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
                UpdateStagedStats();
            }
        }

        // ---- Tab 2: Full Solded Products Manager ----

        private void BtnTabApply_Click(object sender, RoutedEventArgs e) => UpdateTabVisuals(showActiveTab: false);

        private async void BtnTabActive_Click(object sender, RoutedEventArgs e)
        {
            UpdateTabVisuals(showActiveTab: true);
            await LoadActiveSoldesAsync();
        }

        private void UpdateTabVisuals(bool showActiveTab)
        {
            _isActiveTab = showActiveTab;
            pnlTabApply.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            pnlTabActive.Visibility = showActiveTab ? Visibility.Visible : Visibility.Collapsed;

            btnApply.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            btnClearSolde.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            lblShortcutsHint.Visibility = showActiveTab ? Visibility.Collapsed : Visibility.Visible;
            btnRemoveAllActive.Visibility = showActiveTab ? Visibility.Visible : Visibility.Collapsed;
            btnApply.IsDefault = !showActiveTab;

            btnTabApply.Background = showActiveTab ? Brushes.Transparent : Brushes.White;
            btnTabApply.Foreground = showActiveTab ? SoldeBrushes.Slate : SoldeBrushes.DangerRed;

            btnTabActive.Background = showActiveTab ? Brushes.White : Brushes.Transparent;
            btnTabActive.Foreground = showActiveTab ? SoldeBrushes.DangerRed : SoldeBrushes.Slate;
        }

        private async Task LoadActiveSoldesAsync()
        {
            try
            {
                var items = await SalesService.GetActiveSoldeItemsAsync(searchFilter: null, pricePref: _pricePref);
                _activeAllRows.Clear();
                foreach (var item in items)
                    _activeAllRows.Add(new ActiveSoldeRowUI(item, _showReference, _showBrand, OnActiveRowEdited));

                ApplyActiveFilter();
            }
            catch { }
        }

        private void OnActiveRowEdited()
        {
            if (_suppressStats) return;
            UpdateActiveStats();
        }

        private void ActiveStatusFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            if (rbActiveRunning.IsChecked == true) _activeFilter = ActiveFilterMode.Active;
            else if (rbActiveEndingSoon.IsChecked == true) _activeFilter = ActiveFilterMode.EndingSoon;
            else if (rbActiveExpired.IsChecked == true) _activeFilter = ActiveFilterMode.Expired;
            else if (rbActivePermanent.IsChecked == true) _activeFilter = ActiveFilterMode.Permanent;
            else if (rbActiveModified.IsChecked == true) _activeFilter = ActiveFilterMode.Modified;
            else _activeFilter = ActiveFilterMode.All;
            ApplyActiveFilter();
        }

        private void TxtActiveSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = txtActiveSearch.Text ?? "";
            lblActiveSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnClearActiveSearch.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            _ = _activeSearchDebounce.RunAsync(60, _ =>
            {
                ApplyActiveFilter();
                return Task.CompletedTask;
            });
        }

        private void BtnClearActiveSearch_Click(object sender, RoutedEventArgs e) => txtActiveSearch.Text = "";

        private void ApplyActiveFilter()
        {
            string q = (txtActiveSearch?.Text ?? "").Trim();
            _activeFilteredRows = _activeAllRows.Where(row =>
            {
                switch (_activeFilter)
                {
                    case ActiveFilterMode.Active:
                        if (row.Status != SoldeStatus.Active && row.Status != SoldeStatus.EndingSoon) return false;
                        break;
                    case ActiveFilterMode.EndingSoon:
                        if (row.Status != SoldeStatus.EndingSoon) return false;
                        break;
                    case ActiveFilterMode.Expired:
                        if (row.Status != SoldeStatus.Expired) return false;
                        break;
                    case ActiveFilterMode.Permanent:
                        if (row.Status != SoldeStatus.Permanent) return false;
                        break;
                    case ActiveFilterMode.Modified:
                        if (!row.IsDirty) return false;
                        break;
                }

                if (q.Length > 0)
                {
                    return row.Designation.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Reference.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.CodeBarres.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Marque.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Item.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
                }
                return true;
            }).ToList();

            dgActiveSoldes.ItemsSource = _activeFilteredRows;
            pnlNoActiveSoldes.Visibility = _activeFilteredRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateActiveStats();
        }

        private void UpdateActiveStats()
        {
            int total = _activeAllRows.Count;
            int activeCount = 0;
            int endingSoonCount = 0;
            int expiredCount = 0;
            int permanentCount = 0;
            int dirtyCount = 0;
            int selectedCount = 0;

            foreach (var r in _activeAllRows)
            {
                switch (r.Status)
                {
                    case SoldeStatus.Active: activeCount++; break;
                    case SoldeStatus.EndingSoon: activeCount++; endingSoonCount++; break;
                    case SoldeStatus.Expired: expiredCount++; break;
                    case SoldeStatus.Permanent: permanentCount++; break;
                }
                if (r.IsDirty) dirtyCount++;
                if (r.IsSelected) selectedCount++;
            }

            btnTabActive.Content = string.Format(Strings.solde_tab_active_fmt, total);
            rbActiveAll.Content = string.Format(Strings.solde_filter_all_fmt, total);
            rbActiveRunning.Content = string.Format(Strings.solde_kpi_active_fmt, activeCount);
            rbActiveEndingSoon.Content = string.Format(Strings.solde_kpi_ending_fmt, endingSoonCount);
            rbActiveExpired.Content = string.Format(Strings.solde_kpi_expired_fmt, expiredCount);
            rbActivePermanent.Content = string.Format(Strings.solde_kpi_permanent_fmt, permanentCount);
            rbActiveModified.Content = string.Format(Strings.solde_status_modified, dirtyCount);
            rbActiveModified.Visibility = dirtyCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            btnCleanExpired.Visibility = expiredCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            lblCleanExpiredBtn.Text = string.Format(Strings.solde_clean_expired_fmt, expiredCount);

            btnSaveAllActive.Visibility = dirtyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            lblSaveAllActiveBtn.Text = string.Format(Strings.solde_save_all_fmt, dirtyCount);
            btnRevertAllActive.Visibility = dirtyCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            brdActiveBulkBar.Visibility = selectedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            lblActiveBulkCount.Text = string.Format(Strings.solde_bulk_selected_fmt, selectedCount);
            lblBulkRemoveBtn.Text = string.Format(Strings.solde_bulk_remove_fmt, selectedCount);

            btnRemoveAllActive.IsEnabled = total > 0;

            if (_chkActiveHeaderSelectAll != null)
                _chkActiveHeaderSelectAll.IsChecked = _activeFilteredRows.Count > 0 && _activeFilteredRows.All(r => r.IsSelected);
        }

        private void ChkActiveHeaderSelectAll_Loaded(object sender, RoutedEventArgs e)
        {
            _chkActiveHeaderSelectAll = sender as CheckBox;
            if (_chkActiveHeaderSelectAll != null)
                _chkActiveHeaderSelectAll.IsChecked = _activeFilteredRows.Count > 0 && _activeFilteredRows.All(r => r.IsSelected);
        }

        private void ChkActiveHeaderSelectAll_Click(object sender, RoutedEventArgs e)
        {
            bool selectAll = (sender as CheckBox)?.IsChecked == true;
            _suppressStats = true;
            try
            {
                foreach (var r in _activeFilteredRows)
                    r.SetSelectedSilent(selectAll);
            }
            finally { _suppressStats = false; }
            UpdateActiveStats();
        }

        private void BtnBulkSetPct_Click(object sender, RoutedEventArgs e)
        {
            string raw = (txtBulkActivePct.Text ?? "").Trim().Replace(',', '.');
            if (!decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal pct) || pct <= 0m || pct > 100m)
            {
                MessageBox.Show(this, Strings.solde_pct_range_err, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string formatted = SoldeRowBaseUI.FormatPct(pct);
            _suppressStats = true;
            try
            {
                foreach (var r in _activeAllRows.Where(x => x.IsSelected))
                    r.EditPctText = formatted;
            }
            finally { _suppressStats = false; }
            UpdateActiveStats();
        }

        private void BtnBulkSetDate_Click(object sender, RoutedEventArgs e)
        {
            DateTime? chosen = dpBulkActiveEndDate.SelectedDate?.Date;
            ApplyBulkDateToCheckedRows(chosen);
        }

        private void BtnBulkSetPermanent_Click(object sender, RoutedEventArgs e)
        {
            dpBulkActiveEndDate.SelectedDate = null;
            ApplyBulkDateToCheckedRows(null);
        }

        private void ApplyBulkDateToCheckedRows(DateTime? endDate)
        {
            _suppressStats = true;
            try
            {
                foreach (var r in _activeAllRows.Where(x => x.IsSelected))
                    r.EditEndDate = endDate;
            }
            finally { _suppressStats = false; }
            UpdateActiveStats();
        }

        private async void BtnBulkRemoveActive_Click(object sender, RoutedEventArgs e)
        {
            var selected = _activeAllRows.Where(r => r.IsSelected).ToList();
            if (selected.Count == 0) return;

            string prompt = string.Format(Strings.solde_confirm_clear_fmt, selected.Count);
            if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var ids = selected.Select(r => r.IdArticle).ToList();
            int removed = await SalesService.ApplyBulkSoldeAsync(SoldeScope.SelectedIds, null, ids, 0m, null);
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, removed);
            await LoadActiveSoldesAsync();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
        }

        private async void BtnCleanExpired_Click(object sender, RoutedEventArgs e)
        {
            int expiredCount = _activeAllRows.Count(r => r.Status == SoldeStatus.Expired);
            if (expiredCount == 0) return;

            string prompt = string.Format(Strings.solde_confirm_clean_expired_fmt, expiredCount);
            if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            int cleaned = await SalesService.ClearExpiredSoldesAsync();
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, cleaned);
            await LoadActiveSoldesAsync();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
        }

        private void BtnRevertAllActive_Click(object sender, RoutedEventArgs e)
        {
            _suppressStats = true;
            try
            {
                foreach (var r in _activeAllRows.Where(x => x.IsDirty))
                    r.Revert();
            }
            finally { _suppressStats = false; }
            ApplyActiveFilter();
        }

        private async void BtnSaveAllActive_Click(object sender, RoutedEventArgs e)
        {
            await SaveAllDirtyActiveRowsAsync();
        }

        private async Task<bool> SaveAllDirtyActiveRowsAsync()
        {
            var dirty = _activeAllRows.Where(r => r.IsDirty).ToList();
            if (dirty.Count == 0) return true;

            var invalid = dirty.FirstOrDefault(r => !r.TryGetValidPct(out _, allowZero: false));
            if (invalid != null)
            {
                MessageBox.Show(this, $"{invalid.Designation}: {Strings.solde_pct_range_err}", Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var lines = new List<StagedSoldeCommitLine>(dirty.Count);
            foreach (var r in dirty)
            {
                r.TryGetValidPct(out decimal pct, allowZero: false);
                lines.Add(new StagedSoldeCommitLine(r.IdArticle, pct, r.EditEndDate));
            }

            int updated = await SalesService.ApplyStagedSoldeAsync(lines);
            _suppressStats = true;
            try
            {
                foreach (var r in dirty)
                {
                    r.TryGetValidPct(out decimal pct, allowZero: false);
                    r.CommitSaved(pct, r.EditEndDate);
                }
            }
            finally { _suppressStats = false; }

            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, updated);
            UpdateActiveStats();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
            return true;
        }

        private async void BtnRemoveAllActive_Click(object sender, RoutedEventArgs e)
        {
            int total = _activeAllRows.Count;
            if (total == 0) return;

            string prompt = string.Format(Strings.solde_confirm_remove_all_fmt, total);
            if (MessageBox.Show(this, prompt, Strings.solde_dialog_title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            int removed = await SalesService.ClearAllActiveSoldesAsync();
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, removed);
            await LoadActiveSoldesAsync();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
        }

        private void BtnRowClearEndDate_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ActiveSoldeRowUI row)
                row.EditEndDate = null;
        }

        private void BtnRevertActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ActiveSoldeRowUI row)
            {
                row.Revert();
                UpdateActiveStats();
            }
        }

        private async void BtnSaveActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            if (!row.TryGetValidPct(out decimal pct, allowZero: false))
            {
                MessageBox.Show(this, Strings.solde_pct_range_err, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await SalesService.SetProductSoldeAsync(row.IdArticle, pct, row.EditEndDate);
            row.CommitSaved(pct, row.EditEndDate);
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, 1);
            UpdateActiveStats();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
        }

        private async void BtnStopActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            await SalesService.SetProductSoldeAsync(row.IdArticle, 0m, null);
            HasChanges = true;
            ResultMessage = string.Format(Strings.solde_updated_count_fmt, 1);
            await LoadActiveSoldesAsync();
            await LoadStagedRowsAsync();
            ShowInlineSavedToast();
        }

        private void ShowInlineSavedToast()
        {
            brdInlineSavedToast.Visibility = Visibility.Visible;
            _ = _toastDebounce.RunAsync(1800, _ =>
            {
                brdInlineSavedToast.Visibility = Visibility.Collapsed;
                return Task.CompletedTask;
            });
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
                e.Handled = true;
                BtnClose_Click(sender, e);
            }
        }

        private async void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            int dirtyCount = _activeAllRows.Count(r => r.IsDirty);
            if (dirtyCount > 0)
            {
                var res = MessageBox.Show(
                    this,
                    $"{string.Format(Strings.solde_save_all_fmt, dirtyCount)}?",
                    Strings.solde_dialog_title,
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (res == MessageBoxResult.Cancel) return;
                if (res == MessageBoxResult.Yes && !await SaveAllDirtyActiveRowsAsync()) return;
            }

            if (HasChanges)
                DialogResult = true;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _pickSearchDebounce.Dispose();
            _expiringDebounce.Dispose();
            _stagedLoadDebounce.Dispose();
            _stagedFilterDebounce.Dispose();
            _activeSearchDebounce.Dispose();
            _toastDebounce.Dispose();
            base.OnClosed(e);
        }
    }
}
