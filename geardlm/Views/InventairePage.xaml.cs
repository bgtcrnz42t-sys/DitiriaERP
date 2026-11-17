using FirebirdSql.Data.FirebirdClient;
using MahApps.Metro.IconPacks;
using Nexus.Resources;
using Nexus.Services;
using System.ComponentModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class InventairePage : Page, IRefreshableTab
    {
        private List<InventaireItem> _items = new();
        private List<InventaireItem> _allItems = new();
        private string? _currentSearch;

        public static readonly DependencyProperty SessionActiveProperty =
            DependencyProperty.Register("SessionActive", typeof(bool), typeof(InventairePage), new PropertyMetadata(false, OnSessionActiveChanged));

        private static void OnSessionActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is InventairePage page)
            {
                bool session = (bool)e.NewValue;
                if (page.colTime != null) page.colTime.Visibility = session ? Visibility.Collapsed : Visibility.Visible;
                if (page.colUser != null) page.colUser.Visibility = session ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        public bool SessionActive
        {
            get => (bool)GetValue(SessionActiveProperty);
            set => SetValue(SessionActiveProperty, value);
        }

        public InventairePage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            colTime.Visibility = Visibility.Visible;
            colUser.Visibility = Visibility.Visible;
            Loaded += InventairePage_Loaded;
        }

        private async void InventairePage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;

            if (cmbStatusFilter.SelectedIndex == -1)
            {
                cmbStatusFilter.SelectedIndex = 0;
            }

            _items.Clear();
            _allItems.Clear();
            dgvInventaire.ItemsSource = null;
            UpdateStats();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;

            this.Focusable = true;
            this.Focus();
            Loaded -= InventairePage_Loaded;

            pnlLoading.Visibility = Visibility.Visible;
            try
            {
                await LoadLastInventaireAsync();
                LoadStatusFilter();
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded || SessionActive) return;
            await LoadLastInventaireAsync();
            LoadStatusFilter();
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private async Task LoadLastInventaireAsync()
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    @"SELECT FIRST 500 i.*, u.FullName as UserName 
                      FROM Inventaire i 
                      LEFT JOIN Users u ON i.UserID = u.UserID 
                      ORDER BY i.Id_Inventaire DESC"
                );

                _allItems = new List<InventaireItem>();
                foreach (DataRow r in dt.Rows)
                {
                    var item = new InventaireItem
                    {
                        Id = ToInt(r["ID_Article"]),
                        IdInventaire = r.Table.Columns.Contains("Id_Inventaire") ? ToInt(r["Id_Inventaire"]) : 0,
                        Reference = ToStr(r["Reference"]),
                        Designation = ToStr(r["Designation"]),
                        Marque = ToStr(r["Marque"]),
                        StockSysteme = ToDec(r["Systeme"]),
                        StockPhysique = ToDec(r["Physique"]),
                        Ecart = ToDec(r["Ecart"]),
                        Notes = ToStr(r["Notes"]),
                        UserName = ToStr(r["UserName"]),
                        StatusFromDb = ToStr(r["Status"])
                    };
                    if (r.Table.Columns.Contains("DateInventaire") && r["DateInventaire"] != DBNull.Value)
                    {
                        if (r["DateInventaire"] is DateTime dtInv)
                            item.DateInventaire = dtInv;
                    }
                    _allItems.Add(item);
                }

                _allItems = _allItems.OrderByDescending(i => i.DateInventaire).ThenByDescending(i => i.IdInventaire).ToList();

                ApplyStatusFilter();
                dgvInventaire.IsReadOnly = true;
                SessionActive = false;

                UpdateStats();
                lblStatusText.Text = Strings.inv_readonly_preview;
            }
            catch { }
        }

        private async void BtnActualiser_Click(object sender, RoutedEventArgs e)
        {
            pnlLoading.Visibility = Visibility.Visible;
            try
            {
                if (SessionActive)
                {
                    await LoadDataForSessionAsync();
                }
                else
                {
                    await LoadLastInventaireAsync();
                    LoadStatusFilter();
                }
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? string.Empty : Convert.ToString(v) ?? string.Empty;
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);

        private void Page_KeyDown(object sender, KeyEventArgs e)
        {
            // Global Shortcuts
            switch (e.Key)
            {
                case Key.F2: // Nouveau
                    e.Handled = true;
                    BtnNouveauInventaire_Click(sender, e);
                    break;
                case Key.F5: // Actualiser
                    e.Handled = true;
                    BtnActualiser_Click(sender, e);
                    break;
                case Key.F: // Search
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        txtSearch.Focus();
                        txtSearch.SelectAll();
                    }
                    break;

            }
        }

        private void FocusSearchBox()
        {
            Dispatcher.BeginInvoke(() =>
            {
                txtSearch.Focus();
                Keyboard.Focus(txtSearch);
            }, System.Windows.Threading.DispatcherPriority.Input);
        }

        private async Task LoadDataForSessionAsync()
        {
            try
            {
                string query = @"SELECT 
                        s.ID_Article,
                        s.Reference,
                        s.Designation,
                        COALESCE(s.Quant, 0) as StockSysteme,
                        s.Marque,
                        COALESCE(s.Code_barres, '') as Code_barres
                    FROM Stock s
                    ORDER BY s.Reference";

                var dt = await DatabaseService.QueryAsync(query);

                _items = new List<InventaireItem>();
                int loadedCount = 0;

                foreach (DataRow row in dt.Rows)
                {
                    try
                    {
                        _items.Add(new InventaireItem
                        {
                            Id = row["ID_Article"] != DBNull.Value ? Convert.ToInt32(row["ID_Article"]) : 0,
                            Reference = row["Reference"]?.ToString() ?? "",
                            Designation = row["Designation"]?.ToString() ?? "",
                            StockSysteme = row["StockSysteme"] != DBNull.Value ? Convert.ToDecimal(row["StockSysteme"]) : 0,
                            Marque = row["Marque"]?.ToString() ?? "",
                            CodeBarres = row["Code_barres"]?.ToString() ?? ""
                        });
                        loadedCount++;
                    }
                    catch { }
                }

                dgvInventaire.ItemsSource = _items;
                UpdateStats();

                if (loadedCount == 0)
                {
                    MessageBox.Show(Strings.inv_no_articles_msg,
                        Strings.inv_attention, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.inv_load_error, ex.Message), Strings.inv_error,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string? GetSelectedStatus()
        {
            if (cmbStatusFilter.SelectedItem is ComboBoxItem item)
            {
                string? tag = item.Tag?.ToString();
                if (!string.IsNullOrEmpty(tag) && tag != "ALL")
                {
                    return tag;
                }
            }
            return null;
        }

        private void ApplyStatusFilter()
        {
            string? selectedStatus = GetSelectedStatus();
            if (!string.IsNullOrEmpty(selectedStatus))
            {
                _items = _allItems.Where(i => i.StatusFromDb == selectedStatus).ToList();
            }
            else
            {
                _items = new List<InventaireItem>(_allItems);
            }

            // Re-apply search if active
            if (!string.IsNullOrWhiteSpace(_currentSearch))
            {
                string search = _currentSearch.ToLower();
                _items = _items.Where(i =>
                    i.Reference.ToLower().Contains(search) ||
                    i.Designation.ToLower().Contains(search) ||
                    i.CodeBarres.ToLower().Contains(search) ||
                    i.Id.ToString().Contains(search)
                ).ToList();
            }

            dgvInventaire.ItemsSource = _items;
            dgvInventaire.Items.Refresh();
            UpdateStats();
        }

        private void LoadStatusFilter()
        {
            try
            {
                string? selectedTag = (cmbStatusFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";

                cmbStatusFilter.SelectionChanged -= CmbStatusFilter_SelectionChanged;
                cmbStatusFilter.Items.Clear();
                cmbStatusFilter.Items.Add(new ComboBoxItem { Content = Strings.inv_filter_all, Tag = "ALL", IsSelected = (selectedTag == "ALL") });
                cmbStatusFilter.Items.Add(new ComboBoxItem { Content = Strings.inv_status_pending, Tag = "Pending", IsSelected = (selectedTag == "Pending") });
                cmbStatusFilter.Items.Add(new ComboBoxItem { Content = Strings.inv_status_validated, Tag = "Validated", IsSelected = (selectedTag == "Validated") });
                cmbStatusFilter.Items.Add(new ComboBoxItem { Content = Strings.inv_status_rejected, Tag = "Rejected", IsSelected = (selectedTag == "Rejected") });

                if (selectedTag != "ALL" && selectedTag != "Pending" && selectedTag != "Validated" && selectedTag != "Rejected")
                    cmbStatusFilter.SelectedIndex = 0;

                cmbStatusFilter.SelectionChanged += CmbStatusFilter_SelectionChanged;
            }
            catch { }
        }

        private void UpdateStats()
        {
            var source = SessionActive ? _items : (_allItems.Count > 0 ? _allItems : _items);

            if (source.Count == 0)
            {
                lblProgress.Text = Strings.inv_no_active_session;
                lblMatchCount.Text = string.Format(Strings.inv_matched, 0);
                lblDiffCount.Text = string.Format(Strings.inv_differences, 0);

                if (lblStatusProgress != null) lblStatusProgress.Text = Strings.inv_no_session;
                if (lblStatusEcarts != null) lblStatusEcarts.Text = string.Format(Strings.inv_differences, 0);
                return;
            }

            int total = source.Count;
            int counted = source.Count(i => i.StockPhysique.HasValue);
            int matched = source.Count(i => i.StockPhysique.HasValue && i.Ecart == 0);
            int diff = source.Count(i => i.StockPhysique.HasValue && i.Ecart != 0);

            lblProgress.Text = string.Format(Strings.inv_progress, counted, total);
            lblMatchCount.Text = string.Format(Strings.inv_matched, matched);
            lblDiffCount.Text = string.Format(Strings.inv_differences, diff);

            if (lblStatusProgress != null) lblStatusProgress.Text = string.Format(Strings.inv_progress, counted, total);
            if (lblStatusEcarts != null) lblStatusEcarts.Text = string.Format(Strings.inv_differences, diff);

            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = source.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;

            _currentSearch = txtSearch.Text.Trim();

            List<InventaireItem> source = SessionActive ? _items : _allItems;
            if (string.IsNullOrEmpty(_currentSearch))
            {
                dgvInventaire.ItemsSource = source;
                if (pnlEmptyState != null)
                    pnlEmptyState.Visibility = source.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            string search = _currentSearch.ToLower();
            var filtered = source.Where(i =>
                i.Reference.ToLower().Contains(search) ||
                i.Designation.ToLower().Contains(search) ||
                i.CodeBarres.ToLower().Contains(search) ||
                i.Id.ToString().Contains(search)
            ).ToList();

            dgvInventaire.ItemsSource = filtered;

            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (filtered.Count > 0)
            {
                dgvInventaire.SelectedItem = filtered[0];
                dgvInventaire.ScrollIntoView(filtered[0]);
            }
        }

        private void CmbStatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!SessionActive && _allItems.Count > 0)
            {
                ApplyStatusFilter();
            }
        }

        private async void BtnNouveauInventaire_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = MessageBox.Show(
                    Strings.inv_new_session_confirm,
                    Strings.inv_new_session_title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    pnlLoading.Visibility = Visibility.Visible;
                    try
                    {
                        SessionActive = true;
                        dgvInventaire.IsReadOnly = true;
                        cmbStatusFilter.IsEnabled = false;

                        await LoadDataForSessionAsync();

                        btnSauvegarder.IsEnabled = true;
                        btnSauvegarder.Opacity = 1.0;
                        btnNouveauInventaire.IsEnabled = false;
                        btnNouveauInventaire.Opacity = 0.5;
                        btnActualiser.IsEnabled = false;
                        btnActualiser.Opacity = 0.5;

                        txtSearch.Clear();
                        UpdateStats();

                        MessageBox.Show(Strings.inv_session_started_msg,
                            Strings.inv_session_started_title, MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    finally
                    {
                        pnlLoading.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.inv_error_critical, ex.Message, ex.StackTrace ?? ""), Strings.inv_error,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnSauvegarder_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionActive)
            {
                MessageBox.Show(Strings.inv_no_active_session_msg, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SessionActive = false;
            cmbStatusFilter.IsEnabled = true;
            btnSauvegarder.IsEnabled = false;
            btnSauvegarder.Opacity = 0.5;
            btnNouveauInventaire.IsEnabled = true;
            btnNouveauInventaire.Opacity = 1.0;
            btnActualiser.IsEnabled = true;
            btnActualiser.Opacity = 1.0;

            _currentSearch = null;
            txtSearch.Clear();
            pnlLoading.Visibility = Visibility.Visible;
            try
            {
                await LoadLastInventaireAsync();
                LoadStatusFilter();
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        // StockPhysique editing is done exclusively through the dialog (double-click).
        // Direct cell editing in the DataGrid is ignored to avoid duplication.

        private void DgvInventaire_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (!SessionActive) return;

            if (e.EditAction == DataGridEditAction.Commit)
            {
                // Calculate ecart if needed
                if (e.Row.Item is InventaireItem item)
                {
                    item.CalculateEcart();
                }

                // Refresh display after edit
                Dispatcher.BeginInvoke(() =>
                {
                    UpdateStats();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private async void DgvInventaire_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (dgvInventaire.SelectedItem is not InventaireItem selectedItem) return;

            if (!SessionActive)
            {
                var infoDialog = new InventaireInfoDialog(
                    selectedItem.IdInventaire,
                    selectedItem.Id,
                    selectedItem.Reference,
                    selectedItem.Designation,
                    selectedItem.Marque,
                    selectedItem.StockSysteme,
                    selectedItem.StockPhysique,
                    selectedItem.Ecart,
                    selectedItem.UserName,
                    selectedItem.StatusFromDb,
                    selectedItem.DateInventaire
                );
                infoDialog.Owner = Window.GetWindow(this);
                if (infoDialog.ShowDialog() == true && infoDialog.StatusChanged)
                {
                    await LoadLastInventaireAsync();
                }
                return;
            }

            var dialog = new InventaireQtyDialog(selectedItem);
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                await SaveItemToDatabaseAsync(selectedItem);
                UpdateStats();
                dgvInventaire.Items.Refresh();
            }
        }



        private async Task SaveItemToDatabaseAsync(InventaireItem item)
        {
            try
            {
                if (!item.StockPhysique.HasValue)
                    return;

                int userId = UserSession.UserID;

                await DatabaseService.ExecuteAsync(
                    @"INSERT INTO Inventaire (ID_Article, UserID, Systeme, Physique, Notes, Status)
                      VALUES (@Id, @UserId, @Systeme, @Physique, @Notes, 'Pending')",
                    new[]
                    {
                        new FbParameter("@Id", item.Id),
                        new FbParameter("@UserId", userId),
                        new FbParameter("@Systeme", item.StockSysteme),
                        new FbParameter("@Physique", item.StockPhysique),
                        new FbParameter("@Notes", (object)item.Notes ?? DBNull.Value)
                    }
                );
            }
            catch { }
        }

        private void TxtSearch_GotFocus(object sender, RoutedEventArgs e)
        {
            txtSearch.Background = new SolidColorBrush(Colors.White);
        }

        private void TxtSearch_LostFocus(object sender, RoutedEventArgs e)
        {
            // Reset search box background
            txtSearch.Background = new SolidColorBrush(Color.FromRgb(249, 250, 251));
        }

        private void StockPhysique_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                // Move to Notes column (same row)
                if (sender is TextBox textBox && textBox.DataContext is InventaireItem item)
                {
                    // Find the Notes cell in the same row and start editing
                    var row = FindParent<DataGridRow>(textBox);
                    if (row != null)
                    {
                        // Notes is column index 5 (0=Reference, 1=Designation, 2=Stock Système, 3=Stock Physique, 4=Ecart, 5=Notes)
                        // Move to Notes column using column index
                        if (row.Item != null && dgvInventaire.Columns.Count > 5)
                        {
                            dgvInventaire.CurrentCell = new DataGridCellInfo(row.Item, dgvInventaire.Columns[5]);
                            dgvInventaire.BeginEdit();
                        }
                    }
                }
            }
        }

        private void Notes_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                // Move to next row's Stock Physique column
                if (sender is TextBox textBox && textBox.DataContext is InventaireItem item)
                {
                    int currentIndex = _items.IndexOf(item);
                    if (currentIndex < _items.Count - 1)
                    {
                        // Move to next row
                        var nextItem = _items[currentIndex + 1];
                        dgvInventaire.SelectedItem = nextItem;
                        dgvInventaire.CurrentItem = nextItem;

                        // Find the Stock Physique cell in next row (column index 3)
                        Dispatcher.BeginInvoke(() =>
                        {
                            var row = GetRow(nextItem);
                            if (row != null)
                            {
                                // Move to Stock Physique column using column index
                                if (dgvInventaire.Columns.Count > 3)
                                {
                                    dgvInventaire.CurrentCell = new DataGridCellInfo(row.Item, dgvInventaire.Columns[3]);
                                    dgvInventaire.BeginEdit();
                                }
                            }
                        }, System.Windows.Threading.DispatcherPriority.Input);
                    }
                }
            }
        }

        private void Notes_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!SessionActive) return;

            if (sender is TextBox textBox && textBox.DataContext is InventaireItem item)
            {
                string newNotes = textBox.Text ?? "";
                if (newNotes != item.Notes)
                {
                    item.Notes = newNotes;
                }
            }
        }

        private DataGridRow? GetRow(InventaireItem item)
        {
            var container = dgvInventaire.ItemContainerGenerator.ContainerFromItem(item);
            return container as DataGridRow;
        }

        private DataGridCell? GetCell(DataGridRow row, int columnIndex)
        {
            if (row == null) return null;
            var presenter = FindVisualChild<DataGridCellsPresenter>(row);
            if (presenter == null) return null;
            return presenter.ItemContainerGenerator.ContainerFromIndex(columnIndex) as DataGridCell;
        }

        private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject parent = VisualTreeHelper.GetParent(child);
            while (parent != null && !(parent is T))
            {
                parent = VisualTreeHelper.GetParent(parent);
            }
            return parent as T;
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : Visual
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) return typedChild;
                var result = FindVisualChild<T>(child);
                if (result != null) return result;
            }
            return null;
        }

        private void DgvInventaire_CurrentCellChanged(object sender, EventArgs e)
        {
            // No longer needed - we save directly in LostFocus handlers
            // This method can be removed from XAML as well if desired
        }
    }

    public class InventaireItem : INotifyPropertyChanged
    {
        private decimal? _stockPhysique;

        public int Id { get; set; }
        public int IdInventaire { get; set; }
        public string CodeBarres { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public decimal StockSysteme { get; set; }
        public DateTime DateInventaire { get; set; }

        public decimal? StockPhysique
        {
            get => _stockPhysique;
            set
            {
                _stockPhysique = value;
                OnPropertyChanged(nameof(StockPhysique));
                CalculateEcart();
            }
        }

        public string Notes { get; set; } = "";
        public string UserName { get; set; } = "";
        public string DateTimeDisplay => DateInventaire.ToString("g");
        public string StatusFromDb { get; set; } = "";
        public string StatusDisplay => StatusFromDb switch
        {
            "Pending" => Strings.inv_status_pending,
            "Validated" => Strings.inv_status_validated,
            "Rejected" => Strings.inv_status_rejected,
            _ => StatusFromDb
        };

        public decimal Ecart { get; set; }
        public bool IsMatched => StockPhysique.HasValue && Ecart == 0;
        public bool HasDifference => StockPhysique.HasValue && Ecart != 0;

        public PackIconFontAwesomeKind StatusIcon =>
            !string.IsNullOrEmpty(StatusFromDb) ? (StatusFromDb == "Validated" ? PackIconFontAwesomeKind.CircleCheckSolid : PackIconFontAwesomeKind.CircleExclamationSolid) :
            !StockPhysique.HasValue ? PackIconFontAwesomeKind.CircleQuestionSolid :
            Ecart == 0 ? PackIconFontAwesomeKind.CircleCheckSolid :
            Ecart < 0 ? PackIconFontAwesomeKind.CircleMinusSolid :
            PackIconFontAwesomeKind.CirclePlusSolid;

        public Brush StatusColor =>
            !string.IsNullOrEmpty(StatusFromDb) ? (StatusFromDb == "Validated" ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A")) : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"))) :
            !StockPhysique.HasValue ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8")) :
            Ecart == 0 ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A")) :
            Ecart < 0 ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626")) :
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));

        public void CalculateEcart()
        {
            Ecart = (StockPhysique ?? 0) - StockSysteme;
            OnPropertyChanged(nameof(Ecart));
            OnPropertyChanged(nameof(IsMatched));
            OnPropertyChanged(nameof(HasDifference));
            OnPropertyChanged(nameof(StatusIcon));
            OnPropertyChanged(nameof(StatusColor));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
