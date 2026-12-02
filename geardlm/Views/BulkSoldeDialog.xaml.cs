using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class BulkSoldeDialog : Window
    {
        private readonly int? _selectedArticleId;

        public BulkSoldeDialog(int? selectedArticleId = null, string? selectedName = null, decimal currentSoldePct = 0m)
        {
            _selectedArticleId = selectedArticleId;
            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            if (selectedArticleId.HasValue && selectedArticleId.Value > 0)
            {
                rbSelected.Content = string.IsNullOrWhiteSpace(selectedName)
                    ? Strings.solde_scope_selected
                    : $"{Strings.solde_scope_selected}: {selectedName}";
                rbSelected.Visibility = Visibility.Visible;
                rbSelected.IsChecked = true;
                if (currentSoldePct > 0m)
                    txtSoldePct.Text = currentSoldePct.ToString("0.##", CultureInfo.InvariantCulture);
            }
            else
            {
                rbCategory.IsChecked = true;
            }

            Loaded += async (_, _) => await LoadLookupsAsync();
        }

        private async System.Threading.Tasks.Task LoadLookupsAsync()
        {
            try
            {
                DataTable dtCat = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Category FROM Stock WHERE Category IS NOT NULL AND Category <> '' ORDER BY Category");
                cmbCategory.ItemsSource = dtCat.Rows.Cast<DataRow>()
                    .Select(r => r["Category"]?.ToString()?.Trim() ?? "")
                    .Where(s => s.Length > 0)
                    .ToList();
                if (cmbCategory.Items.Count > 0) cmbCategory.SelectedIndex = 0;

                DataTable dtBrand = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Marque FROM Stock WHERE Marque IS NOT NULL AND Marque <> '' ORDER BY Marque");
                cmbBrand.ItemsSource = dtBrand.Rows.Cast<DataRow>()
                    .Select(r => r["Marque"]?.ToString()?.Trim() ?? "")
                    .Where(s => s.Length > 0)
                    .ToList();
                if (cmbBrand.Items.Count > 0) cmbBrand.SelectedIndex = 0;
            }
            catch { }
        }

        private void ScopeChanged(object sender, RoutedEventArgs e)
        {
            if (cmbCategory != null) cmbCategory.IsEnabled = rbCategory?.IsChecked == true;
            if (cmbBrand != null) cmbBrand.IsEnabled = rbBrand?.IsChecked == true;
        }

        private void QuickChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string pct)
                txtSoldePct.Text = pct;
        }

        private void TxtSoldePct_GotFocus(object sender, RoutedEventArgs e)
        {
            txtSoldePct?.Dispatcher.BeginInvoke(new Action(() => txtSoldePct.SelectAll()));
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

        private void BtnClearDate_Click(object sender, RoutedEventArgs e)
        {
            dpEndDate.SelectedDate = null;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                Close();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private (SoldeScope Scope, string? FilterVal, int[]? Ids) ResolveTarget()
        {
            if (rbSelected.IsChecked == true && _selectedArticleId.HasValue)
                return (SoldeScope.SelectedIds, null, new[] { _selectedArticleId.Value });
            if (rbCategory.IsChecked == true)
                return (SoldeScope.Category, cmbCategory.SelectedItem?.ToString(), null);
            if (rbBrand.IsChecked == true)
                return (SoldeScope.Brand, cmbBrand.SelectedItem?.ToString(), null);
            return (SoldeScope.All, null, null);
        }

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            string raw = (txtSoldePct.Text ?? "").Trim().Replace(',', '.');
            if (!decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal pct) || pct < 0m || pct > 100m)
            {
                MessageBox.Show(Strings.solde_pct_range_err, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtSoldePct.Focus();
                return;
            }

            await ExecuteSoldeUpdateAsync(pct, dpEndDate.SelectedDate);
        }

        private async void BtnClearSolde_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteSoldeUpdateAsync(0m, null);
        }

        private async System.Threading.Tasks.Task ExecuteSoldeUpdateAsync(decimal pct, DateTime? endDate)
        {
            try
            {
                var (scope, filterVal, ids) = ResolveTarget();
                if ((scope == SoldeScope.Category || scope == SoldeScope.Brand) && string.IsNullOrWhiteSpace(filterVal))
                    return;

                int count = await SalesService.ApplyBulkSoldeAsync(scope, filterVal, ids, pct, endDate);
                MessageBox.Show(string.Format(Strings.solde_updated_count_fmt, count), Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
