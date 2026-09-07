using System;
using System.Data;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Views
{
    public partial class PurchaseEditDialog : Window
    {
        public string Reference { get; private set; } = "";
        public string CodeBarres { get; private set; } = "";
        public string Designation { get; private set; } = "";
        public string Marque { get; private set; } = "";
        public string Category { get; private set; } = "";
        public string Unite { get; private set; } = "";
        public decimal Quantite { get; private set; }
        public decimal PrixAchat { get; private set; }

        private static readonly NumberStyles _numStyle = NumberStyles.Any;
        private static readonly CultureInfo _inv = CultureInfo.InvariantCulture;

        private readonly int _purchaseId;
        private readonly string _originalNFacture;
        private readonly int? _originalFournisseurId;

        public PurchaseEditDialog(
            int id, int? fournisseurId, string nFacture,
            string reference, string codeBarres, string designation,
            string marque, string category, string unite, decimal quantite, decimal prixAchat)
        {
            InitializeComponent();

            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            _purchaseId = id;
            _originalNFacture = nFacture;
            _originalFournisseurId = fournisseurId;

            DatabaseService.EnsureAchatCategoryColumn();

            var localizedUnits = UnitHelper.GetLocalizedUnitNames();
            cmbUnite.ItemsSource = localizedUnits;

            txtReference.Text = reference;
            txtCodeBarres.Text = codeBarres;
            txtDesignation.Text = designation;
            if (cmbMarque != null) cmbMarque.Text = marque;
            if (cmbCategory != null) cmbCategory.Text = category;
            txtQuantite.Text = quantite.ToString("0.##", _inv);
            txtPrixAchat.Text = prixAchat.ToString("0.00", _inv);

            int idx = localizedUnits.IndexOf(UnitHelper.GetLocalizedName(unite));
            if (idx >= 0) cmbUnite.SelectedIndex = idx;

            Loaded += async (_, _) =>
            {
                ApplyColumnVisibility();
                await LoadBrandsAsync();
                await LoadCategoriesAsync();
                txtReference.Focus();
            };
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

                SetPanelVisibility(pnlReference, colReference, hideRef, 1);
                SetPanelVisibility(pnlBarcode, colBarcode, hideBarcode, 1);
                // Designation is always mandatory — never hides.
                SetPanelVisibility(pnlDesignation, colDesignation, false, 1.5);
                SetPanelVisibility(pnlMarque, colMarque, hidden.ContainsKey("Stock_Marque"), 1);
                SetPanelVisibility(pnlCategory, colCategory, hidden.ContainsKey("Stock_Category"), 1);
                SetPanelVisibility(pnlUnite, colUnite, hidden.ContainsKey("Stock_Unit"), 1);
                SetPanelVisibility(pnlPrixAchat, colPrixAchat, hidden.ContainsKey("Stock_PrixAchat"), 1);
            }
            catch { /* Keep defaults (all visible) on any error */ }
        }

        /// <summary>Collapses the field panel AND its hosting grid column (width 0) so no empty gap is left.</summary>
        private static void SetPanelVisibility(StackPanel? panel, ColumnDefinition? col, bool hide, double starWeight)
        {
            if (panel != null) panel.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            if (col != null) col.Width = hide
                ? new System.Windows.GridLength(0)
                : new System.Windows.GridLength(starWeight, System.Windows.GridUnitType.Star);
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
            catch { }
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
            catch { }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtDesignation.Text))
            {
                MessageBox.Show(Strings.purchase_edit_enter_designation, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtDesignation.Focus();
                return;
            }

            if (!decimal.TryParse(txtQuantite.Text, _numStyle, _inv, out decimal qty) || qty <= 0)
            {
                MessageBox.Show(Strings.purchase_edit_enter_valid_qty, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtQuantite.Focus();
                return;
            }

            if (!decimal.TryParse(txtPrixAchat.Text, _numStyle, _inv, out decimal price) || price < 0)
            {
                MessageBox.Show(Strings.purchase_edit_enter_valid_price, Strings.error_validation, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPrixAchat.Focus();
                return;
            }

            Reference = txtReference.Text.Trim();
            CodeBarres = txtCodeBarres.Text.Trim();
            Designation = txtDesignation.Text.Trim();
            Marque = cmbMarque?.Text?.Trim() ?? "";
            Category = cmbCategory?.Text?.Trim() ?? "";
            Unite = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
            Quantite = qty;
            PrixAchat = price;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Achats SET Code_barres=@codeBarres, Reference=@reference, Designation=@designation, " +
                    "Marque=@marque, Category=@category, Unit=@unit, Prix_Achat=@prixAchat, Quant=@quant " +
                    "WHERE ID_Achats=@id",
                    new[]
                    {
                        new FbParameter("@id", _purchaseId),
                        new FbParameter("@codeBarres", string.IsNullOrWhiteSpace(CodeBarres) ? (object)DBNull.Value : CodeBarres),
                        new FbParameter("@reference", string.IsNullOrWhiteSpace(Reference) ? (object)DBNull.Value : Reference),
                        new FbParameter("@designation", Designation),
                        new FbParameter("@marque", string.IsNullOrWhiteSpace(Marque) ? (object)DBNull.Value : Marque),
                        new FbParameter("@category", string.IsNullOrWhiteSpace(Category) ? (object)DBNull.Value : Category),
                        new FbParameter("@unit", Unite),
                        new FbParameter("@prixAchat", PrixAchat),
                        new FbParameter("@quant", Quantite)
                    });

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.purchase_edit_error_format, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void TxtCodeBarres_TextChanged(object sender, TextChangedEventArgs e)
        {
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !decimal.TryParse(e.Text, _numStyle, _inv, out _);
        }

        private async void TxtReference_TextChanged(object sender, TextChangedEventArgs e)
        {
            string refText = txtReference.Text.Trim();
            if (string.IsNullOrWhiteSpace(refText) || refText.Length < 2) return;

            try
            {
                string sql = "SELECT Code_barres, Designation, Marque, Category, Prix_Achat FROM Stock WHERE Reference = @ref";
                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@ref", refText) });
                if (dt.Rows.Count > 0)
                {
                    if (string.IsNullOrWhiteSpace(txtCodeBarres.Text))
                        txtCodeBarres.Text = dt.Rows[0]["Code_barres"] == DBNull.Value ? "" : dt.Rows[0]["Code_barres"].ToString();
                    if (string.IsNullOrWhiteSpace(txtDesignation.Text))
                        txtDesignation.Text = dt.Rows[0][Designation].ToString();
                    if (string.IsNullOrWhiteSpace(cmbMarque?.Text))
                        cmbMarque.Text = dt.Rows[0]["Marque"] == DBNull.Value ? "" : dt.Rows[0]["Marque"].ToString();
                    if (string.IsNullOrWhiteSpace(cmbCategory?.Text))
                        cmbCategory.Text = dt.Columns.Contains("Category") && dt.Rows[0]["Category"] != DBNull.Value ? dt.Rows[0]["Category"].ToString() : "";
                    if (dt.Rows[0]["Prix_Achat"] != DBNull.Value && txtPrixAchat.Text == 0m.ToString("0.00", _inv))
                        txtPrixAchat.Text = Convert.ToDecimal(dt.Rows[0]["Prix_Achat"], _inv).ToString("0.00", _inv);
                }
            }
            catch { }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
                e.Handled = true;
            }

            if (e.Key == Key.Enter)
            {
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
                var fields = new FrameworkElement[] {
                    txtReference, txtCodeBarres, txtDesignation, cmbMarque!, cmbCategory!,
                    cmbUnite, txtPrixAchat, txtQuantite
                };

                int idx = -1;
                for (int i = 0; i < fields.Length; i++)
                {
                    if (ReferenceEquals(fields[i], focused) || fields[i].IsKeyboardFocusWithin)
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx >= 0)
                {
                    for (int i = idx + 1; i < fields.Length; i++)
                    {
                        if (fields[i].IsVisible && fields[i].IsEnabled)
                        {
                            fields[i].Focus();
                            return;
                        }
                    }
                    BtnSave_Click(sender, e);
                }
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
