using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Models;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class ProductPickerDialog : Window
    {
        public event Action<SupplierOrderItem>? ProductSelected;

        private readonly List<SupplierOrderItem> _allProducts = new();
        private readonly ObservableCollection<SupplierOrderItem> _filteredProducts = new();
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };

        public ProductPickerDialog()
        {
            InitializeComponent();

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            dgvProducts.ItemsSource = _filteredProducts;

            _toastTimer.Tick += (s, e) =>
            {
                pnlToast.Visibility = Visibility.Collapsed;
                _toastTimer.Stop();
            };
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadProductsAsync();
            txtSearch.Focus();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private async Task LoadProductsAsync()
        {
            try
            {
                string sql = @"
                    SELECT ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat
                    FROM Stock
                    ORDER BY Designation";

                var dt = await DatabaseService.QueryAsync(sql);
                _allProducts.Clear();

                foreach (DataRow r in dt.Rows)
                {
                    _allProducts.Add(new SupplierOrderItem
                    {
                        ArticleId = Convert.ToInt32(r["ID_Article"]),
                        Reference = r["Reference"]?.ToString() ?? "",
                        CodeBarres = r["Code_barres"]?.ToString() ?? "",
                        Designation = r["Designation"]?.ToString() ?? "",
                        Marque = r["Marque"]?.ToString() ?? "",
                        Category = r["Category"]?.ToString() ?? "",
                        Unit = r["Unit"]?.ToString() ?? "Pcs",
                        CurrentStock = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0,
                        MinStock = r["Stock_Min"] != DBNull.Value ? Convert.ToDecimal(r["Stock_Min"]) : 0,
                        UnitPrice = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0,
                        OrderQty = 1
                    });
                }

                ApplyFilter();
            }
            catch { }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = txtSearch.Text.Trim();
            lblSearchHint.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
            btnClearSearch.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;
            ApplyFilter();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Clear();
            txtSearch.Focus();
        }

        private void Filter_Checked(object sender, RoutedEventArgs e)
        {
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string q = txtSearch?.Text.Trim().ToLower() ?? "";
            bool onlyLowStock = rbFilterLowStock?.IsChecked == true;

            var filtered = _allProducts.Where(p =>
            {
                if (onlyLowStock && (p.CurrentStock > p.MinStock || p.MinStock <= 0))
                    return false;

                if (string.IsNullOrEmpty(q))
                    return true;

                return p.Designation.ToLower().Contains(q) ||
                       p.Reference.ToLower().Contains(q) ||
                       p.CodeBarres.ToLower().Contains(q) ||
                       p.Marque.ToLower().Contains(q);
            }).ToList();

            _filteredProducts.Clear();
            foreach (var item in filtered)
                _filteredProducts.Add(item);

            lblProductCount.Text = $"{_filteredProducts.Count} / {_allProducts.Count}";
            pnlEmpty.Visibility = _filteredProducts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DgvProducts_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgvProducts.SelectedItem is SupplierOrderItem item)
                ChooseItem(item);
        }

        private void DgvProducts_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (dgvProducts.SelectedItem is SupplierOrderItem item)
                {
                    ChooseItem(item);
                    e.Handled = true;
                }
                else if (_filteredProducts.Count > 0)
                {
                    ChooseItem(_filteredProducts[0]);
                    e.Handled = true;
                }
            }
        }

        private void BtnAddRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is SupplierOrderItem item)
                ChooseItem(item);
        }

        private void ChooseItem(SupplierOrderItem item)
        {
            decimal orderQty = (item.MinStock > 0 && item.CurrentStock <= item.MinStock)
                ? Math.Max(1, item.MinStock - item.CurrentStock)
                : 1;

            var clone = new SupplierOrderItem
            {
                ArticleId = item.ArticleId,
                Reference = item.Reference,
                CodeBarres = item.CodeBarres,
                Designation = item.Designation,
                Marque = item.Marque,
                Category = item.Category,
                Unit = item.Unit,
                CurrentStock = item.CurrentStock,
                MinStock = item.MinStock,
                UnitPrice = item.UnitPrice,
                OrderQty = orderQty
            };

            ProductSelected?.Invoke(clone);

            lblToastMessage.Text = $"{clone.Designation} ({orderQty} {clone.UnitDisplay})";
            pnlToast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && txtSearch.IsFocused && _filteredProducts.Count > 0)
            {
                dgvProducts.Focus();
                dgvProducts.SelectedIndex = 0;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && txtSearch.IsFocused && _filteredProducts.Count > 0)
            {
                ChooseItem(_filteredProducts[0]);
                e.Handled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
