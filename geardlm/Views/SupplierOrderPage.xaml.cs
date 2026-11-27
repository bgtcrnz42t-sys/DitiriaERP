using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class SupplierOrderPage : Page, IRefreshableTab
    {
        public ObservableCollection<SupplierOrderItem> Items { get; set; } = new();

        private readonly int _initialSupplierId;
        private int _currentOrderId = 0;
        private string _orderNumber = "";
        private DateTime _orderDate = DateTime.Now;
        private string _orderStatus = "Draft";
        private string _convertedInvoiceNo = "";
        private List<SupplierLookupItem> _suppliers = new();
        private SupplierOrderItem? _currentSelectedProduct;
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
        private bool _isInitialized = false;
        private int _searchVersion = 0;
        private bool _hasNavigatedSearchResults = false;

        private int? ActiveFilterSupplierId =>
            (btnFilterSupplier?.IsChecked == true && cmbSupplier.SelectedItem is SupplierLookupItem s && s.ID > 0)
                ? s.ID
                : null;

        private bool EffectiveHidePrices =>
            !SupplierOrderUiHelper.CanViewPurchasePrices() || (chkHidePrices?.IsChecked == true);

        public SupplierOrderPage(int supplierId = 0)
        {
            InitializeComponent();
            _isInitialized = true;
            _initialSupplierId = supplierId;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            ResetNewOrderState(clearItems: false);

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
                await LoadSuppliersAsync();
                ApplyColumnVisibility();
                UpdateTotals();
                txtProductSearch.Focus();
            }
            catch { }
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded) return;
            try
            {
                await LoadSuppliersAsync();
            }
            catch { }
        }

        public void FocusDefaultElement()
        {
            if (txtProductSearch != null)
            {
                txtProductSearch.Focus();
                Keyboard.Focus(txtProductSearch);
            }
            else
            {
                Focusable = true;
                Focus();
            }
        }

        private void ResetNewOrderState(bool clearItems = true)
        {
            _currentOrderId = 0;
            _orderNumber = SupplierOrderService.GenerateOrderNumber();
            _orderDate = DateTime.Now;
            _orderStatus = "Draft";
            _convertedInvoiceNo = "";

            if (clearItems) Items.Clear();
            txtOrderNo.Text = _orderNumber;
            txtOrderDate.Text = _orderDate.ToString("dd/MM/yyyy HH:mm");
            txtOrderNotes.Text = "";
            if (chkHidePrices != null && SupplierOrderUiHelper.CanViewPurchasePrices())
                chkHidePrices.IsChecked = false;

            lblSaveOrderBtn.Text = Strings.supplier_order_save_btn;
            SupplierOrderUiHelper.UpdateStatusBadge(brdOrderStatus, lblOrderStatus, _orderStatus);
            ApplyColumnVisibility();
            UpdateTotals();
        }

        private void ApplyColumnVisibility()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();
                SupplierOrderUiHelper.ApplyColumnVisibilityAndPriceProtection(
                    hidden,
                    chkHidePrices?.IsChecked == true,
                    colGridBarcode, colGridRef, colGridDesignation,
                    colGridMarque, colGridCategory, colGridUnit,
                    colGridCurrentStock, colGridMinStock, colGridUnitPrice, colGridTotal,
                    pnlPreviewPrice, pnlPreviewTotal, pnlFooterTotalSep, pnlFooterTotalBox,
                    chkHidePrices);
            }
            catch { }
        }

        private void ChkHidePrices_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            ApplyColumnVisibility();
        }

        #region Supplier Management & Filter Toggle
        private async Task LoadSuppliersAsync()
        {
            try
            {
                _suppliers = await SupplierOrderService.LoadSuppliersAsync();
                cmbSupplier.ItemsSource = _suppliers;

                if (_initialSupplierId > 0)
                {
                    var found = _suppliers.FirstOrDefault(x => x.ID == _initialSupplierId);
                    if (found != null) cmbSupplier.SelectedItem = found;
                }
                else if (cmbSupplier.SelectedItem == null && _suppliers.Count > 0)
                {
                    cmbSupplier.SelectedIndex = 0;
                }
            }
            catch { }
        }

        private void CmbSupplier_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;

            if (cmbSupplier.SelectedItem is SupplierLookupItem s)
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

                if (btnFilterSupplier?.IsChecked == true)
                    _ = RefreshSearchResultsAsync(txtProductSearch.Text.Trim(), showEmptySupplierNotice: false);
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

        private async void BtnFilterSupplier_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            if (btnFilterSupplier.IsChecked == true)
            {
                if (cmbSupplier.SelectedItem is not SupplierLookupItem s || s.ID <= 0)
                {
                    btnFilterSupplier.IsChecked = false;
                    MessageBox.Show(Strings.supplier_order_save_select_supplier, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                txtProductSearch.Focus();
                await RefreshSearchResultsAsync(txtProductSearch.Text.Trim(), showEmptySupplierNotice: true);
            }
            else
            {
                string raw = txtProductSearch.Text.Trim();
                if (raw.Length < 2)
                    popProductSearch.IsOpen = false;
                else
                    await RefreshSearchResultsAsync(raw, showEmptySupplierNotice: false);
            }
        }
        #endregion

        #region Auto-Add Low Stock
        private async void BtnAddLowStock_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int addedCount = await SupplierOrderUiHelper.AddLowStockItemsAsync(
                    Items,
                    ActiveFilterSupplierId,
                    item => item.PropertyChanged += (ps, pe) => UpdateTotals());

                if (addedCount < 0)
                {
                    string msg = ActiveFilterSupplierId.HasValue
                        ? Strings.supplier_order_no_supplier_products
                        : Strings.supplier_order_no_low_stock;
                    MessageBox.Show(msg, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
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
        private async void TxtProductSearch_GotFocus(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            if (ActiveFilterSupplierId.HasValue && string.IsNullOrWhiteSpace(txtProductSearch.Text))
            {
                await RefreshSearchResultsAsync("", showEmptySupplierNotice: false);
            }
        }

        private async void TxtProductSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized) return;
            _hasNavigatedSearchResults = false;

            string raw = txtProductSearch.Text.Trim();
            lblSearchHint.Visibility = string.IsNullOrEmpty(raw) ? Visibility.Visible : Visibility.Collapsed;
            btnClearProductSearch.Visibility = string.IsNullOrEmpty(raw) ? Visibility.Collapsed : Visibility.Visible;

            var (multiplier, q) = SupplierOrderKeyboardHelper.ParseMultiplierQuery(raw);
            if (multiplier > 1 && txtOrderQty != null)
                txtOrderQty.Text = multiplier.ToString("0.##");

            if (q.Length < 2 && !(ActiveFilterSupplierId.HasValue && q.Length == 0))
            {
                if (!ActiveFilterSupplierId.HasValue || q.Length == 1)
                    popProductSearch.IsOpen = false;
                return;
            }

            await RefreshSearchResultsAsync(q, showEmptySupplierNotice: false);
        }

        private async Task RefreshSearchResultsAsync(string q, bool showEmptySupplierNotice)
        {
            int version = ++_searchVersion;
            try
            {
                var list = await SupplierOrderService.SearchCatalogProductsAsync(
                    q,
                    ActiveFilterSupplierId,
                    limit: ActiveFilterSupplierId.HasValue ? 80 : 25);

                if (version != _searchVersion) return;

                bool maskPrice = EffectiveHidePrices;
                foreach (var it in list) it.HidePriceInSearch = maskPrice;

                lstProductResults.ItemsSource = list;
                if (list.Count > 0)
                {
                    lstProductResults.SelectedIndex = 0;
                    popProductSearch.IsOpen = true;
                }
                else
                {
                    popProductSearch.IsOpen = false;
                    if (showEmptySupplierNotice && ActiveFilterSupplierId.HasValue)
                        ShowToast(Strings.supplier_order_no_supplier_products);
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
            if (SupplierOrderKeyboardHelper.TryNavigateSearchPopup(e, popProductSearch, lstProductResults))
            {
                _hasNavigatedSearchResults = true;
                return;
            }

            if (e.Key == Key.Down && dgvOrderItems.Items.Count > 0)
            {
                SupplierOrderKeyboardHelper.FocusDataGridRow(dgvOrderItems, 0);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter)
            {
                await HandleProductSearchEnterAsync();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab && popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
            {
                await ConfirmPopupSelectionAsync(1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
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
                    e.Handled = true;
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

            var (multiplier, query) = SupplierOrderKeyboardHelper.ParseMultiplierQuery(raw);

            if (!_hasNavigatedSearchResults)
            {
                var exactProduct = await SupplierOrderService.FindExactProductAsync(query, ActiveFilterSupplierId);
                if (exactProduct != null)
                {
                    popProductSearch.IsOpen = false;
                    AddOrIncrementOrderItem(exactProduct, multiplier <= 0 ? 1 : multiplier, exactProduct.UnitPrice, updateExistingPrice: false);
                    return;
                }
            }

            if (popProductSearch.IsOpen && lstProductResults.Items.Count > 0)
            {
                await ConfirmPopupSelectionAsync(multiplier);
            }
            else if (_currentSelectedProduct != null)
            {
                if (multiplier > 1)
                    txtOrderQty.Text = multiplier.ToString("0.##");
                txtOrderQty.Focus();
                txtOrderQty.SelectAll();
            }
        }

        private async Task ConfirmPopupSelectionAsync(decimal multiplier)
        {
            var selected = (lstProductResults.SelectedItem as SupplierOrderItem)
                        ?? (lstProductResults.Items[0] as SupplierOrderItem);
            if (selected == null) return;

            popProductSearch.IsOpen = false;
            await SetProductPreviewAsync(selected);
            if (multiplier > 1)
                txtOrderQty.Text = multiplier.ToString("0.##");

            txtOrderQty.Focus();
            txtOrderQty.SelectAll();
        }

        private async void LstProductResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (lstProductResults.SelectedItem is SupplierOrderItem selected)
                await SetProductPreviewAsync(selected);
        }

        private async void LstProductResultItem_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem lbi && lbi.DataContext is SupplierOrderItem selected)
            {
                lstProductResults.SelectedItem = selected;
                var (multiplier, _) = SupplierOrderKeyboardHelper.ParseMultiplierQuery(txtProductSearch.Text.Trim());
                popProductSearch.IsOpen = false;
                await SetProductPreviewAsync(selected);
                if (multiplier > 1)
                    txtOrderQty.Text = multiplier.ToString("0.##");
                txtOrderQty.Focus();
                txtOrderQty.SelectAll();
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
                txtProductSearch.SelectAll();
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

        private void Inputs_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreviewLineTotal();

        private void UpdatePreviewLineTotal()
        {
            if (lblPreviewLineTotal == null || txtOrderQty == null || txtUnitPrice == null) return;
            decimal qty = ParseDecimal(txtOrderQty.Text);
            decimal price = ParseDecimal(txtUnitPrice.Text);
            decimal total = Math.Max(0, qty) * Math.Max(0, price);
            lblPreviewLineTotal.Text = $"{total:N2} DA";
        }

        private void TxtOrderQty_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (pnlPreviewPrice.Visibility == Visibility.Visible)
                {
                    txtUnitPrice.Focus();
                    txtUnitPrice.SelectAll();
                }
                else
                {
                    BtnAddProduct_Click(sender, e);
                }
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

            decimal qty = ParseDecimal(txtOrderQty.Text);
            if (qty <= 0) qty = 1;

            decimal price = Math.Max(0, ParseDecimal(txtUnitPrice.Text));
            AddOrIncrementOrderItem(item, qty, price, updateExistingPrice: true);
        }

        private void AddOrIncrementOrderItem(SupplierOrderItem item, decimal qty, decimal price, bool updateExistingPrice)
        {
            var existing = Items.FirstOrDefault(x => (x.ArticleId > 0 && x.ArticleId == item.ArticleId) ||
                                                    (!string.IsNullOrWhiteSpace(x.Reference) && x.Reference.Equals(item.Reference, StringComparison.OrdinalIgnoreCase)));
            if (existing != null)
            {
                existing.OrderQty += qty;
                if (updateExistingPrice && price > 0) existing.UnitPrice = price;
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
                await SetProductPreviewAsync(item);
        }

        private void DgvOrderItems_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            SupplierOrderKeyboardHelper.HandleOrderTablePreviewKeyDown(e, dgvOrderItems, Items, txtProductSearch, UpdateTotals);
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

        #region Save, History, Purchase Transfer, PDF & Send
        private async Task<bool> SaveCurrentOrderAsync(bool showFeedback = true)
        {
            var res = await SupplierOrderUiHelper.SaveOrderAsync(
                _currentOrderId,
                _orderNumber,
                _orderDate,
                _orderStatus,
                EffectiveHidePrices,
                txtOrderNotes.Text,
                cmbSupplier.SelectedItem as SupplierLookupItem,
                Items,
                requireSupplier: true);

            if (!res.Saved)
            {
                if (showFeedback)
                    MessageBox.Show(res.Error, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            _currentOrderId = res.OrderId;
            _orderNumber = res.OrderNo;
            txtOrderNo.Text = _orderNumber;
            lblSaveOrderBtn.Text = Strings.supplier_order_update_btn;
            SupplierOrderUiHelper.UpdateStatusBadge(brdOrderStatus, lblOrderStatus, _orderStatus, _convertedInvoiceNo);

            if (showFeedback)
                ShowToast(string.Format(Strings.supplier_order_saved_msg, _orderNumber));

            return true;
        }

        private async Task LoadSavedOrderIntoEditorAsync(int orderId)
        {
            var rec = await SupplierOrderService.GetOrderByIdAsync(orderId);
            if (rec == null) return;

            _currentOrderId = rec.OrderID;
            _orderNumber = rec.OrderNo;
            _orderDate = rec.OrderDate;
            _orderStatus = rec.Status;
            _convertedInvoiceNo = rec.ConvertedInvoiceNo;

            txtOrderNo.Text = _orderNumber;
            txtOrderDate.Text = _orderDate.ToString("dd/MM/yyyy HH:mm");
            txtOrderNotes.Text = rec.Notes;

            if (chkHidePrices != null && SupplierOrderUiHelper.CanViewPurchasePrices())
                chkHidePrices.IsChecked = rec.HidePrices;

            if (rec.SupplierID > 0)
            {
                var found = _suppliers.FirstOrDefault(x => x.ID == rec.SupplierID);
                if (found != null) cmbSupplier.SelectedItem = found;
            }

            Items.Clear();
            foreach (var mapped in SupplierOrderService.FromLineDtos(rec.Items))
            {
                mapped.PropertyChanged += (ps, pe) => UpdateTotals();
                Items.Add(mapped);
            }

            lblSaveOrderBtn.Text = Strings.supplier_order_update_btn;
            SupplierOrderUiHelper.UpdateStatusBadge(brdOrderStatus, lblOrderStatus, _orderStatus, _convertedInvoiceNo);
            ApplyColumnVisibility();
            UpdateTotals();
            ResetPreviewCard();
        }

        private async void BtnSaveOrder_Click(object sender, RoutedEventArgs e)
        {
            await SaveCurrentOrderAsync(showFeedback: true);
        }

        private void BtnNewOrder_Click(object sender, RoutedEventArgs e)
        {
            ResetNewOrderState(clearItems: true);
            ResetPreviewCard();
            txtProductSearch.Focus();
        }

        private async void BtnSavedOrders_Click(object sender, RoutedEventArgs e)
        {
            var ownerWin = Window.GetWindow(this);
            var dlg = new SavedSupplierOrdersDialog(purchaseImportMode: false) { Owner = ownerWin };
            if (dlg.ShowDialog() == true && dlg.SelectedOrderId > 0)
            {
                if (dlg.SelectedAction == SavedOrderDialogAction.TransferToPurchase)
                    await OpenPurchaseDialogForOrderAsync(dlg.SelectedOrderId);
                else
                    await LoadSavedOrderIntoEditorAsync(dlg.SelectedOrderId);
            }
        }

        private async void BtnTransferToPurchase_Click(object sender, RoutedEventArgs e)
        {
            if (Items.Count == 0)
            {
                MessageBox.Show(Strings.supplier_order_empty_order, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_convertedInvoiceNo))
            {
                var confirm = MessageBox.Show(
                    string.Format(Strings.supplier_order_already_received_hint, _convertedInvoiceNo),
                    Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;
            }

            if (!await SaveCurrentOrderAsync(showFeedback: false))
            {
                MessageBox.Show(Strings.supplier_order_save_select_supplier, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await OpenPurchaseDialogForOrderAsync(_currentOrderId);
        }

        private async Task OpenPurchaseDialogForOrderAsync(int orderId)
        {
            var dlg = new PurchaseDialog(orderId, preloadOrder: true)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() == true)
            {
                if (_currentOrderId == orderId)
                    await LoadSavedOrderIntoEditorAsync(orderId);
            }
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
                await SupplierOrderUiHelper.PreviewPdfAsync(
                    Window.GetWindow(this),
                    _currentOrderId,
                    _orderNumber,
                    _orderDate,
                    _orderStatus,
                    EffectiveHidePrices,
                    txtOrderNotes.Text,
                    cmbSupplier.SelectedItem as SupplierLookupItem,
                    Items);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnSendOrder_Click(object sender, RoutedEventArgs e)
        {
            if (Items.Count == 0)
            {
                MessageBox.Show(Strings.supplier_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                // Ensure saved in DB if supplier selected so status updates cleanly to "Sent" on delivery
                if (cmbSupplier.SelectedItem is SupplierLookupItem s && s.ID > 0)
                    await SaveCurrentOrderAsync(showFeedback: false);

                bool sent = await SupplierOrderUiHelper.SendOrderAsync(
                    Window.GetWindow(this),
                    _currentOrderId,
                    _orderNumber,
                    _orderDate,
                    _orderStatus,
                    EffectiveHidePrices,
                    txtOrderNotes.Text,
                    cmbSupplier.SelectedItem as SupplierLookupItem,
                    Items);

                if (sent && _currentOrderId > 0)
                {
                    _orderStatus = "Sent";
                    SupplierOrderUiHelper.UpdateStatusBadge(brdOrderStatus, lblOrderStatus, _orderStatus, _convertedInvoiceNo);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Totals, Toast, Image Helpers & Keyboard
        private void UpdateTotals()
        {
            if (!_isInitialized) return;

            int count = Items.Count;
            decimal totalQty = Items.Sum(x => x.OrderQty);
            decimal totalEstimated = EffectiveHidePrices ? 0 : Items.Sum(x => x.TotalEstimated);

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

        private static decimal ParseDecimal(string? text)
        {
            string t = (text ?? "").Trim();
            if (decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal v)) return v;
            if (decimal.TryParse(t, out v)) return v;
            return 0;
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

        private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F2)
            {
                cmbSupplier.Focus();
                cmbSupplier.IsDropDownOpen = true;
                e.Handled = true;
            }
            else if (e.Key == Key.F1 || e.Key == Key.F3)
            {
                txtProductSearch.Focus();
                txtProductSearch.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F4)
            {
                if (dgvOrderItems.IsKeyboardFocusWithin)
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
                }
                else if (dgvOrderItems.Items.Count > 0)
                {
                    SupplierOrderKeyboardHelper.FocusDataGridRow(dgvOrderItems);
                }
                else
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Delete || e.Key == Key.Back)
            {
                if (!SupplierOrderKeyboardHelper.IsTextInputFocused(e.OriginalSource as DependencyObject) &&
                    !cmbSupplier.IsKeyboardFocusWithin &&
                    dgvOrderItems.SelectedItem != null)
                {
                    SupplierOrderKeyboardHelper.DeleteSelectedOrderRow(dgvOrderItems, Items, txtProductSearch, UpdateTotals);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.F5 || (e.Key == Key.P && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control))
            {
                BtnPreviewPdf_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.F12 || (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control))
            {
                BtnSendOrder_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.F8 || (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt))
            {
                BtnAddLowStock_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (popProductSearch.IsOpen)
                {
                    popProductSearch.IsOpen = false;
                    e.Handled = true;
                }
                else if (dgvOrderItems.IsKeyboardFocusWithin &&
                         !SupplierOrderKeyboardHelper.IsTextInputFocused(e.OriginalSource as DependencyObject))
                {
                    txtProductSearch.Focus();
                    txtProductSearch.SelectAll();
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
            }
        }
        #endregion
    }
}
