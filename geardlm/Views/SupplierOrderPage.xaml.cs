using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Models;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class SupplierOrderPage : Page
    {
        public ObservableCollection<SupplierOrderItem> Items { get; set; } = new();

        private readonly int _initialSupplierId;
        private ShopInfo? _shop;
        private string _orderNumber = "";
        private readonly List<FournisseurComboItem> _suppliers = new();
        private SupplierOrderItem? _currentSelectedProduct;
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private bool _isInitialized = false;

        private class FournisseurComboItem
        {
            public int ID { get; set; }
            public string Nom { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Email { get; set; } = "";
            public string NIF { get; set; } = "";
            public string ICE { get; set; } = "";
            public string RC { get; set; } = "";
            public string NIS { get; set; } = "";
            public string Address { get; set; } = "";
            public decimal Credit { get; set; }
        }

        public SupplierOrderPage(int supplierId = 0)
        {
            InitializeComponent();
            _isInitialized = true;
            _initialSupplierId = supplierId;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            _orderNumber = $"BC-{DateTime.Now:yyyyMMdd}-{new Random().Next(100, 999)}";
            txtOrderNo.Text = _orderNumber;
            txtOrderDate.Text = DateTime.Now.ToString("dd/MM/yyyy HH:mm");

            dgvOrderItems.ItemsSource = Items;
            Items.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                {
                    foreach (SupplierOrderItem item in e.NewItems)
                        item.PropertyChanged += (ps, pe) => UpdateTotals();
                }
                UpdateTotals();
            };

            _toastTimer.Tick += (s, e) =>
            {
                pnlToast.Visibility = Visibility.Collapsed;
                _toastTimer.Stop();
            };

            txtOrderNotes.TextChanged += (s, e) =>
            {
                lblNotesHint.Visibility = string.IsNullOrEmpty(txtOrderNotes.Text) ? Visibility.Visible : Visibility.Collapsed;
            };

            ResetPreviewCard();
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _shop = await DatabaseService.GetShopInfoAsync();
                await LoadSuppliersAsync();
                ApplyColumnVisibility();
                UpdateTotals();
                txtProductSearch.Focus();
            }
            catch { }
        }

        #region Column Visibility
        private void ApplyColumnVisibility()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();
                var ps = PrintSettingsManager.GetSettings();

                bool prefBarcode = ps.StockIdentifierColumn == "Barcode" || ps.StockIdentifierColumn == "CodeBarres";
                bool hideRef = hidden.ContainsKey("Stock_Reference");
                bool hideBarcode = hidden.ContainsKey("Stock_CodeBarres");

                if (hideRef && hideBarcode)
                {
                    if (prefBarcode) hideBarcode = false;
                    else hideRef = false;
                }

                colGridBarcode.Visibility = hideBarcode ? Visibility.Collapsed : Visibility.Visible;
                colGridRef.Visibility = hideRef ? Visibility.Collapsed : Visibility.Visible;
                colGridDesignation.Visibility = Visibility.Visible;

                colGridMarque.Visibility = (hidden.ContainsKey("Stock_Marque") || !ps.PrintMarque) ? Visibility.Collapsed : Visibility.Visible;
                colGridCategory.Visibility = (hidden.ContainsKey("Stock_Category") || !ps.PrintCategory) ? Visibility.Collapsed : Visibility.Visible;
                colGridUnit.Visibility = (hidden.ContainsKey("Stock_Unit") || !ps.PrintUnit) ? Visibility.Collapsed : Visibility.Visible;

                colGridCurrentStock.Visibility = hidden.ContainsKey("Stock_Quant") ? Visibility.Collapsed : Visibility.Visible;
                colGridMinStock.Visibility = hidden.ContainsKey("Stock_StockMin") ? Visibility.Collapsed : Visibility.Visible;
                colGridUnitPrice.Visibility = hidden.ContainsKey("Stock_PrixAchat") ? Visibility.Collapsed : Visibility.Visible;
            }
            catch { }
        }
        #endregion

        #region Supplier Management
        private async Task LoadSuppliersAsync()
        {
            try
            {
                DatabaseService.EnsureSupplierSettingsColumns();
                var dt = await DatabaseService.QueryAsync(
                    "SELECT ID_Fournisseurs, Nom, Phone, Email, NIF, ICE, RC, NIS, Address, Credit FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom");

                _suppliers.Clear();
                foreach (DataRow r in dt.Rows)
                {
                    _suppliers.Add(new FournisseurComboItem
                    {
                        ID = Convert.ToInt32(r["ID_Fournisseurs"]),
                        Nom = r["Nom"]?.ToString() ?? "",
                        Phone = r["Phone"]?.ToString() ?? "",
                        Email = dt.Columns.Contains("Email") && r["Email"] != DBNull.Value ? r["Email"].ToString() ?? "" : "",
                        NIF = dt.Columns.Contains("NIF") && r["NIF"] != DBNull.Value ? r["NIF"].ToString() ?? "" : "",
                        ICE = dt.Columns.Contains("ICE") && r["ICE"] != DBNull.Value ? r["ICE"].ToString() ?? "" : "",
                        RC = dt.Columns.Contains("RC") && r["RC"] != DBNull.Value ? r["RC"].ToString() ?? "" : "",
                        NIS = dt.Columns.Contains("NIS") && r["NIS"] != DBNull.Value ? r["NIS"].ToString() ?? "" : "",
                        Address = dt.Columns.Contains("Address") && r["Address"] != DBNull.Value ? r["Address"].ToString() ?? "" : "",
                        Credit = dt.Columns.Contains("Credit") && r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0
                    });
                }

                cmbSupplier.ItemsSource = _suppliers;

                if (_initialSupplierId > 0)
                {
                    var found = _suppliers.FirstOrDefault(x => x.ID == _initialSupplierId);
                    if (found != null)
                        cmbSupplier.SelectedItem = found;
                }
                else if (_suppliers.Count > 0)
                {
                    cmbSupplier.SelectedIndex = 0;
                }
            }
            catch { }
        }

        private void CmbSupplier_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;

            if (cmbSupplier.SelectedItem is FournisseurComboItem s)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(s.Phone)) parts.Add("📞 " + s.Phone);
                if (!string.IsNullOrWhiteSpace(s.Email)) parts.Add("✉️ " + s.Email);
                if (s.Credit > 0) parts.Add($"💳 Solde: {s.Credit:N2} DA");

                txtSupplierContact.Text = parts.Count > 0 ? string.Join("   •   ", parts) : "Aucun contact enregistré";

                var taxParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(s.Address)) taxParts.Add("📍 " + s.Address);
                if (!string.IsNullOrWhiteSpace(s.NIF)) taxParts.Add("NIF: " + s.NIF);
                if (!string.IsNullOrWhiteSpace(s.ICE)) taxParts.Add("ICE: " + s.ICE);

                txtSupplierAddress.Text = string.Join("   |   ", taxParts);
                txtSupplierAddress.Visibility = taxParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                pnlSupplierDetails.Visibility = Visibility.Visible;
            }
            else
            {
                txtSupplierContact.Text = "";
                txtSupplierAddress.Text = "";
                pnlSupplierDetails.Visibility = Visibility.Collapsed;
            }
        }

        private void CmbSupplier_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                cmbSupplier.IsDropDownOpen = false;
                txtProductSearch.Focus();
                txtProductSearch.SelectAll();
                e.Handled = true;
            }
        }
        #endregion

        #region Auto-Add Low Stock
        private async void BtnAddLowStock_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string sql = @"
                    SELECT ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat
                    FROM Stock
                    WHERE Quant <= Stock_Min AND Stock_Min > 0
                    ORDER BY Designation";

                var dt = await DatabaseService.QueryAsync(sql);
                if (dt.Rows.Count == 0)
                {
                    MessageBox.Show(Strings.supplier_order_no_low_stock, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                int addedCount = 0;
                foreach (DataRow r in dt.Rows)
                {
                    int artId = Convert.ToInt32(r["ID_Article"]);
                    if (Items.Any(x => x.ArticleId == artId)) continue;

                    decimal currentStock = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0;
                    decimal minStock = r["Stock_Min"] != DBNull.Value ? Convert.ToDecimal(r["Stock_Min"]) : 0;
                    decimal purchasePrice = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0;

                    decimal suggestedOrderQty = Math.Max(1, minStock - currentStock);

                    var item = new SupplierOrderItem
                    {
                        ArticleId = artId,
                        Reference = r["Reference"]?.ToString() ?? "",
                        CodeBarres = r["Code_barres"]?.ToString() ?? "",
                        Designation = r["Designation"]?.ToString() ?? "",
                        Marque = r["Marque"]?.ToString() ?? "",
                        Category = r["Category"]?.ToString() ?? "",
                        Unit = r["Unit"]?.ToString() ?? "Pcs",
                        CurrentStock = currentStock,
                        MinStock = minStock,
                        OrderQty = suggestedOrderQty,
                        UnitPrice = purchasePrice
                    };
                    item.PropertyChanged += (ps, pe) => UpdateTotals();
                    Items.Add(item);
                    addedCount++;
                }

                UpdateTotals();
                ShowToast(string.Format(Strings.supplier_order_low_stock_added, addedCount));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Product Search & Autocomplete
        private async void TxtProductSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized) return;

            string raw = txtProductSearch.Text.Trim();
            lblSearchHint.Visibility = string.IsNullOrEmpty(raw) ? Visibility.Visible : Visibility.Collapsed;
            btnClearProductSearch.Visibility = string.IsNullOrEmpty(raw) ? Visibility.Collapsed : Visibility.Visible;

            string q = raw;
            decimal multiplier = 1;
            if (raw.Contains('*'))
            {
                var parts = raw.Split('*');
                if (parts.Length == 2)
                {
                    if (decimal.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out decimal m1) && m1 > 0)
                    {
                        multiplier = m1;
                        q = parts[1].Trim();
                    }
                    else if (decimal.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out decimal m2) && m2 > 0)
                    {
                        multiplier = m2;
                        q = parts[0].Trim();
                    }
                }
            }

            if (multiplier > 1 && txtOrderQty != null)
            {
                txtOrderQty.Text = multiplier.ToString("0.##");
            }

            if (q.Length < 2)
            {
                popProductSearch.IsOpen = false;
                return;
            }

            try
            {
                string sql = @"
                    SELECT FIRST 20 ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat
                    FROM Stock
                    WHERE (LOWER(Reference) LIKE @q OR LOWER(Code_barres) LIKE @q OR LOWER(Designation) LIKE @q)
                    ORDER BY Designation";

                var dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@q", $"%{q.ToLower()}%") });
                var list = new List<SupplierOrderItem>();
                foreach (DataRow r in dt.Rows)
                {
                    list.Add(new SupplierOrderItem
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
                        UnitPrice = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0
                    });
                }

                lstProductResults.ItemsSource = list;
                if (list.Count > 0)
                {
                    lstProductResults.SelectedIndex = 0;
                    popProductSearch.IsOpen = true;
                }
                else
                {
                    popProductSearch.IsOpen = false;
                }
            }
            catch { }
        }

        private void BtnClearProductSearch_Click(object sender, RoutedEventArgs e)
        {
            txtProductSearch.Clear();
            popProductSearch.IsOpen = false;
            ResetPreviewCard();
            txtProductSearch.Focus();
        }

        private async void TxtProductSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
                {
                    int newIdx = lstProductResults.SelectedIndex + 1;
                    if (newIdx >= lstProductResults.Items.Count)
                        newIdx = 0; // Wrap to first
                    lstProductResults.SelectedIndex = newIdx;
                    lstProductResults.ScrollIntoView(lstProductResults.SelectedItem);
                    e.Handled = true;
                    return;
                }
                else if (dgvOrderItems.Items.Count > 0)
                {
                    FocusDataGridRow(0);
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.Up)
            {
                if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
                {
                    int newIdx = lstProductResults.SelectedIndex - 1;
                    if (newIdx < 0)
                        newIdx = lstProductResults.Items.Count - 1; // Wrap to last
                    lstProductResults.SelectedIndex = newIdx;
                    lstProductResults.ScrollIntoView(lstProductResults.SelectedItem);
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.PageDown)
            {
                if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
                {
                    int newIdx = Math.Min(lstProductResults.SelectedIndex + 5, lstProductResults.Items.Count - 1);
                    lstProductResults.SelectedIndex = newIdx;
                    lstProductResults.ScrollIntoView(lstProductResults.SelectedItem);
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.PageUp)
            {
                if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
                {
                    int newIdx = Math.Max(lstProductResults.SelectedIndex - 5, 0);
                    lstProductResults.SelectedIndex = newIdx;
                    lstProductResults.ScrollIntoView(lstProductResults.SelectedItem);
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.Enter)
            {
                await HandleProductSearchEnterAsync();
                e.Handled = true;
                return;
            }
            else if (e.Key == Key.Tab && popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
            {
                if (lstProductResults.SelectedIndex >= 0 && lstProductResults.SelectedItem is SupplierOrderItem selected)
                {
                    popProductSearch.IsOpen = false;
                    await SetProductPreviewAsync(selected);
                }
                txtOrderQty.Focus();
                txtOrderQty.SelectAll();
                e.Handled = true;
                return;
            }
            else if (e.Key == Key.Escape)
            {
                if (popProductSearch.IsOpen)
                {
                    popProductSearch.IsOpen = false;
                    e.Handled = true;
                    return;
                }
                else if (!string.IsNullOrEmpty(txtProductSearch.Text))
                {
                    txtProductSearch.Clear();
                    ResetPreviewCard();
                    e.Handled = true;
                    return;
                }
            }
        }

        private async Task HandleProductSearchEnterAsync()
        {
            string raw = txtProductSearch.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                if (_currentSelectedProduct != null)
                {
                    txtOrderQty.Focus();
                    txtOrderQty.SelectAll();
                }
                return;
            }

            // 1. Check for multiplier syntax: "qty*query" or "query*qty"
            decimal multiplier = 1;
            string query = raw;
            if (raw.Contains('*'))
            {
                var parts = raw.Split('*');
                if (parts.Length == 2)
                {
                    if (decimal.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out decimal m1) && m1 > 0)
                    {
                        multiplier = m1;
                        query = parts[1].Trim();
                    }
                    else if (decimal.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out decimal m2) && m2 > 0)
                    {
                        multiplier = m2;
                        query = parts[0].Trim();
                    }
                }
            }

            // 2. Exact match check (Barcode scanner or direct Reference)
            var exactProduct = await FindExactProductAsync(query);
            if (exactProduct != null)
            {
                popProductSearch.IsOpen = false;
                exactProduct.OrderQty = multiplier;
                AddProductDirectly(exactProduct, multiplier);
                return;
            }

            // 3. Autocomplete popup items
            if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
            {
                var selected = (lstProductResults.SelectedItem as SupplierOrderItem)
                            ?? (lstProductResults.Items[0] as SupplierOrderItem);
                if (selected != null)
                {
                    popProductSearch.IsOpen = false;
                    await SetProductPreviewAsync(selected);
                    if (multiplier > 1)
                    {
                        txtOrderQty.Text = multiplier.ToString("0.##");
                    }
                    txtOrderQty.Focus();
                    txtOrderQty.SelectAll();
                    return;
                }
            }
            else if (_currentSelectedProduct != null)
            {
                if (multiplier > 1)
                {
                    txtOrderQty.Text = multiplier.ToString("0.##");
                }
                txtOrderQty.Focus();
                txtOrderQty.SelectAll();
            }
        }

        private async void LstProductResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (lstProductResults.SelectedItem is SupplierOrderItem selected)
            {
                await SetProductPreviewAsync(selected);
            }
        }

        private async void LstProductResults_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (lstProductResults.SelectedItem is SupplierOrderItem selected)
                {
                    popProductSearch.IsOpen = false;
                    await SetProductPreviewAsync(selected);
                    txtOrderQty.Focus();
                    txtOrderQty.SelectAll();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                popProductSearch.IsOpen = false;
                txtProductSearch.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Up && lstProductResults.SelectedIndex == 0)
            {
                popProductSearch.IsOpen = false;
                txtProductSearch.Focus();
                txtProductSearch.CaretIndex = txtProductSearch.Text.Length;
                e.Handled = true;
            }
        }

        private async Task<SupplierOrderItem?> FindExactProductAsync(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            try
            {
                string sql = @"
                    SELECT FIRST 1 ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat
                    FROM Stock
                    WHERE (Code_barres = @code OR Reference = @code)
                    ORDER BY Designation";
                var dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@code", code) });
                if (dt.Rows.Count > 0)
                {
                    DataRow r = dt.Rows[0];
                    return new SupplierOrderItem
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
                        UnitPrice = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0
                    };
                }
            }
            catch { }
            return null;
        }

        private void AddProductDirectly(SupplierOrderItem item, decimal qty)
        {
            if (qty <= 0) qty = 1;
            var existing = Items.FirstOrDefault(x => (x.ArticleId > 0 && x.ArticleId == item.ArticleId) ||
                                                    (!string.IsNullOrWhiteSpace(x.Reference) && x.Reference.Equals(item.Reference, StringComparison.OrdinalIgnoreCase)));
            if (existing != null)
            {
                existing.OrderQty += qty;
            }
            else
            {
                item.OrderQty = qty;
                item.PropertyChanged += (ps, pe) => UpdateTotals();
                Items.Add(item);
            }

            ShowToast(string.Format(Strings.supplier_order_item_added, item.Designation));
            txtProductSearch.Clear();
            ResetPreviewCard();
            UpdateTotals();
            txtProductSearch.Focus();
        }

        private void TxtOrderQty_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                txtUnitPrice.Focus();
                txtUnitPrice.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                txtProductSearch.Focus();
                txtProductSearch.SelectAll();
                e.Handled = true;
            }
        }

        private void TxtUnitPrice_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BtnAddProduct_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                txtOrderQty.Focus();
                txtOrderQty.SelectAll();
                e.Handled = true;
            }
        }
        #endregion

        #region Product Preview Card
        private async Task SetProductPreviewAsync(SupplierOrderItem product)
        {
            _currentSelectedProduct = product;

            lblPreviewDesignation.Text = product.Designation;
            lblPreviewCategory.Text = !string.IsNullOrEmpty(product.Category) ? product.Category : "Sans catégorie";
            lblPreviewRef.Text = "Réf: " + (!string.IsNullOrEmpty(product.Reference) ? product.Reference : "-");
            lblPreviewBarcode.Text = "Code: " + (!string.IsNullOrEmpty(product.CodeBarres) ? product.CodeBarres : "-");
            lblPreviewMarque.Text = "Marque: " + (!string.IsNullOrEmpty(product.Marque) ? product.Marque : "-");

            lblPreviewCurrentStock.Text = UnitHelper.FormatQuantity(product.CurrentStock, product.Unit);
            lblPreviewMinStock.Text = UnitHelper.FormatQuantity(product.MinStock, product.Unit);

            bool isLow = product.MinStock > 0 && product.CurrentStock <= product.MinStock;
            bool isOut = product.CurrentStock <= 0;

            if (isOut)
            {
                bdPreviewStockBadge.Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                lblPreviewStockStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
                lblPreviewStockStatus.Text = "Rupture";
            }
            else if (isLow)
            {
                bdPreviewStockBadge.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF7, 0xED));
                lblPreviewStockStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0x58, 0x0C));
                lblPreviewStockStatus.Text = "Stock Bas";
            }
            else
            {
                bdPreviewStockBadge.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5));
                lblPreviewStockStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57));
                lblPreviewStockStatus.Text = "Normal";
            }

            decimal suggestedQty = isLow ? Math.Max(1, product.MinStock - product.CurrentStock) : (product.OrderQty > 0 ? product.OrderQty : 1);
            txtOrderQty.Text = suggestedQty.ToString("0.##");
            txtUnitPrice.Text = product.UnitPrice.ToString("0.##");

            UpdatePreviewLineTotal();

            // Load Image
            if (product.ArticleId > 0)
            {
                byte[]? imgBytes = product.ImageData ?? await LoadProductImageAsync(product.ArticleId);
                product.ImageData = imgBytes;
                if (imgBytes != null && imgBytes.Length > 0)
                {
                    imgProductPreview.Source = LoadImageFromBytes(imgBytes);
                    imgProductPreview.Visibility = Visibility.Visible;
                    icoNoImage.Visibility = Visibility.Collapsed;
                }
                else
                {
                    imgProductPreview.Source = null;
                    imgProductPreview.Visibility = Visibility.Collapsed;
                    icoNoImage.Visibility = Visibility.Visible;
                }
            }
            else
            {
                imgProductPreview.Source = null;
                imgProductPreview.Visibility = Visibility.Collapsed;
                icoNoImage.Visibility = Visibility.Visible;
            }
        }

        private void ResetPreviewCard()
        {
            _currentSelectedProduct = null;
            lblPreviewDesignation.Text = Strings.supplier_order_select_product;
            lblPreviewCategory.Text = Strings.supplier_order_empty_order_hint;
            lblPreviewRef.Text = "Réf: -";
            lblPreviewBarcode.Text = "Code: -";
            lblPreviewMarque.Text = "Marque: -";
            lblPreviewCurrentStock.Text = "0";
            lblPreviewMinStock.Text = "0";
            bdPreviewStockBadge.Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
            lblPreviewStockStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            lblPreviewStockStatus.Text = "-";
            txtOrderQty.Text = "1";
            txtUnitPrice.Text = "0";
            lblPreviewLineTotal.Text = "0.00 DA";
            imgProductPreview.Source = null;
            imgProductPreview.Visibility = Visibility.Collapsed;
            icoNoImage.Visibility = Visibility.Visible;
        }

        private void BtnClearPreview_Click(object sender, RoutedEventArgs e)
        {
            ResetPreviewCard();
            txtProductSearch.Clear();
            txtProductSearch.Focus();
        }

        private void Inputs_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePreviewLineTotal();
        }

        private void UpdatePreviewLineTotal()
        {
            if (lblPreviewLineTotal == null || txtOrderQty == null || txtUnitPrice == null) return;

            decimal.TryParse(txtOrderQty.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal qty);
            if (qty <= 0) decimal.TryParse(txtOrderQty.Text.Trim(), out qty);

            decimal.TryParse(txtUnitPrice.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal price);
            if (price <= 0) decimal.TryParse(txtUnitPrice.Text.Trim(), out price);

            decimal total = Math.Max(0, qty) * Math.Max(0, price);
            lblPreviewLineTotal.Text = $"{total:N2} DA";
        }

        private void Input_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BtnAddProduct_Click(sender, e);
                e.Handled = true;
            }
        }

        private void BtnAddProduct_Click(object sender, RoutedEventArgs e)
        {
            SupplierOrderItem? item = _currentSelectedProduct;

            if (item == null)
            {
                string q = txtProductSearch.Text.Trim();
                if (string.IsNullOrEmpty(q)) return;

                item = new SupplierOrderItem
                {
                    Designation = q,
                    Reference = q
                };
            }

            decimal.TryParse(txtOrderQty.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal qty);
            if (qty <= 0) decimal.TryParse(txtOrderQty.Text.Trim(), out qty);
            if (qty <= 0) qty = 1;

            decimal.TryParse(txtUnitPrice.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal price);
            if (price <= 0) decimal.TryParse(txtUnitPrice.Text.Trim(), out price);
            if (price < 0) price = 0;

            var existing = Items.FirstOrDefault(x => (x.ArticleId > 0 && x.ArticleId == item.ArticleId) ||
                                                    (!string.IsNullOrWhiteSpace(x.Reference) && x.Reference.Equals(item.Reference, StringComparison.OrdinalIgnoreCase)));
            if (existing != null)
            {
                existing.OrderQty += qty;
                if (price > 0) existing.UnitPrice = price;
            }
            else
            {
                var newItem = new SupplierOrderItem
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
                    OrderQty = qty,
                    UnitPrice = price,
                    ImageData = item.ImageData
                };
                newItem.PropertyChanged += (ps, pe) => UpdateTotals();
                Items.Add(newItem);
            }

            ShowToast(string.Format(Strings.supplier_order_item_added, item.Designation));
            txtProductSearch.Clear();
            ResetPreviewCard();
            UpdateTotals();
            txtProductSearch.Focus();
        }
        #endregion

        #region Order Table Operations
        private void BtnClearOrder_Click(object sender, RoutedEventArgs e)
        {
            if (Items.Count == 0) return;

            var res = MessageBox.Show(Strings.supplier_order_clear_confirm, Strings.dialog_delete, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes)
            {
                Items.Clear();
                ResetPreviewCard();
                UpdateTotals();
            }
        }

        private async void DgvOrderItems_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (dgvOrderItems.SelectedItem is SupplierOrderItem item)
            {
                await SetProductPreviewAsync(item);
            }
        }

        private void DgvOrderItems_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is SupplierOrderItem item)
            {
                if (item.IsLowStock)
                {
                    e.Row.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xEA, 0x58, 0x0C));
                    e.Row.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C));
                    e.Row.BorderThickness = new Thickness(2, 0, 0, 0);
                }
                else
                {
                    e.Row.Background = Brushes.Transparent;
                    e.Row.BorderThickness = new Thickness(0);
                }
            }
        }

        private void FocusDataGridRow(int index = -1)
        {
            if (dgvOrderItems.Items.Count == 0) return;

            if (index < 0)
                index = dgvOrderItems.SelectedIndex >= 0 ? dgvOrderItems.SelectedIndex : 0;

            index = Math.Clamp(index, 0, dgvOrderItems.Items.Count - 1);
            dgvOrderItems.SelectedIndex = index;
            var item = dgvOrderItems.Items[index];
            dgvOrderItems.ScrollIntoView(item);

            if (dgvOrderItems.Columns.Count > 0)
            {
                dgvOrderItems.CurrentCell = new DataGridCellInfo(item, dgvOrderItems.Columns[0]);
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                dgvOrderItems.UpdateLayout();
                var row = (DataGridRow)dgvOrderItems.ItemContainerGenerator.ContainerFromIndex(index);
                if (row != null)
                {
                    row.Focusable = true;
                    row.IsSelected = true;
                    row.Focus();
                    Keyboard.Focus(row);
                }
                else
                {
                    dgvOrderItems.Focus();
                }
            }));
        }

        private void DgvOrderItems_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (dgvOrderItems.SelectedItem is SupplierOrderItem selected)
            {
                if (e.Key == Key.Delete || e.Key == Key.Back)
                {
                    int idx = dgvOrderItems.SelectedIndex;
                    Items.Remove(selected);
                    UpdateTotals();
                    if (Items.Count > 0)
                    {
                        int nextIdx = Math.Min(idx, Items.Count - 1);
                        FocusDataGridRow(nextIdx);
                    }
                    else
                    {
                        txtProductSearch.Focus();
                        txtProductSearch.SelectAll();
                    }
                    e.Handled = true;
                }
                else if (e.Key == Key.Add || e.Key == Key.OemPlus)
                {
                    decimal step = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control ? 10 : 1;
                    selected.OrderQty += step;
                    UpdateTotals();
                    e.Handled = true;
                }
                else if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
                {
                    decimal step = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control ? 10 : 1;
                    if (selected.OrderQty > step)
                        selected.OrderQty -= step;
                    else
                        selected.OrderQty = 1;
                    UpdateTotals();
                    e.Handled = true;
                }
                else if (e.Key == Key.F4 || e.Key == Key.Escape)
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
                    e.Handled = true;
                }
            }
        }

        private void BtnDeleteItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is SupplierOrderItem item)
            {
                Items.Remove(item);
                UpdateTotals();
            }
        }
        #endregion

        #region Totals & Toast
        private void UpdateTotals()
        {
            if (!_isInitialized) return;

            int count = Items.Count;
            decimal totalQty = Items.Sum(x => x.OrderQty);
            decimal totalEstimated = Items.Sum(x => x.TotalEstimated);

            lblItemsCount.Text = count.ToString();
            lblHeaderItemsCount.Text = $"{count} {(count > 1 ? "articles" : "article")}";
            lblTotalQty.Text = totalQty.ToString("N0");
            lblTotalEstimated.Text = $"{totalEstimated:N2} DA";

            pnlEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowToast(string message)
        {
            lblToastMessage.Text = message;
            pnlToast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        #endregion

        #region PDF & Unified Send Order (WhatsApp + Email)
        private SupplierOrderReport BuildReport()
        {
            var rep = new SupplierOrderReport(_shop ?? new ShopInfo())
            {
                OrderNo = _orderNumber,
                OrderDate = DateTime.Now,
                Notes = txtOrderNotes.Text.Trim(),
                Items = Items.ToList()
            };

            if (cmbSupplier.SelectedItem is FournisseurComboItem s)
            {
                rep.SupplierName = s.Nom;
                rep.SupplierPhone = s.Phone;
                rep.SupplierEmail = s.Email;
                rep.SupplierNIF = s.NIF;
                rep.SupplierICE = s.ICE;
                rep.SupplierRC = s.RC;
                rep.SupplierNIS = s.NIS;
                rep.SupplierAddress = s.Address;
            }

            return rep;
        }

        private async void BtnPreviewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (Items.Count == 0)
            {
                MessageBox.Show(Strings.supplier_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var report = BuildReport();
                string? pdfPath = await InvoiceDeliveryService.GenerateSupplierOrderPdfAsync(report);
                if (!string.IsNullOrEmpty(pdfPath) && File.Exists(pdfPath))
                {
                    var viewer = new PdfViewerWindow(pdfPath, $"{Strings.supplier_order_title} - #{_orderNumber}");
                    viewer.Owner = Window.GetWindow(this);
                    viewer.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // UNIFIED SEND ORDER: Opens SendSupplierDocDialog (handles WhatsApp & Email cleanly in one place)
        private async void BtnSendOrder_Click(object sender, RoutedEventArgs e)
        {
            if (Items.Count == 0)
            {
                MessageBox.Show(Strings.supplier_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var report = BuildReport();
                string? pdfPath = await InvoiceDeliveryService.GenerateSupplierOrderPdfAsync(report);

                var s = cmbSupplier.SelectedItem as FournisseurComboItem;
                var dlg = new SendSupplierDocDialog(
                    supplierId: s?.ID ?? 0,
                    supplierName: s?.Nom ?? "",
                    phone: s?.Phone ?? "",
                    email: s?.Email ?? "",
                    totalCredit: Items.Sum(x => x.TotalEstimated),
                    versement: 0,
                    debt: Items.Sum(x => x.TotalEstimated),
                    pdfPath: pdfPath,
                    docNo: _orderNumber,
                    docType: SendSupplierDocDialog.SupplierDocType.PurchaseOrder,
                    itemsCount: Items.Count)
                {
                    Owner = Window.GetWindow(this)
                };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Image Helpers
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

        private static BitmapImage? LoadImageFromBytes(byte[] data)
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = new MemoryStream(data);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 140;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch { return null; }
        }
        #endregion

        #region Keyboard Structure & Page Navigation
        private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // F2: Focus Supplier ComboBox and open dropdown
            if (e.Key == Key.F2)
            {
                cmbSupplier.Focus();
                cmbSupplier.IsDropDownOpen = true;
                e.Handled = true;
            }
            // F1 or F3: Focus Search Box
            else if (e.Key == Key.F1 || e.Key == Key.F3)
            {
                txtProductSearch.Focus();
                txtProductSearch.SelectAll();
                e.Handled = true;
            }
            // F4: Switch focus between search/inputs and order table
            else if (e.Key == Key.F4)
            {
                if (dgvOrderItems.IsKeyboardFocusWithin)
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
                }
                else
                {
                    if (dgvOrderItems.Items.Count > 0)
                    {
                        FocusDataGridRow();
                    }
                    else
                    {
                        txtProductSearch.Focus();
                        txtProductSearch.SelectAll();
                    }
                }
                e.Handled = true;
            }
            // Delete or Back: delete selected row when not typing inside an input
            else if (e.Key == Key.Delete || e.Key == Key.Back)
            {
                bool isTyping = txtProductSearch.IsFocused ||
                                txtOrderQty.IsFocused ||
                                txtUnitPrice.IsFocused ||
                                txtOrderNotes.IsFocused ||
                                cmbSupplier.IsFocused;

                if (!isTyping && dgvOrderItems.SelectedItem is SupplierOrderItem itemToDelete)
                {
                    int idx = dgvOrderItems.SelectedIndex;
                    Items.Remove(itemToDelete);
                    UpdateTotals();
                    if (Items.Count > 0)
                    {
                        int nextIdx = Math.Min(idx, Items.Count - 1);
                        FocusDataGridRow(nextIdx);
                    }
                    else
                    {
                        txtProductSearch.Focus();
                        txtProductSearch.SelectAll();
                    }
                    e.Handled = true;
                }
            }
            // F5 or Ctrl+P: Preview PDF
            else if (e.Key == Key.F5 || (e.Key == Key.P && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control))
            {
                BtnPreviewPdf_Click(sender, e);
                e.Handled = true;
            }
            // F12 or Ctrl+S: Unified Send Order
            else if (e.Key == Key.F12 || (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control))
            {
                BtnSendOrder_Click(sender, e);
                e.Handled = true;
            }
            // F8 or Alt+L: Auto-add low stock
            else if (e.Key == Key.F8 || (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt))
            {
                BtnAddLowStock_Click(sender, e);
                e.Handled = true;
            }
            // ESC: Smart context escape
            else if (e.Key == Key.Escape)
            {
                if (popProductSearch.IsOpen)
                {
                    popProductSearch.IsOpen = false;
                    e.Handled = true;
                }
                else if (!string.IsNullOrEmpty(txtProductSearch.Text))
                {
                    txtProductSearch.Clear();
                    ResetPreviewCard();
                    txtProductSearch.Focus();
                    e.Handled = true;
                }
                else if (_currentSelectedProduct != null)
                {
                    ResetPreviewCard();
                    txtProductSearch.Focus();
                    e.Handled = true;
                }
                else if (dgvOrderItems.IsKeyboardFocusWithin)
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
                    e.Handled = true;
                }
            }
        }
        #endregion
    }
}
