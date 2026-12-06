using System;
using System.Collections.Generic;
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
        private int[] _selectedIds;
        private readonly int[] _filteredIds;
        private readonly string? _initialCategoryFilter;
        private readonly string? _initialBrandFilter;
        private int _editingActiveId = 0;

        private CancellationTokenSource? _previewCts;
        private CancellationTokenSource? _activeSearchCts;
        private int _lastPreviewCount = 0;
        private bool _isInitializing = true;

        public bool HasChanges { get; private set; }
        public string ResultMessage { get; private set; } = "";

        private sealed class ActiveSoldeRowUI
        {
            public ActiveSoldeItem Item { get; init; } = null!;
            public int IdArticle => Item.IdArticle;
            public string Designation => Item.Designation;
            public string SubLabel => string.IsNullOrEmpty(Item.Marque) ? Item.Reference : $"{Item.Reference} · {Item.Marque}";
            public string SalePriceDisplay => $"{Item.SalePrice:N2}";
            public string PctDisplay => $"-{Item.SoldePct:0.##}%";
            public string NetPriceDisplay => $"{Item.NetPrice:N2}";
            public string ExpiryDisplay => !Item.SoldeEnd.HasValue
                ? Strings.solde_dur_permanent
                : (Item.IsExpired ? $"{Item.SoldeEnd.Value:dd/MM/yyyy} ({Strings.solde_status_expired})" : Item.SoldeEnd.Value.ToString("dd/MM/yyyy"));
            public Brush ExpiryBrush => Item.IsExpired
                ? Brushes.Red
                : (Item.SoldeEnd.HasValue ? new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)) : new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)));
        }

        public BulkSoldeDialog(
            int[]? selectedArticleIds = null,
            string? selectedLabel = null,
            decimal currentSoldePct = 0m,
            DateTime? currentSoldeEnd = null,
            int[]? filteredArticleIds = null,
            string? activeCategoryFilter = null,
            string? activeBrandFilter = null)
        {
            _selectedIds = selectedArticleIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
            _filteredIds = filteredArticleIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
            _initialCategoryFilter = string.IsNullOrWhiteSpace(activeCategoryFilter) ? null : activeCategoryFilter.Trim();
            _initialBrandFilter = string.IsNullOrWhiteSpace(activeBrandFilter) ? null : activeBrandFilter.Trim();

            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            dpEndDate.DisplayDateStart = DateTime.Today;
            if (currentSoldeEnd.HasValue)
            {
                if (currentSoldeEnd.Value.Date < DateTime.Today)
                    dpEndDate.DisplayDateStart = currentSoldeEnd.Value.Date;
                dpEndDate.SelectedDate = currentSoldeEnd.Value.Date;
            }

            ConfigureInitialScope(selectedLabel, currentSoldePct);
            UpdatePctChipHighlight();
            UpdateDurationChipHighlight();
            UpdateTabVisuals(showActiveTab: false);

            _isInitializing = false;
            Loaded += async (_, _) => await InitializeAsync();
        }

        private void ConfigureInitialScope(string? selectedLabel, decimal currentSoldePct)
        {
            if (_selectedIds.Length > 0)
            {
                rbSelected.Content = _selectedIds.Length == 1 && !string.IsNullOrWhiteSpace(selectedLabel)
                    ? $"{Strings.solde_scope_selected}: {selectedLabel}"
                    : string.Format(Strings.solde_scope_selected_count_fmt, _selectedIds.Length);
                rbSelected.Visibility = Visibility.Visible;
                rbSelected.IsChecked = true;
                if (currentSoldePct > 0m)
                    txtSoldePct.Text = currentSoldePct.ToString("0.##", CultureInfo.InvariantCulture);
                lblSubtitle.Text = _selectedIds.Length == 1 && !string.IsNullOrWhiteSpace(selectedLabel)
                    ? selectedLabel
                    : string.Format(Strings.solde_scope_selected_count_fmt, _selectedIds.Length);
            }
            else if (_filteredIds.Length > 0)
            {
                rbFiltered.Content = string.Format(Strings.solde_scope_filtered_fmt, _filteredIds.Length);
                rbFiltered.Visibility = Visibility.Visible;
                rbFiltered.IsChecked = true;
            }
            else if (_initialBrandFilter != null && _initialCategoryFilter == null)
            {
                rbBrand.IsChecked = true;
            }
            else
            {
                rbCategory.IsChecked = true;
            }

            if (_filteredIds.Length > 0)
            {
                rbFiltered.Content = string.Format(Strings.solde_scope_filtered_fmt, _filteredIds.Length);
                rbFiltered.Visibility = Visibility.Visible;
            }
        }

        private async Task InitializeAsync()
        {
            await LoadLookupsAsync();
            UpdateLookupEnablement();
            await RefreshPreviewAsync();
            await LoadActiveSoldesAsync();
        }

        private async Task LoadLookupsAsync()
        {
            try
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
            catch { }
        }

        private void UpdateLookupEnablement()
        {
            if (cmbCategory != null) cmbCategory.IsEnabled = rbCategory?.IsChecked == true;
            if (cmbBrand != null) cmbBrand.IsEnabled = rbBrand?.IsChecked == true;
        }

        private void ScopeChanged(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateLookupEnablement();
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
            if (rbCategory.IsChecked != true)
            {
                rbCategory.IsChecked = true;
                UpdateLookupEnablement();
            }
        }

        private void BrandPicker_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (rbBrand.IsChecked != true)
            {
                rbBrand.IsChecked = true;
                UpdateLookupEnablement();
            }
        }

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
                var preview = await SalesService.GetSoldeImpactPreviewAsync(scope, filterVal, ids, pct);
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
            if (_editingActiveId > 0 && rbSelected.IsChecked == true)
                return (SoldeScope.SelectedIds, null, new[] { _editingActiveId });
            if (rbSelected.IsChecked == true && _selectedIds.Length > 0)
                return (SoldeScope.SelectedIds, null, _selectedIds);
            if (rbFiltered.IsChecked == true && _filteredIds.Length > 0)
                return (SoldeScope.SelectedIds, null, _filteredIds);
            if (rbCategory.IsChecked == true)
                return (SoldeScope.Category, cmbCategory.SelectedItem?.ToString(), null);
            if (rbBrand.IsChecked == true)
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

        // ---- Active Soldes Tab ----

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

            btnTabApply.Background = showActiveTab ? Brushes.Transparent : Brushes.White;
            btnTabApply.Foreground = showActiveTab ? new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)) : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

            btnTabActive.Background = showActiveTab ? Brushes.White : Brushes.Transparent;
            btnTabActive.Foreground = showActiveTab ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)) : new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        }

        private async Task LoadActiveSoldesAsync(string? filter = null)
        {
            try
            {
                var items = await SalesService.GetActiveSoldeItemsAsync(filter);
                var uiRows = items.Select(x => new ActiveSoldeRowUI { Item = x }).ToList();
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

        private async void BtnEditActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            var item = row.Item;

            _isInitializing = true;
            _editingActiveId = item.IdArticle;
            _selectedIds = new[] { item.IdArticle };
            rbSelected.Content = $"{Strings.solde_scope_selected}: {item.Designation}";
            rbSelected.Visibility = Visibility.Visible;
            rbSelected.IsChecked = true;
            txtSoldePct.Text = item.SoldePct.ToString("0.##", CultureInfo.InvariantCulture);

            if (item.SoldeEnd.HasValue)
            {
                if (item.SoldeEnd.Value < DateTime.Today)
                    dpEndDate.DisplayDateStart = item.SoldeEnd.Value;
                dpEndDate.SelectedDate = item.SoldeEnd.Value;
            }
            else
            {
                dpEndDate.DisplayDateStart = DateTime.Today;
                dpEndDate.SelectedDate = null;
            }
            lblSubtitle.Text = item.Designation;
            UpdateLookupEnablement();
            UpdatePctChipHighlight();
            UpdateDurationChipHighlight();
            _isInitializing = false;

            UpdateTabVisuals(showActiveTab: false);
            await RefreshPreviewAsync();
        }

        private async void BtnStopActiveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not ActiveSoldeRowUI row) return;
            await SalesService.SetProductSoldeAsync(row.IdArticle, 0m, null);
            HasChanges = true;
            await LoadActiveSoldesAsync(txtActiveSearch.Text);
            await LoadActiveCountBadgeAsync();
        }

        private async Task LoadActiveCountBadgeAsync()
        {
            try
            {
                var all = await SalesService.GetActiveSoldeItemsAsync(null);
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
                BtnClose_Click(sender, e);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (HasChanges)
                DialogResult = true;
            Close();
        }
    }
}
