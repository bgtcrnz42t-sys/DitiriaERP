using System;
using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Invextract;
using Nexus.Models;
using Nexus.Services;
using FirebirdSql.Data.FirebirdClient;
using System.Text;

namespace Nexus.Views
{
    public partial class PurchaseDialog : Window
    {
        public int? FournisseurId { get; set; }
        public string N_Facture { get; set; } = "";

        public ObservableCollection<PurchaseItem> Items { get; set; } = new ObservableCollection<PurchaseItem>();
        private PurchaseItem? _editingItem;
        private bool _isEditMode = false;
        private bool _isSaving;
        private List<PurchaseItem> _originalItems = new();
        private string? _loadInvoiceNo;
        private int? _sourceSupplierOrderId;
        private int? _pendingOrderToLoadId;
        private CancellationTokenSource? _extractCts;

        /// <summary>Common TVA rates offered in the dropdown (user can still type any rate).</summary>
        private static readonly string[] TvaPresets = { "0", "9", "19" };
        private System.Collections.Generic.List<FournisseurItem> _fournisseurs = new();
        private int? _selectedFournisseurId;

        public PurchaseDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            var localizedUnits = UnitHelper.GetLocalizedUnitNames();
            cmbUnite.ItemsSource = localizedUnits;
            
            // Set default unit to "Pcs" if available, otherwise index 0
            string defaultPcs = UnitHelper.GetLocalizedName("Pcs");
            if (localizedUnits.Contains(defaultPcs))
                cmbUnite.SelectedItem = defaultPcs;
            else if (localizedUnits.Count > 0)
                cmbUnite.SelectedIndex = 0;

            cmbTva.ItemsSource = TvaPresets;
            cmbTva.SelectedItem = "0";
            DataObject.AddPastingHandler(cmbTva, TvaPaste);

            dgvItems.ItemsSource = Items;
            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Loaded += async (s, e) =>
            {
                DatabaseService.EnsureAchatCategoryColumn();
                DatabaseService.EnsureAchatPurchaseColumns();
                ApplyColumnVisibility();
                await LoadBrandsAsync();
                await LoadCategoriesAsync();
                await LoadFournisseursAsync();
                btnPickSupplier.Focus();
                if (!string.IsNullOrEmpty(_loadInvoiceNo))
                    await LoadInvoiceItemsAsync(_loadInvoiceNo);
                else if (_pendingOrderToLoadId.HasValue)
                    await PreloadFromSupplierOrderAsync(_pendingOrderToLoadId.Value);
            };
        }

        public PurchaseDialog(int supplierOrderId, bool preloadOrder) : this()
        {
            if (preloadOrder && supplierOrderId > 0)
                _pendingOrderToLoadId = supplierOrderId;
        }

        private void ApplyColumnVisibility()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();

                // Reference ↔ Barcode: never hide both — one of them must stay visible.
                bool hideRef = hidden.ContainsKey("Stock_Reference");
                bool hideBarcode = hidden.ContainsKey("Stock_CodeBarres");
                if (hideRef && hideBarcode)
                {
                    hideBarcode = false;
                    hidden.Remove("Stock_CodeBarres");
                }

                ApplyPurchaseFieldVisibility(colRef, lblRef, txtReference, hideRef);
                ApplyPurchaseFieldVisibility(colBarcode, lblBarcode, txtCodeBarres, hideBarcode);
                if (btnGenerateBarcode != null)
                    btnGenerateBarcode.Visibility = hideBarcode ? Visibility.Collapsed : Visibility.Visible;
                // Designation is always mandatory — never hides.
                ApplyPurchaseFieldVisibility(colDesignation, lblDesignation, txtDesignation, false);
                ApplyPurchaseFieldVisibility(colMarque, lblMarque, cmbMarque, hidden.ContainsKey("Stock_Marque"));
                ApplyPurchaseFieldVisibility(colCategory, lblCategory, cmbCategory, hidden.ContainsKey("Stock_Category"));

                ApplyPurchaseFieldVisibility(colUnite, lblUnite, cmbUnite, hidden.ContainsKey("Stock_Unit"), 90);
                ApplyPurchaseFieldVisibility(colPrix, lblPrix, txtPrixAchat, hidden.ContainsKey("Stock_PrixAchat"), 100);
                ApplyPurchaseFieldVisibility(colQty, lblQty, txtQuantite, hidden.ContainsKey("Stock_Quant"), 90);
                ApplyPurchaseFieldVisibility(colPrixGros, lblPrixGros, txtPrixGros, hidden.ContainsKey("Stock_PrixGros"), 95);
                ApplyPurchaseFieldVisibility(colPrixDetail, lblPrixDetail, txtPrixDetail, hidden.ContainsKey("Stock_PrixDetail"), 95);

                ApplyPurchaseFieldVisibility(colMinStock, lblMinStock, txtMinStock, hidden.ContainsKey("Stock_StockMin"), 80);
                ApplyPurchaseFieldVisibility(colTva, lblTva, cmbTva, hidden.ContainsKey("Stock_TVA"), 90);

                // Expiry field: hidden when expiry alerts are disabled, or the Stock_Expiry
                // column is hidden (keeps it consistent with the other stock field toggles).
                bool expiryAlertsOff = hidden.ContainsKey("ExpiryAlertsEnabled");
                bool hideExpiry = expiryAlertsOff || hidden.ContainsKey("Stock_Expiry");
                ApplyPurchaseFieldVisibility(colExpiry, lblExpiry, dpPeremption, hideExpiry, 150);

                // DataGrid columns follow the same visibility settings for consistency.
                SetColumnVisibility(colGridRef, hideRef);
                SetColumnVisibility(colGridBarcode, hideBarcode);
                SetColumnVisibility(colGridDesignation, false); // always mandatory
                SetColumnVisibility(colGridMarque, hidden.ContainsKey("Stock_Marque"));
                SetColumnVisibility(colGridCategory, hidden.ContainsKey("Stock_Category"));
                SetColumnVisibility(colGridUnit, hidden.ContainsKey("Stock_Unit"));
                SetColumnVisibility(colGridQty, hidden.ContainsKey("Stock_Quant"));
                SetColumnVisibility(colGridPrix, hidden.ContainsKey("Stock_PrixAchat"));
                SetColumnVisibility(colGridPrixGros, hidden.ContainsKey("Stock_PrixGros"));
                SetColumnVisibility(colGridPrixDetail, hidden.ContainsKey("Stock_PrixDetail"));
                SetColumnVisibility(colGridMinStock, hidden.ContainsKey("Stock_StockMin"));
                SetColumnVisibility(colGridTva, hidden.ContainsKey("Stock_TVA"));
                SetColumnVisibility(colGridExpiry, expiryAlertsOff || hidden.ContainsKey("Stock_Expiry"));
            }
            catch { /* Keep defaults (all visible) on any error */ }
        }

        private static void SetColumnVisibility(DataGridColumn? col, bool hide)
        {
            if (col != null)
                col.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        }

        private static void ApplyPurchaseFieldVisibility(ColumnDefinition col, TextBlock? label, FrameworkElement? field, bool hide)
        {
            Visibility v = hide ? Visibility.Collapsed : Visibility.Visible;
            if (col != null) col.Width = hide ? new System.Windows.GridLength(0) : new System.Windows.GridLength(1, System.Windows.GridUnitType.Star);
            if (label != null) label.Visibility = v;
            if (field != null) field.Visibility = v;
        }

        private static void ApplyPurchaseFieldVisibility(ColumnDefinition col, TextBlock? label, FrameworkElement? field, bool hide, double visibleWidth)
        {
            Visibility v = hide ? Visibility.Collapsed : Visibility.Visible;
            if (col != null) col.Width = hide ? new System.Windows.GridLength(0) : new System.Windows.GridLength(visibleWidth);
            if (label != null) label.Visibility = v;
            if (field != null) field.Visibility = v;
        }

        private async Task LoadBrandsAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Marque FROM Stock WHERE Marque IS NOT NULL AND Marque != '' ORDER BY Marque");
                var items = new List<string>();
                foreach (DataRow r in dt.Rows)
                {
                    string m = r["Marque"]?.ToString()?.Trim() ?? "";
                    if (m.Length > 0) items.Add(m);
                }
                if (cmbMarque != null) cmbMarque.ItemsSource = items;
            }
            catch
            {
                // editable box still usable.
            }
        }

        private async Task LoadCategoriesAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT DISTINCT Category FROM Stock WHERE Category IS NOT NULL AND Category != '' ORDER BY Category");
                var items = new List<string>();
                foreach (DataRow r in dt.Rows)
                {
                    string c = r["Category"]?.ToString()?.Trim() ?? "";
                    if (c.Length > 0) items.Add(c);
                }
                if (cmbCategory != null) cmbCategory.ItemsSource = items;
            }
            catch
            {
                // editable box still usable.
            }
        }

        public PurchaseDialog(
            int id, int? fournisseurId, string nFacture, string reference, string codeBarres,
            string designation, string marque, string unite, decimal quantite, decimal prixAchat) : this()
        {
            _isEditMode = true;
            FournisseurId = fournisseurId;

            lblTitle.Text = Strings.purchase_dialog_edit_title;

            txtNFacture.Text = nFacture;
            _selectedFournisseurId = fournisseurId;

            LockHeaderFields();

            var item = new PurchaseItem
            {
                Reference = reference,
                CodeBarres = codeBarres,
                Designation = designation,
                Marque = marque,
                Unit = unite,
                Qty = quantite,
                Price = prixAchat
            };
            Items.Add(item);

            txtReference.Text = reference;
            txtCodeBarres.Text = codeBarres;
            txtDesignation.Text = designation;
            if (cmbMarque != null) cmbMarque.Text = marque;
            txtQuantite.Text = quantite.ToString("0.##", _inv);
            txtPrixAchat.Text = prixAchat.ToString("0.00", _inv);
            var localizedUnits = UnitHelper.GetLocalizedUnitNames();
            int idx = localizedUnits.IndexOf(UnitHelper.GetLocalizedName(unite));
            if (idx >= 0) cmbUnite.SelectedIndex = idx;

            UpdateTotals();
        }

        public PurchaseDialog(string invoiceNo) : this()
        {
            _isEditMode = true;
            _loadInvoiceNo = invoiceNo;
            lblTitle.Text = Strings.purchase_dialog_detail_title;
            lblInvoiceNo.Text = string.Format(Strings.purchase_dialog_invoice_label, invoiceNo);
            btnSaveText.Text = Strings.purchase_dialog_save_changes;
            txtNFacture.Text = invoiceNo;
            LockHeaderFields();
        }

        private async Task LoadInvoiceItemsAsync(string invoiceNo)
        {
            try
            {
                var loaded = await PurchaseService.LoadInvoiceAsync(invoiceNo);
                Items.Clear();
                foreach (var item in loaded.Items)
                    Items.Add(item);

                _originalItems = PurchaseService.CloneItems(Items);
                if (loaded.FournisseurId.HasValue)
                {
                    FournisseurId = loaded.FournisseurId.Value;
                    _selectedFournisseurId = FournisseurId;
                    SetFournisseur(_selectedFournisseurId);
                }
                UpdateTotals();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_dialog_error_load, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        public class FournisseurItem
        {
            public int ID_Fournisseurs { get; set; }
            public string Nom { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Nif { get; set; } = "";
            public string ICE { get; set; } = "";
            public string RC { get; set; } = "";
            public string NIS { get; set; } = "";
            public override string ToString() => Nom;
        }

        private async Task LoadFournisseursAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync("SELECT ID_Fournisseurs, Nom, Phone, NIF, ICE, RC, NIS FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom");
                _fournisseurs = new System.Collections.Generic.List<FournisseurItem>();
                foreach (DataRow row in dt.Rows)
                {
                    _fournisseurs.Add(new FournisseurItem
                    {
                        ID_Fournisseurs = Convert.ToInt32(row["ID_Fournisseurs"]),
                        Nom = row["Nom"].ToString() ?? "",
                        Phone = dt.Columns.Contains("Phone") ? (row["Phone"] == DBNull.Value ? "" : row["Phone"].ToString() ?? "") : "",
                        Nif = dt.Columns.Contains("NIF") ? (row["NIF"] == DBNull.Value ? "" : row["NIF"].ToString() ?? "") : "",
                        ICE = dt.Columns.Contains("ICE") ? (row["ICE"] == DBNull.Value ? "" : row["ICE"].ToString() ?? "") : "",
                        RC = dt.Columns.Contains("RC") ? (row["RC"] == DBNull.Value ? "" : row["RC"].ToString() ?? "") : "",
                        NIS = dt.Columns.Contains("NIS") ? (row["NIS"] == DBNull.Value ? "" : row["NIS"].ToString() ?? "") : ""
                    });
                }
                if (_selectedFournisseurId.HasValue && _fournisseurs.All(f => f.ID_Fournisseurs != _selectedFournisseurId.Value))
                    _selectedFournisseurId = null;
                SetFournisseur(_selectedFournisseurId);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_dialog_error_load_suppliers, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void BtnPickSupplier_Click(object sender, RoutedEventArgs e)
        {
            if (_fournisseurs.Count == 0)
            {
                await LoadFournisseursAsync();
                if (_fournisseurs.Count == 0) return;
            }

            var items = _fournisseurs.Select(f => new EntityPickerDialog.EntityItem
            {
                Id = f.ID_Fournisseurs,
                Name = f.Nom,
                Detail = f.Phone
            });

            var dlg = new EntityPickerDialog(
                Strings.supplier_picker_title,
                items,
                Strings.supplier_picker_empty,
                confirmLabel: Strings.wholesale_customer_picker_select,
                detailHeader: Strings.wholesale_col_phone,
                searchHint: Strings.supplier_picker_search_hint,
                selectHint: Strings.wholesale_customer_picker_select,
                addLabel: Strings.supplier_picker_add,
                reloadItems: async () =>
                {
                    await LoadFournisseursAsync();
                    return _fournisseurs.Select(f => new EntityPickerDialog.EntityItem
                    {
                        Id = f.ID_Fournisseurs,
                        Name = f.Nom,
                        Detail = f.Phone
                    });
                },
                kind: EntityPickerDialog.PickerKind.Supplier)
            { Owner = this };

            if (dlg.ShowDialog() == true && dlg.SelectedItem != null)
            {
                SetFournisseur(dlg.SelectedItem.Id);
            }
        }

        private void SetFournisseur(int? id)
        {
            _selectedFournisseurId = id;
            var f = id.HasValue ? _fournisseurs.FirstOrDefault(x => x.ID_Fournisseurs == id.Value) : null;
            lblSelectedSupplier.Text = f?.Nom ?? Strings.purchase_dialog_select_supplier;
            UpdateFournisseurNif();
        }

        private void UpdateFournisseurNif()
        {
            var f = _selectedFournisseurId.HasValue
                ? _fournisseurs.FirstOrDefault(x => x.ID_Fournisseurs == _selectedFournisseurId.Value)
                : null;
            string fiscal = "";
            if (f != null)
            {
                if (!string.IsNullOrEmpty(f.Nif)) fiscal += $"NIF: {f.Nif}";
                if (!string.IsNullOrEmpty(f.ICE)) fiscal += $"  |  ICE: {f.ICE}";
                if (!string.IsNullOrEmpty(f.RC)) fiscal += $"  |  RC: {f.RC}";
                if (!string.IsNullOrEmpty(f.NIS)) fiscal += $"  |  NIS: {f.NIS}";
            }
            if (btnPickSupplier != null)
            {
                var baseTip = Strings.purchase_dialog_supplier_field;
                btnPickSupplier.ToolTip = string.IsNullOrWhiteSpace(fiscal) ? baseTip : baseTip + "\n" + fiscal;
            }
        }

        private void LockHeaderFields()
        {
            if (btnPickSupplier != null)
            {
                btnPickSupplier.IsEnabled = false;
                btnPickSupplier.Opacity = 0.65;
            }
            if (txtNFacture != null)
            {
                txtNFacture.IsEnabled = false;
                txtNFacture.Opacity = 0.65;
            }
            if (btnImportOrder != null)
                btnImportOrder.Visibility = Visibility.Collapsed;
        }

        public async Task PreloadFromSupplierOrderAsync(int orderId)
        {
            if (orderId <= 0 || _isEditMode) return;
            try
            {
                var order = await SupplierOrderService.GetOrderByIdAsync(orderId);
                if (order == null || order.Items.Count == 0) return;

                _sourceSupplierOrderId = order.OrderID;
                if (order.SupplierID > 0)
                {
                    if (_fournisseurs.Count == 0)
                        await LoadFournisseursAsync();
                    SetFournisseur(order.SupplierID);
                }

                var imported = new List<PurchaseItem>();
                foreach (var line in order.Items)
                {
                    string refCode = !string.IsNullOrWhiteSpace(line.Reference)
                        ? line.Reference.Trim()
                        : (!string.IsNullOrWhiteSpace(line.CodeBarres) ? line.CodeBarres.Trim() : (line.Designation ?? "").Trim());

                    imported.Add(new PurchaseItem
                    {
                        Reference = refCode,
                        CodeBarres = line.CodeBarres?.Trim() ?? "",
                        Designation = line.Designation?.Trim() ?? "",
                        Marque = line.Marque?.Trim() ?? "",
                        Category = line.Category?.Trim() ?? "",
                        Unit = string.IsNullOrWhiteSpace(line.Unit) ? "Pcs" : line.Unit.Trim(),
                        Qty = line.OrderQty > 0 ? line.OrderQty : 1,
                        Price = line.UnitPrice > 0 ? line.UnitPrice : 0
                    });
                }

                await SupplierOrderService.EnrichPurchaseItemsFromStockAsync(imported);

                Items.Clear();
                foreach (var p in imported)
                    Items.Add(p);

                lblInvoiceNo.Text = $"(#{order.OrderNo})";
                UpdateTotals();
                txtNFacture?.Focus();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnImportOrder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SavedSupplierOrdersDialog(purchaseImportMode: true) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.SelectedOrderId > 0)
                await PreloadFromSupplierOrderAsync(dlg.SelectedOrderId);
        }

        private static readonly NumberStyles _numStyle = NumberStyles.Any;
        private static readonly CultureInfo _inv = CultureInfo.InvariantCulture;

        private void CalcTotal_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtQuantite == null || txtPrixAchat == null || lblLineTotal == null) return;
            if (decimal.TryParse(txtQuantite.Text, _numStyle, _inv, out decimal qty) &&
                decimal.TryParse(txtPrixAchat.Text, _numStyle, _inv, out decimal price))
            {
                lblLineTotal.Text = (qty * price).ToString("N2", _inv);
            }
            else
            {
                lblLineTotal.Text = "0.00";
            }
        }

        private void BtnAddProduct_Click(object sender, RoutedEventArgs e)
        {
            string reference = txtReference.Text.Trim();
            string codeBarres = txtCodeBarres.Text.Trim();
            string designation = txtDesignation.Text.Trim();

            bool refHidden = txtReference.Visibility == Visibility.Collapsed;
            if (refHidden)
            {
                if (string.IsNullOrWhiteSpace(codeBarres))
                {
                    MessageBox.Show(Strings.stock_dialog_ref_or_barcode_required, Strings.stock_dialog_required_field, MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtCodeBarres.Focus();
                    return;
                }
            }
            else if (string.IsNullOrWhiteSpace(reference))
            {
                MessageBox.Show(Strings.stock_dialog_ref_required, Strings.stock_dialog_required_field, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtReference.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(designation))
            {
                MessageBox.Show(Strings.stock_dialog_designation_required, Strings.stock_dialog_required_field, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtDesignation.Focus();
                return;
            }

            if (!decimal.TryParse(txtQuantite.Text, _numStyle, _inv, out decimal qty) || qty <= 0)
            {
                MessageBox.Show(Strings.purchase_dialog_enter_valid_qty, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtQuantite.Focus();
                return;
            }

            if (!decimal.TryParse(txtPrixAchat.Text, _numStyle, _inv, out decimal price) || price < 0)
            {
                MessageBox.Show(Strings.purchase_dialog_enter_valid_price, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPrixAchat.Focus();
                return;
            }

            if (!decimal.TryParse(txtPrixGros.Text, _numStyle, _inv, out decimal prixGros) || prixGros < 0) prixGros = 0m;
            if (!decimal.TryParse(txtPrixDetail.Text, _numStyle, _inv, out decimal prixDetail) || prixDetail < 0) prixDetail = 0m;

            if (_editingItem != null)
            {
                _editingItem.Reference = reference;
                _editingItem.CodeBarres = txtCodeBarres.Text.Trim();
                _editingItem.Designation = txtDesignation.Text.Trim();
                _editingItem.Marque = cmbMarque?.Text?.Trim() ?? "";
                _editingItem.Category = cmbCategory?.Text?.Trim() ?? "";
                _editingItem.Unit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
                _editingItem.Qty = qty;
                _editingItem.Price = price;
                _editingItem.PrixGros = prixGros;
                _editingItem.PrixDetail = prixDetail;
                _editingItem.StockMin = ParseNullableDecimal(txtMinStock.Text);
                _editingItem.Tva = ParseNullableDecimal(cmbTva.Text);
                _editingItem.DatePeremption = dpPeremption.SelectedDate;
                _editingItem = null!;
                lblAddBtnText.Text = Strings.purchase_dialog_add;
                btnClearForm.Visibility = Visibility.Collapsed;
            }
            else
            {
                var existing = Items.FirstOrDefault(i => 
                    (!string.IsNullOrWhiteSpace(reference) && string.Equals(i.Reference, reference, StringComparison.OrdinalIgnoreCase)) || 
                    (string.IsNullOrWhiteSpace(reference) && string.Equals(i.Designation, designation, StringComparison.OrdinalIgnoreCase)));

                if (existing != null)
                {
                    existing.Qty += qty;
                    if (price > 0) existing.Price = price; // Update price if provided
                    if (prixGros > 0) existing.PrixGros = prixGros;
                    if (prixDetail > 0) existing.PrixDetail = prixDetail;
                    var minStock = ParseNullableDecimal(txtMinStock.Text);
                    var tva = ParseNullableDecimal(cmbTva.Text);
                    if (minStock.HasValue) existing.StockMin = minStock;
                    if (tva.HasValue) existing.Tva = tva;
                    if (dpPeremption.SelectedDate.HasValue) existing.DatePeremption = dpPeremption.SelectedDate;
                }
                else
                {
                    Items.Add(new PurchaseItem
                    {
                        Reference = reference,
                        CodeBarres = txtCodeBarres.Text.Trim(),
                        Designation = designation,
                        Marque = cmbMarque?.Text?.Trim() ?? "",
                        Category = cmbCategory?.Text?.Trim() ?? "",
                        Unit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? ""),
                        Qty = qty,
                        Price = price,
                        PrixGros = prixGros,
                        PrixDetail = prixDetail,
                        StockMin = ParseNullableDecimal(txtMinStock.Text),
                        Tva = ParseNullableDecimal(cmbTva.Text),
                        DatePeremption = dpPeremption.SelectedDate
                    });
                }
            }

            ClearProductForm();
            UpdateTotals();
            dgvItems.Items.Refresh();
        }

        private void ProductForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            var focused = FocusManager.GetFocusedElement(this) as UIElement;
            if (focused == null) return;

            bool inMarque = cmbMarque?.IsKeyboardFocusWithin == true;
            bool inCategory = cmbCategory?.IsKeyboardFocusWithin == true;
            bool inUnite = cmbUnite?.IsKeyboardFocusWithin == true;

            if (inMarque && cmbMarque!.IsDropDownOpen) return;
            if (inCategory && cmbCategory!.IsDropDownOpen) return;
            if (inUnite && cmbUnite!.IsDropDownOpen) return;
            if (focused is ComboBox cmb && cmb.IsDropDownOpen) return;

            e.Handled = true;

            // Ordered list of editable fields — skip any hidden by column visibility.
            var fields = new FrameworkElement?[] {
                txtReference, txtCodeBarres, txtDesignation, cmbMarque, cmbCategory,
                cmbUnite, txtPrixAchat, txtQuantite, txtPrixGros, txtPrixDetail, txtMinStock, cmbTva, dpPeremption
            };

            int idx = -1;
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i];
                if (f != null && (ReferenceEquals(f, focused) || f.IsKeyboardFocusWithin))
                {
                    idx = i;
                    break;
                }
            }
            if (idx >= 0)
            {
                for (int i = idx + 1; i < fields.Length; i++)
                {
                    var next = fields[i];
                    if (next != null && next.IsVisible && next.IsEnabled)
                    {
                        next.Focus();
                        return;
                    }
                }
                BtnAddProduct_Click(sender, e);
            }
        }

        private void DgvItems_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool hasSelection = dgvItems.SelectedItem != null;
            btnEditItem.IsEnabled = hasSelection;
            btnDeleteItem.IsEnabled = hasSelection;
        }

        private void BtnEditRow_Click(object sender, RoutedEventArgs e)
        {
            if (dgvItems.SelectedItem is PurchaseItem item)
            {
                txtReference.Text = item.Reference;
                txtCodeBarres.Text = item.CodeBarres;
                txtDesignation.Text = item.Designation;
                if (cmbMarque != null) cmbMarque.Text = item.Marque;
                if (cmbCategory != null) cmbCategory.Text = item.Category;
                txtQuantite.Text = item.Qty.ToString("0.##", _inv);
                txtPrixAchat.Text = item.Price.ToString("0.00", _inv);
                txtPrixGros.Text = item.PrixGros.ToString("0.00", _inv);
                txtPrixDetail.Text = item.PrixDetail.ToString("0.00", _inv);
                txtMinStock.Text = item.StockMin?.ToString("0.#", _inv) ?? "";
                cmbTva.Text = item.Tva?.ToString("0.#", _inv) ?? "";
                dpPeremption.SelectedDate = item.DatePeremption;
                var localizedUnits = UnitHelper.GetLocalizedUnitNames();
                int idx = localizedUnits.IndexOf(UnitHelper.GetLocalizedName(item.Unit));
                if (idx >= 0) cmbUnite.SelectedIndex = idx;
                CalcTotal_TextChanged(null!, null!);

                _editingItem = item;
                lblAddBtnText.Text = Strings.purchase_dialog_modify;
                btnClearForm.Visibility = Visibility.Visible;
            }
        }

        private void DgvItems_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (dgvItems.SelectedItem is PurchaseItem)
                BtnEditRow_Click(sender, e);
        }

        private void BtnDeleteRow_Click(object sender, RoutedEventArgs e)
        {
            if (dgvItems.SelectedItem is PurchaseItem item)
            {
                if (MessageBox.Show(string.Format(Strings.purchase_dialog_confirm_delete, item.Designation), Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    Items.Remove(item);
                    if (_editingItem == item) ClearProductForm();
                    UpdateTotals();
                }
            }
        }

        private void BtnClearForm_Click(object sender, RoutedEventArgs e)
        {
            ClearProductForm();
            _editingItem = null!;
            lblAddBtnText.Text = Strings.purchase_dialog_add;
            btnClearForm.Visibility = Visibility.Collapsed;
        }

        private void SelectAllOnFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
                tb.Dispatcher.BeginInvoke(new Action(() => tb.SelectAll()));
        }

        private void ClearProductForm()
        {
            txtReference.Text = "";
            txtCodeBarres.Text = "";
            txtDesignation.Text = "";
            if (cmbMarque != null) cmbMarque.Text = "";
            if (cmbCategory != null) cmbCategory.Text = "";
            txtQuantite.Text = "1";
            txtPrixAchat.Text = "0";
            txtPrixGros.Text = "0";
            txtPrixDetail.Text = "0";
            txtMinStock.Text = "";
            cmbTva.Text = "";
            dpPeremption.SelectedDate = null;
            
            var units = cmbUnite.ItemsSource as List<string>;
            if (units != null && units.Contains("Pcs"))
                cmbUnite.SelectedItem = UnitHelper.GetLocalizedName("Pcs");
            else if (cmbUnite.Items.Count > 0)
                cmbUnite.SelectedIndex = 0;

            lblLineTotal.Text = "0.00";
            txtReference.Focus();
        }

        private void UpdateTotals()
        {
            decimal total = Items.Sum(x => x.Total);
            lblInvoiceTotal.Text = total.ToString("N2", _inv);
            dgvItems.Items.Refresh();
            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void BtnSaveInvoice_Click(object sender, RoutedEventArgs e)
        {
            if (!LicenseService.CheckInvoiceLimit())
            {
                MessageBox.Show(string.Format(Strings.license_trial_invoice_limit, LicenseService.TRIAL_MAX_INVOICES),
                    Strings.license_trial_limit_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!_selectedFournisseurId.HasValue || _selectedFournisseurId.Value == 0)
            {
                MessageBox.Show(Strings.purchase_dialog_select_supplier, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                btnPickSupplier.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(txtNFacture.Text))
            {
                MessageBox.Show(Strings.purchase_dialog_enter_invoice_no, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtNFacture.Focus();
                return;
            }

            if (Items.Count == 0)
            {
                MessageBox.Show(Strings.purchase_dialog_add_product_first, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool refHiddenSave = txtReference.Visibility == Visibility.Collapsed;
            if (!refHiddenSave)
            {
                var emptyRef = Items.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.Reference));
                if (emptyRef != null)
                {
                    MessageBox.Show(string.Format(Strings.stock_dialog_ref_required + " : " + (emptyRef.Designation ?? "")), Strings.stock_dialog_required_field, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                var emptyBarcode = Items.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.CodeBarres));
                if (emptyBarcode != null)
                {
                    MessageBox.Show(string.Format(Strings.stock_dialog_ref_or_barcode_required + " : " + (emptyBarcode.Designation ?? "")), Strings.stock_dialog_required_field, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            FournisseurId = _selectedFournisseurId.Value;
            N_Facture = txtNFacture.Text.Trim();

            decimal paidAmount = 0m;
            string? paymentNote = null;

            if (!_isEditMode)
            {
                decimal invoiceTotal = Items.Sum(i => i.Qty * i.Price);
                decimal oldDebt = 0m;
                string supplierName = _fournisseurs.FirstOrDefault(f => f.ID_Fournisseurs == FournisseurId.Value)?.Nom
                    ?? lblSelectedSupplier.Text
                    ?? "";

                try
                {
                    var dtDebt = await DatabaseService.QueryAsync(
                        "SELECT COALESCE(Remise, 0) FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                        new[] { new FirebirdSql.Data.FirebirdClient.FbParameter("@id", FournisseurId.Value) });
                    if (dtDebt != null && dtDebt.Rows.Count > 0 && dtDebt.Rows[0][0] != DBNull.Value)
                        oldDebt = Convert.ToDecimal(dtDebt.Rows[0][0], _inv);
                }
                catch { }

                var payDlg = new CheckoutPaymentDialog(supplierName, N_Facture, oldDebt, invoiceTotal, invoiceTotal)
                {
                    Owner = this
                };
                if (payDlg.ShowDialog() != true)
                    return;

                paidAmount = payDlg.PaidAmount;
                paymentNote = payDlg.PaymentNote;
            }

            _isSaving = true;
            pnlLoading.Visibility = Visibility.Visible;

            try
            {
                if (await SaveAllItemsAsync(paidAmount, paymentNote))
                {
                    if (_sourceSupplierOrderId.HasValue && _sourceSupplierOrderId.Value > 0)
                    {
                        await SupplierOrderService.UpdateOrderStatusAsync(_sourceSupplierOrderId.Value, "Received", N_Facture);
                    }
                    DialogResult = true;
                    Close();
                }
            }
            finally
            {
                _isSaving = false;
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async Task<bool> SaveAllItemsAsync(decimal paidAmount, string? paymentNote)
        {
            try
            {
                int userId = UserSession.UserID;

                if (_isEditMode)
                    await PurchaseService.SaveEditedInvoiceAsync(N_Facture, FournisseurId, userId, _originalItems, Items);
                else
                    await PurchaseService.RecordPurchaseWithPaymentAsync(N_Facture, FournisseurId, userId, Items, paidAmount, paymentNote);

                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Purchase", $"Failed to save purchase invoice '{N_Facture}'.", ex);
                MessageBox.Show(string.Format(Strings.purchase_dialog_error_save, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private async void BtnSelectImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Strings.purchase_dialog_select_image,
                Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.tiff;*.tif;*.gif;*.webp;*.heic;*.heif)|*.jpg;*.jpeg;*.png;*.bmp;*.tiff;*.tif;*.gif;*.webp;*.heic;*.heif|Tous (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            await ExtractInvoiceAsync(dlg.FileName);
        }

        private async void BtnImportPdf_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Strings.purchase_dialog_select_pdf,
                Filter = "Fichiers PDF (*.pdf)|*.pdf|Tous (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            await ExtractInvoiceAsync(dlg.FileName);
        }

        private async Task ExtractInvoiceAsync(string filePath)
        {
            bool isPdf = filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

            _extractCts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            pnlLoading.Visibility = Visibility.Visible;
            btnSelectImage.IsEnabled = false;
            btnImportPdf.IsEnabled = false;

            try
            {
                using var extractor = new VisionExtractorService();

                List<PurchaseItem> extractedItems;
                if (isPdf)
                    extractedItems = await extractor.ExtractFromPdfAsync(filePath, null, _extractCts.Token);
                else
                    extractedItems = await extractor.ExtractFromImageAsync(filePath, null, _extractCts.Token);

                string defaultUnit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
                foreach (var item in extractedItems)
                {
                    if (!string.IsNullOrWhiteSpace(item.Designation))
                    {
                        if (string.IsNullOrWhiteSpace(item.Unit))
                            item.Unit = defaultUnit;

                        var existing = Items.FirstOrDefault(i => 
                            (!string.IsNullOrWhiteSpace(item.Reference) && i.Reference == item.Reference) || 
                            (string.IsNullOrWhiteSpace(item.Reference) && i.Designation.Equals(item.Designation, StringComparison.OrdinalIgnoreCase)));

                        if (existing != null)
                        {
                            existing.Qty += item.Qty;
                            if (item.Price > 0) existing.Price = item.Price;
                        }
                        else
                        {
                            Items.Add(item);
                        }
                    }
                }

                dgvItems.Items.Refresh();
                UpdateTotals();

                if (extractedItems.Count > 0)
                    lblExtractStatus.Text = string.Format(Strings.purchase_dialog_items_extracted, extractedItems.Count);
                else
                    lblExtractStatus.Text = Strings.purchase_dialog_no_items;
            }
            catch (OperationCanceledException)
            {
                lblExtractStatus.Text = Strings.purchase_dialog_extraction_cancelled;
            }
            catch (Exception ex)
            {
                lblExtractStatus.Text = Strings.purchase_dialog_extraction_error;
                MessageBox.Show(string.Format(Strings.purchase_dialog_error_extract, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _extractCts?.Dispose();
                _extractCts = null;
                await Task.Delay(800);
                pnlLoading.Visibility = Visibility.Collapsed;
                btnSelectImage.IsEnabled = true;
                btnImportPdf.IsEnabled = true;
            }
        }

        private void BtnCancelExtract_Click(object sender, RoutedEventArgs e)
        {
            _extractCts?.Cancel();
            lblExtractStatus.Text = Strings.purchase_dialog_cancelling;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_isSaving) return;
            DialogResult = false;
            Close();
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !decimal.TryParse(e.Text, _numStyle, _inv, out _);
        }

        // TVA is an independent rate, so it always allows decimals regardless
        // of the selected unit (unlike the other numeric fields).
        private void TvaOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (e.OriginalSource is not TextBox tb) return;
            foreach (char c in e.Text)
            {
                if (c == '-') { e.Handled = true; return; }
                if (!char.IsDigit(c) && c != '.' && c != ',') { e.Handled = true; return; }
            }
            bool hasSep = tb.Text.Contains('.') || tb.Text.Contains(',');
            if ((e.Text == "." || e.Text == ",") && hasSep)
                e.Handled = true;
        }

        private void TvaPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetData(typeof(string)) is string text)
            {
                var cleaned = text.Replace(',', '.');
                if (cleaned.Contains("-") || !decimal.TryParse(
                    cleaned,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out _))
                    e.CancelCommand();
            }
            else e.CancelCommand();
        }

        private decimal? ParseNullableDecimal(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (decimal.TryParse(text.Trim(), _numStyle, _inv, out decimal value)) return value;
            return null;
        }

        private void TxtCodeBarres_TextChanged(object sender, TextChangedEventArgs e)
        {
        }

        // ── Génération du code-barres (même logique que ProductDialog) ──
        private void BtnGenerateBarcode_Click(object sender, RoutedEventArgs e)
        {
            string barcode = GenerateBarcode(txtReference.Text.Trim());
            if (!string.IsNullOrWhiteSpace(barcode))
                txtCodeBarres.Text = barcode;
        }

        private string GenerateBarcode(string reference)
        {
            string digits = new string((reference ?? "").Where(char.IsDigit).ToArray());
            if (digits.Length >= 12 && digits.Take(12).All(c => c >= '0' && c <= '9'))
                return GenerateEAN13FromBase(digits.Substring(0, 12));

            long baseNum = 613000000000L + (Math.Abs((reference ?? "").GetHashCode()) % 1000000) + new Random().Next(100, 999);
            return GenerateEAN13FromBase(baseNum.ToString().Substring(0, 12));
        }

        private string GenerateEAN13FromBase(string base12)
        {
            int sum = 0;
            for (int i = 0; i < 12; i++)
            {
                int digit = base12[i] - '0';
                sum += (i % 2 == 0) ? digit : digit * 3;
            }
            int check = (10 - (sum % 10)) % 10;
            return base12 + check;
        }

        private async void TxtReference_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_editingItem != null) return;
            var tb = sender as TextBox;
            if (tb == null) return;
            string refText = tb.Text.Trim();
            if (string.IsNullOrWhiteSpace(refText) || refText.Length < 2) return;

            try
            {
                string sql = "SELECT Code_barres, Designation, Marque, Category, Prix_Achat FROM Stock WHERE Reference = @ref";
                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@ref", refText) });
                if (dt.Rows.Count > 0)
                {
                    txtCodeBarres.Text = dt.Rows[0]["Code_barres"] == DBNull.Value ? "" : dt.Rows[0]["Code_barres"].ToString();
                    txtDesignation.Text = dt.Rows[0]["Designation"].ToString();
                    if (cmbMarque != null) cmbMarque.Text = dt.Rows[0]["Marque"] == DBNull.Value ? "" : dt.Rows[0]["Marque"].ToString();
                    if (cmbCategory != null) cmbCategory.Text = dt.Columns.Contains("Category") && dt.Rows[0]["Category"] != DBNull.Value ? dt.Rows[0]["Category"].ToString() : "";
                    if (dt.Rows[0]["Prix_Achat"] != DBNull.Value)
                        txtPrixAchat.Text = Convert.ToDecimal(dt.Rows[0]["Prix_Achat"], _inv).ToString("0.00", _inv);
                }
            }
            catch { }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_isSaving) return;
                DialogResult = false;
                Close();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F2)
            {
                BtnEditRow_Click(sender, e);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Delete && dgvItems.SelectedItem != null)
            {
                BtnDeleteRow_Click(sender, e);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnSaveInvoice_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnGenerateBarcode_Click(sender, e);
                e.Handled = true;
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                if (e.Key == Key.Down || e.Key == Key.Right)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        e.Handled = true;
                    }
                }
                else if (e.Key == Key.Up || e.Key == Key.Left)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                        e.Handled = true;
                    }
                }
            }
        }
    }
}
