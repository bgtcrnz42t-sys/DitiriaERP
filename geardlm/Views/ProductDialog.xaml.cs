using FirebirdSql.Data.FirebirdClient;
using Microsoft.Win32;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;
using System.IO;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class ProductDialog : Window
    {
        // ── Propriétés publiques (lecture seule depuis l'extérieur) ──────────
        public int ProductId { get; private set; } = 0;
        public string ProductReference { get; private set; } = "";
        public string ProductCodeBarres { get; private set; } = "";
        public string ProductDesignation { get; private set; } = "";
        public string ProductMarque { get; private set; } = "";
        public string ProductCategory { get; private set; } = "";
        public string ProductUnite { get; private set; } = "Pcs";
        public decimal Quantite { get; private set; } = 0;
        public decimal StockMin { get; private set; } = 0;
        public decimal PrixAchat { get; private set; } = 0;
        public decimal PrixGros { get; private set; } = 0;
        public decimal PrixDetail { get; private set; } = 0;
        public decimal Prix3 { get; private set; } = 0;
        public decimal Prix4 { get; private set; } = 0;
        public decimal Tva { get; private set; } = 0;
        public decimal SoldePct { get; private set; } = 0;
        public DateTime? SoldeEnd { get; private set; } = null;
        public string ProductImagePath { get; private set; } = "";
        public byte[]? ProductImageData { get; private set; }

        // ── État interne ─────────────────────────────────────────────────────
        /// <summary>Chemin local choisi via OpenFileDialog, pas encore copié.</summary>
        private string? _pendingLocalPath = null;

        /// <summary>True si l'image a déjà été sauvegardée (auto-fetch) → évite double copie.</summary>
        private bool _imageAlreadySaved = false;

        private readonly ImageSearchService _imageService = new();

        private static readonly string ImagesFolder = Path.Combine("Images", "Products");
        private static string ImagesFolderFull => Path.Combine(DatabaseService.DataDir, ImagesFolder);

        /// <summary>Common TVA rates offered in the dropdown (user can still type any rate).</summary>
        private static readonly string[] TvaPresets = { "0", "9", "19" };

        // ── Constructeur : Nouveau produit ───────────────────────────────────
        public ProductDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            EnsureImagesFolder();
            cmbUnite.ItemsSource = UnitHelper.GetLocalizedUnitNames();
            cmbUnite.SelectedIndex = 0;
            RegisterNumericPasteBlockers();

            cmbTva.ItemsSource = TvaPresets;
            cmbTva.SelectedItem = "0";

            lblTitle.Text = Strings.stock_add_product;
            Loaded += async (_, _) =>
            {
                ApplyColumnVisibility();
                txtReference.Focus();
                await ApplyPriceVisibilityAsync();
                await LoadBrandsAsync();
                await LoadCategoriesAsync();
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

                SetPanelVisibility(pnlReference, colRef, hideRef, 1);
                SetPanelVisibility(pnlBarcode, colBarcode, hideBarcode, 1);
                // Designation is always mandatory — never hides.
                SetPanelVisibility(pnlDesignation, colDesignation, false, 1.5);
                SetPanelVisibility(pnlMarque, colMarque, hidden.ContainsKey("Stock_Marque"), 1);
                SetPanelVisibility(pnlCategory, colCategory, hidden.ContainsKey("Stock_Category"), 1.5);

                SetPanelVisibility(pnlUnite, colUnite, hidden.ContainsKey("Stock_Unit"), 1);
                SetPanelVisibility(pnlQuantite, colQuantite, hidden.ContainsKey("Stock_Quant"), 1);
                SetPanelVisibility(pnlStockMin, colStockMin, hidden.ContainsKey("Stock_StockMin"), 1);

                SetPanelVisibility(pnlPrixAchat, colDialogPrixAchat, hidden.ContainsKey("Stock_PrixAchat"), 1);
                SetPanelVisibility(pnlDialogPrixGros, colDialogPrixGros, hidden.ContainsKey("Stock_PrixGros"), 1);
                SetPanelVisibility(pnlPrixDetail, colDialogPrixDetail, hidden.ContainsKey("Stock_PrixDetail"), 1);

                bool hideTva = hidden.ContainsKey("Stock_TVA");
                if (pnlDialogTva != null) pnlDialogTva.Visibility = hideTva ? Visibility.Collapsed : Visibility.Visible;
                if (colDialogTva != null)
                    colDialogTva.Width = hideTva ? new GridLength(0) : GridLength.Auto;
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

        private void TxtCodeBarres_TextChanged(object sender, TextChangedEventArgs e)
        {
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
                if (cmbMarque == null) return;
                cmbMarque.ItemsSource = items;
            }
            catch
            {
                // Marque column missing or offline — editable box still usable.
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
                if (cmbCategory == null) return;
                cmbCategory.ItemsSource = items;
            }
            catch
            {
                // Category column missing or offline — editable box still usable.
            }
        }

        private async Task ApplyPriceVisibilityAsync()
        {
            try
            {
                var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 ShowPrice3, ShowPrice4 FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    var r = dt.Rows[0];
                    bool showP3 = dt.Columns.Contains("ShowPrice3") && Convert.ToBoolean(r["ShowPrice3"]);
                    bool showP4 = dt.Columns.Contains("ShowPrice4") && Convert.ToBoolean(r["ShowPrice4"]);
                    if (pnlDialogPrix3 != null)
                        pnlDialogPrix3.Visibility = showP3 ? Visibility.Visible : Visibility.Collapsed;
                    if (pnlDialogPrix4 != null)
                        pnlDialogPrix4.Visibility = showP4 ? Visibility.Visible : Visibility.Collapsed;
                    if (colDialogPrix3 != null)
                        colDialogPrix3.Width = showP3 ? new GridLength(1, System.Windows.GridUnitType.Star) : new GridLength(0);
                    if (colDialogPrix4 != null)
                        colDialogPrix4.Width = showP4 ? new GridLength(1, System.Windows.GridUnitType.Star) : new GridLength(0);
                }

                bool discountOn = await DatabaseService.IsDiscountEnabledAsync();
                if (pnlSoldeRow != null)
                    pnlSoldeRow.Visibility = discountOn ? Visibility.Visible : Visibility.Collapsed;
            }
            catch
            {
                try { await DatabaseService.ExecuteAsync("ALTER TABLE AppSettings ADD ShowPrice3 SMALLINT DEFAULT 1"); } catch { }
                try { await DatabaseService.ExecuteAsync("ALTER TABLE AppSettings ADD ShowPrice4 SMALLINT DEFAULT 1"); } catch { }
            }
        }

        // ── Bouton : Nouveau (Ctrl+N) ────────────────────────────────────────
        private void BtnNew_Click(object sender, RoutedEventArgs e)
        {
            // Réinitialiser les champs
            txtReference.Text = "";
            txtCodeBarres.Text = "";
            txtDesignation.Text = "";
            if (cmbMarque != null) cmbMarque.Text = "";
            if (cmbCategory != null) cmbCategory.Text = "";
            txtQuantite.Text = "";
            txtStockMin.Text = "";
            txtPrixAchat.Text = "0";
            txtPrixGros.Text = "0";
            txtPrixDetail.Text = "0";
            txtPrix3.Text = "0";
            txtPrix4.Text = "0";
            cmbTva.SelectedItem = "0";
            if (txtSoldePct != null) txtSoldePct.Text = "0";
            if (dpSoldeEnd != null) dpSoldeEnd.SelectedDate = null;
            if (cmbUnite.Items.Count > 0) cmbUnite.SelectedIndex = 0;

            // Réinitialiser l'image
            imgProduct.Source = null;
            txtNoImage.Visibility = Visibility.Visible;
            _pendingLocalPath = null;
            _imageAlreadySaved = false;
            ProductImagePath = "";
            ProductImageData = null;

            // Remettre le titre à "Ajouter"
            lblTitle.Text = Strings.stock_add_product;
            ProductId = 0;

            txtReference.Focus();
        }

        // ── Constructeur : Modification ──────────────────────────────────────
        public ProductDialog(
            int id, string reference, string codeBarres,
            string designation, string marque, string category, string unite,
            decimal quantite, decimal stockMin,
            decimal prixAchat, decimal prixGros, decimal prixDetail,
            decimal prix3, decimal prix4, decimal tva,
            byte[]? imageData,
            decimal soldePct = 0m, DateTime? soldeEnd = null) : this()
        {
            ProductId = id;
            ProductReference = reference;
            ProductMarque = marque;
            ProductCategory = category;
            ProductImageData = imageData;
            ProductImagePath = "";

            txtReference.Text = reference;
            txtCodeBarres.Text = codeBarres;
            txtDesignation.Text = designation;
            if (cmbMarque != null) cmbMarque.Text = marque;
            if (cmbCategory != null) cmbCategory.Text = category;
            txtQuantite.Text = quantite.ToString("0.##");
            txtStockMin.Text = stockMin.ToString();
            txtPrixAchat.Text = prixAchat.ToString("0.00");
            txtPrixGros.Text = prixGros.ToString("0.00");
            txtPrixDetail.Text = prixDetail.ToString("0.00");
            txtPrix3.Text = prix3.ToString("0.00");
            txtPrix4.Text = prix4.ToString("0.00");
            cmbTva.Text = tva.ToString("0.##");
            if (txtSoldePct != null) txtSoldePct.Text = soldePct.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (dpSoldeEnd != null) dpSoldeEnd.SelectedDate = soldeEnd;

            var units = cmbUnite.ItemsSource as System.Collections.Generic.List<string>;
            int idx = units?.IndexOf(UnitHelper.GetLocalizedName(unite)) ?? -1;
            if (idx >= 0) cmbUnite.SelectedIndex = idx;

            if (imageData != null && imageData.Length > 0)
                TryDisplayFromBytes(imageData);

            txtQuantite.IsReadOnly = true;
            txtQuantite.Background = new SolidColorBrush(Color.FromRgb(240, 240, 240));
            txtQuantite.ToolTip = Strings.stock_qty_readonly;

            lblTitle.Text = Strings.stock_edit_product;
        }

        // ── Bouton : Choisir image locale ────────────────────────────────────
        private void BtnSelectImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp",
                Title = Strings.stock_dialog_choose_image
            };
            if (dlg.ShowDialog(this) != true) return;

            _pendingLocalPath = dlg.FileName;
            _imageAlreadySaved = false;
            TryDisplayFromFullPath(dlg.FileName);
        }

        // ── Bouton : Recherche automatique ───────────────────────────────────
        private async void BtnAutoFetchImage_Click(object sender, RoutedEventArgs e)
        {
            var designation = txtDesignation.Text.Trim();
            var marque = cmbMarque?.Text?.Trim() ?? "";
            var reference = txtReference.Text.Trim();

            if (string.IsNullOrWhiteSpace(designation) && string.IsNullOrWhiteSpace(reference))
            {
                MessageBox.Show(
                    Strings.stock_dialog_fetch_missing,
                    Strings.stock_dialog_field_required_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetFetchingState(true, Strings.stock_dialog_fetch_open);
            try
            {
                var dialog = new ImageSelectionDialog();
                dialog.Owner = this;

                // Set search params and show dialog
                dialog.SetSearchParams(reference, designation, marque);

                if (dialog.ShowDialog() == true && (!string.IsNullOrEmpty(dialog.SelectedUrl) || dialog.SelectedImageData != null))
                {
                    byte[]? imageData;

                    if (dialog.SelectedImageData != null)
                    {
                        // Image was pasted from clipboard — use directly
                        imageData = dialog.SelectedImageData;
                    }
                    else
                    {
                        // Télécharger l'image depuis l'URL
                        imageData = await _imageService.DownloadImageAsync(dialog.SelectedUrl ?? "");
                    }

                    if (imageData == null)
                    {
                        lblFetchStatus.Text = Strings.stock_dialog_download_error;
                        return;
                    }

                    // Convertir en JPG unifié et garder en mémoire
                    byte[] pngData = _imageService.ConvertToJpg(imageData);

                    ProductImageData = pngData;
                    _pendingLocalPath = null;
                    _imageAlreadySaved = true;

                    TryDisplayFromBytes(pngData);
                    lblFetchStatus.Text = Strings.stock_dialog_fetch_success;
                }
            }
            catch (Exception ex)
            {
                lblFetchStatus.Text = string.Format(Strings.stock_dialog_error_prefix, ex.Message);
                MessageBox.Show(string.Format(Strings.stock_dialog_search_error, ex.Message),
                    Strings.stock_dialog_error_fetch_title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetFetchingState(false, "");
            }
        }

        // ── Bouton : Enregistrer ─────────────────────────────────────────────
        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {

            // Validation des champs obligatoires
            bool refHidden = pnlReference != null && pnlReference.Visibility == Visibility.Collapsed;
            if (refHidden)
            {
                if (string.IsNullOrWhiteSpace(txtCodeBarres.Text))
                {
                    ShowFieldError(txtCodeBarres, Strings.stock_dialog_ref_or_barcode_required);
                    txtCodeBarres.Focus(); return;
                }
            }
            else if (string.IsNullOrWhiteSpace(txtReference.Text))
            {
                ShowFieldError(txtReference, Strings.stock_dialog_ref_required);
                txtReference.Focus(); return;
            }
            if (string.IsNullOrWhiteSpace(txtDesignation.Text))
            {
                ShowFieldError(txtDesignation, Strings.stock_dialog_designation_required);
                txtDesignation.Focus(); return;
            }

            // Vérifier les doublons
            if (!refHidden && !await IsReferenceUniqueAsync(txtReference.Text.Trim(), ProductId))
            {
                ShowFieldError(txtReference, Strings.stock_dialog_ref_exists);
                txtReference.Focus(); return;
            }

            if (!string.IsNullOrWhiteSpace(txtCodeBarres.Text) && !await IsBarcodeUniqueAsync(txtCodeBarres.Text.Trim(), ProductId))
            {
                ShowFieldError(txtCodeBarres, Strings.stock_dialog_barcode_exists_dialog);
                txtCodeBarres.Focus(); return;
            }

            // Parsing numérique (accepte virgule ou point)
            ParseDecimal(txtQuantite.Text, out decimal quantite);
            ParseDecimal(txtStockMin.Text, out decimal stockMin);
            ParseDecimal(txtPrixAchat.Text, out decimal prixAchat);
            ParseDecimal(txtPrixGros.Text, out decimal prixGros);
            ParseDecimal(txtPrixDetail.Text, out decimal prixDetail);
            ParseDecimal(txtPrix3.Text, out decimal prix3);
            ParseDecimal(txtPrix4.Text, out decimal prix4);
            ParseDecimal(cmbTva.Text, out decimal tva);
            decimal soldePct = 0m;
            if (txtSoldePct != null) ParseDecimal(txtSoldePct.Text, out soldePct);
            if (soldePct < 0m || soldePct > 100m)
            {
                ShowFieldError(txtSoldePct!, Strings.solde_pct_range_err);
                txtSoldePct?.Focus(); return;
            }

            // Vérifier les valeurs
            if (quantite < 0)
            {
                ShowFieldError(txtQuantite, Strings.stock_dialog_qty_negative);
                txtQuantite.Focus(); return;
            }
            if (stockMin < 0)
            {
                ShowFieldError(txtStockMin, Strings.stock_dialog_min_stock_negative);
                txtStockMin.Focus(); return;
            }
            if (prixAchat <= 0)
            {
                ShowFieldError(txtPrixAchat, Strings.stock_dialog_purchase_price_negative);
                txtPrixAchat.Focus(); return;
            }
            if (pnlDialogPrixGros.Visibility == Visibility.Visible && prixGros <= 0)
            {
                ShowFieldError(txtPrixGros, Strings.stock_dialog_wholesale_price_negative);
                txtPrixGros.Focus(); return;
            }
            if (prixDetail <= 0)
            {
                ShowFieldError(txtPrixDetail, ModeStrings.RetailPriceNegative);
                txtPrixDetail.Focus(); return;
            }
            if (tva < 0)
            {
                ShowFieldError(cmbTva, Strings.stock_dialog_tva_negative);
                cmbTva.Focus(); return;
            }

            // Charger l'image locale en mémoire si non déjà sauvegardée
            if (_pendingLocalPath != null && !_imageAlreadySaved)
            {
                ProductImageData = File.ReadAllBytes(_pendingLocalPath);
                ProductImagePath = "";
            }

            // Optimiser l'image : conversion en JPG unifié (dimension max 800, qualité 82)
            // afin de réduire l'empreinte en base de données.
            if (ProductImageData != null && ProductImageData.Length > 0)
            {
                ProductImageData = ImageOptimizer.ConvertToJpg(ProductImageData);
            }

            // Affecter les propriétés
            ProductReference = txtReference.Text.Trim();
            ProductCodeBarres = txtCodeBarres.Text.Trim();
            ProductDesignation = txtDesignation.Text.Trim();
            ProductMarque = cmbMarque?.Text?.Trim() ?? "";
            ProductCategory = cmbCategory?.Text?.Trim() ?? "";
            ProductUnite = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
            Quantite = quantite;
            StockMin = stockMin;
            PrixAchat = prixAchat;
            PrixGros = prixGros;
            PrixDetail = prixDetail;
            Prix3 = prix3;
            Prix4 = prix4;
            Tva = tva;
            SoldePct = Math.Round(soldePct, 2);
            SoldeEnd = soldePct > 0m ? dpSoldeEnd?.SelectedDate : null;

            DialogResult = true;
            Close();
        }

        // ── Vérification des doublons ────────────────────────────────────────────
        /// <summary>
        /// Vérifie si la Reference est unique (n'existe pas pour un autre produit)
        /// </summary>
        private async Task<bool> IsReferenceUniqueAsync(string reference, int? excludeId = null)
        {
            try
            {
                string query = "SELECT COUNT(*) FROM Stock WHERE Reference = @ref";
                var parms = new System.Collections.Generic.List<FbParameter>
                {
                    new FbParameter("@ref", reference)
                };
                if (excludeId.HasValue)
                {
                    query += " AND ID_Article != @id";
                    parms.Add(new FbParameter("@id", excludeId.Value));
                }

                long count = await DatabaseService.ExecuteScalarAsync<long>(query, parms.ToArray());
                return count == 0;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Vérifie si le code-barres est unique (n'existe pas pour un autre produit)
        /// </summary>
        private async Task<bool> IsBarcodeUniqueAsync(string barcode, int? excludeId = null)
        {
            try
            {
                string query = "SELECT COUNT(*) FROM Stock WHERE Code_barres = @cb AND Code_barres IS NOT NULL AND Code_barres != ''";
                var parms = new System.Collections.Generic.List<FbParameter>
                {
                    new FbParameter("@cb", barcode)
                };
                if (excludeId.HasValue)
                {
                    query += " AND ID_Article != @id";
                    parms.Add(new FbParameter("@id", excludeId.Value));
                }

                long count = await DatabaseService.ExecuteScalarAsync<long>(query, parms.ToArray());
                return count == 0;
            }
            catch
            {
                return true;
            }
        }

        // ── Affichage d'erreur dans le champ ─────────────────────────────────────
        private void ShowFieldError(Control field, string message)
        {
            // Faire clignoter le champ en rouge
            var originalBorder = field.BorderBrush;
            var originalThickness = field.BorderThickness;

            field.BorderBrush = Brushes.Red;
            field.BorderThickness = new Thickness(2);

            // Restaurer la couleur d'origine après une seconde
            Task.Delay(1500).ContinueWith(_ =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    field.BorderBrush = originalBorder;
                    field.BorderThickness = originalThickness;
                });
            });

            MessageBox.Show(this, message, Strings.stock_dialog_validation_title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        { DialogResult = false; Close(); }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        // ── Clavier ──────────────────────────────────────────────────────────
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            { BtnCancel_Click(sender, e); e.Handled = true; return; }

            // Alt + Arrows for navigation
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                if (e.Key == Key.Down || e.Key == Key.Right)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        e.Handled = true;
                        return;
                    }
                }
                else if (e.Key == Key.Up || e.Key == Key.Left)
                {
                    if (FocusManager.GetFocusedElement(this) is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                        e.Handled = true;
                        return;
                    }
                }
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

                if (focused == btnSave)
                {
                    BtnSave_Click(sender, e);
                    return;
                }

                // Ordered list of the editable fields — skip any that are hidden by column visibility.
                var fields = new FrameworkElement?[] {
                    txtReference, txtCodeBarres, txtDesignation, cmbMarque, cmbCategory,
                    cmbUnite, txtQuantite, txtStockMin, txtPrixAchat, txtPrixGros, txtPrixDetail,
                    cmbTva, txtPrix3, txtPrix4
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
                    BtnSave_Click(sender, e);
                }
                return;
            }

            if (e.Key == Key.S && e.KeyboardDevice.Modifiers == ModifierKeys.Control)
            { BtnSave_Click(sender, e); e.Handled = true; return; }

            if (e.Key == Key.N && e.KeyboardDevice.Modifiers == ModifierKeys.Control)
            { BtnNew_Click(sender, e); e.Handled = true; return; }

            if (e.Key == Key.G && e.KeyboardDevice.Modifiers == ModifierKeys.Control)
            { BtnGenerateBarcode_Click(sender, e); e.Handled = true; return; }

            if (e.Key == Key.A && e.KeyboardDevice.Modifiers == ModifierKeys.Control)
            { BtnAutoFetchImage_Click(sender, e); e.Handled = true; return; }

            if (e.Key == Key.I && e.KeyboardDevice.Modifiers == ModifierKeys.Control)
            { BtnSelectImage_Click(sender, e); e.Handled = true; return; }
        }

        // ── Classe RelayCommand pour les raccourcis clavier ──────────────────────
        private class RelayCommand : ICommand
        {
            private readonly Action<object?> _execute;
            private readonly Func<object?, bool>? _canExecute;

            public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
            {
                _execute = execute ?? throw new ArgumentNullException(nameof(execute));
                _canExecute = canExecute;
            }

#pragma warning disable CS0067 // Required by ICommand
            public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067

            public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

            public void Execute(object? parameter) => _execute(parameter);
        }

        // ── Validation saisie numérique ──────────────────────────────────────
        private void NumericField_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
                tb.Dispatcher.BeginInvoke(new Action(() => tb.SelectAll()));
        }

        // ── Étirement des champs de prix avec le contenu ────────────────────
        // Grows the hosting grid column as the typed price gets wider, so long
        // prices are never clipped. The pricing row sits in a horizontal
        // ScrollViewer, so oversized content scrolls instead of squeezing.
        private void PriceField_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            ColumnDefinition? col = tb.Name switch
            {
                nameof(txtPrixAchat) => colDialogPrixAchat,
                nameof(txtPrixGros) => colDialogPrixGros,
                nameof(txtPrixDetail) => colDialogPrixDetail,
                nameof(txtPrix3) => colDialogPrix3,
                nameof(txtPrix4) => colDialogPrix4,
                _ => null
            };
            if (col == null) return;

            if (tb.Text.Length == 0)
            {
                col.MinWidth = 110;
                return;
            }
            var formatted = new System.Windows.Media.FormattedText(
                tb.Text,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection,
                new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                tb.FontSize,
                System.Windows.Media.Brushes.Black,
                1.0);
            double desired = formatted.WidthIncludingTrailingWhitespace + 24;
            col.MinWidth = Math.Min(Math.Max(desired, 110), 320);
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is not TextBox tb) return;
            string selectedUnit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
            bool allowDec = UnitHelper.AllowDecimals(selectedUnit);
            foreach (char c in e.Text)
            {
                if (c == '-')
                {
                    e.Handled = true;
                    return;
                }
                if (!char.IsDigit(c) && (!allowDec || (c != '.' && c != ',')))
                { e.Handled = true; return; }
            }

            if (allowDec)
            {
                bool hasSep = tb.Text.Contains('.') || tb.Text.Contains(',');
                if ((e.Text == "." || e.Text == ",") && hasSep)
                    e.Handled = true;
            }
        }

        private void NumericPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetData(typeof(string)) is string text)
            {
                if (text.Contains("-"))
                {
                    e.CancelCommand();
                    return;
                }
                string selectedUnit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
                bool allowDec = UnitHelper.AllowDecimals(selectedUnit);
                if (!text.All(c => char.IsDigit(c) || (allowDec && (c == '.' || c == ','))))
                    e.CancelCommand();
            }
            else e.CancelCommand();
        }

        private void RegisterNumericPasteBlockers()
        {
            DataObject.AddPastingHandler(txtQuantite, NumericPaste);
            DataObject.AddPastingHandler(txtStockMin, NumericPaste);
            DataObject.AddPastingHandler(txtPrixAchat, NumericPaste);
            DataObject.AddPastingHandler(txtPrixGros, NumericPaste);
            DataObject.AddPastingHandler(txtPrixDetail, NumericPaste);
            DataObject.AddPastingHandler(cmbTva, TvaPaste);
        }

        // ── Validation TVA ─────────────────────────────────────────────────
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

        private void CmbUnite_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string unit = UnitHelper.GetEnglishName(cmbUnite.SelectedItem?.ToString() ?? "");
            if (!UnitHelper.AllowDecimals(unit))
            {
                if (decimal.TryParse(txtQuantite.Text, out decimal qty))
                    txtQuantite.Text = Math.Round(qty, 0).ToString("0");
                if (decimal.TryParse(txtStockMin.Text, out decimal min))
                    txtStockMin.Text = Math.Round(min, 0).ToString("0");
            }
        }

        // ── Helpers affichage image ──────────────────────────────────────────
        private void TryDisplayFromRelativePath(string relative)
        {
            var full = Path.IsPathRooted(relative)
                ? relative
                : Path.Combine(AppContext.BaseDirectory, relative);
            TryDisplayFromFullPath(full);
        }

        private void TryDisplayFromFullPath(string fullPath)
        {
            if (!File.Exists(fullPath)) return;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                imgProduct.Source = bmp;
                txtNoImage.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        private void TryDisplayFromBytes(byte[] data)
        {
            try
            {
                using var ms = new MemoryStream(data);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = ms;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                imgProduct.Source = bmp;
                txtNoImage.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        // ── Génération du code-barres ────────────────────────────────────
        private void BtnGenerateBarcode_Click(object sender, RoutedEventArgs e)
        {
            string barcode = GenerateBarcode(ProductId);
            txtCodeBarres.Text = barcode;
        }

        private string GenerateBarcode(int productId)
        {
            // Use 613 prefix (Algeria) + productId + random check
            long baseNum = 613000000000L + (productId * 1000) + new Random().Next(100, 999);
            string baseStr = baseNum.ToString().Substring(0, 12);
            return GenerateEAN13FromBase(baseStr);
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

        // ── Helpers image fichier ────────────────────────────────────────────
        private static string CopyImageToFolder(string sourcePath, string reference)
        {
            EnsureImagesFolder();
            var ext = Path.GetExtension(sourcePath);
            var fileName = $"{SanitizeFileName(reference)}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}";
            var dest = Path.Combine(ImagesFolderFull, fileName);
            File.Copy(sourcePath, dest, overwrite: true);
            return Path.Combine(ImagesFolder, fileName).Replace("\\", "/");
        }

        private static void EnsureImagesFolder()
        {
            if (!Directory.Exists(ImagesFolderFull))
                Directory.CreateDirectory(ImagesFolderFull);
        }

        private static string SanitizeFileName(string name)
            => string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();

        private static void ParseDecimal(string text, out decimal result)
            => decimal.TryParse(
                text.Replace(',', '.'),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out result);

        // ── État chargement ──────────────────────────────────────────────────
        private void SetFetchingState(bool fetching, string statusMsg)
        {
            progressRing.Visibility = fetching ? Visibility.Visible : Visibility.Collapsed;
            lblFetchStatus.Visibility = Visibility.Visible;
            lblFetchStatus.Text = statusMsg;
            btnAutoFetchImage.IsEnabled = !fetching;
            btnSelectImage.IsEnabled = !fetching;
            btnSave.IsEnabled = !fetching;

            if (!fetching && string.IsNullOrEmpty(statusMsg))
                lblFetchStatus.Visibility = Visibility.Collapsed;
        }
    }
}
