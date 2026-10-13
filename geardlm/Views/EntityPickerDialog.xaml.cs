using FirebirdSql.Data.FirebirdClient;
using Nexus;
using Nexus.Resources;
using Nexus.Services;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class EntityPickerDialog : Window
    {
        public enum PickerKind { Generic, Client, Supplier }

        public class EntityItem
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public string Detail { get; set; } = "";
        }

        public EntityItem? SelectedItem { get; private set; }

        private readonly List<EntityItem> _all;
        private readonly ObservableCollection<EntityItem> _filtered = new();

        private readonly PickerKind _kind;
        private readonly Func<Task<IEnumerable<EntityItem>>>? _reloadItems;

        public EntityPickerDialog(
            string title,
            IEnumerable<EntityItem> items,
            string emptyMessage,
            string confirmLabel = "",
            string detailHeader = "",
            string searchHint = "",
            string selectHint = "",
            bool allowAll = false,
            string allLabel = "",
            string addLabel = "",
            Func<Task<IEnumerable<EntityItem>>>? reloadItems = null,
            PickerKind kind = PickerKind.Generic)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            lblTitle.Text = title;
            lblEmptyMsg.Text = emptyMessage;
            lblSearchHint.Text = searchHint;
            if (!string.IsNullOrEmpty(detailHeader)) colDetail.Header = detailHeader;
            if (string.IsNullOrEmpty(detailHeader)) colDetail.Width = 0;
            if (!string.IsNullOrEmpty(confirmLabel)) btnConfirm.Content = confirmLabel;
            if (!string.IsNullOrEmpty(selectHint)) lblSelectHint.Text = selectHint;
            if (!string.IsNullOrEmpty(addLabel)) btnAdd.Content = addLabel;
            btnAdd.Visibility = string.IsNullOrEmpty(addLabel) ? Visibility.Collapsed : Visibility.Visible;

            _kind = kind;
            _reloadItems = reloadItems;

            _all = (items ?? new List<EntityItem>()).Where(i => i.Id > 0 || i.Id == -1).ToList();
            if (allowAll)
                _all.Insert(0, new EntityItem { Id = 0, Name = string.IsNullOrWhiteSpace(allLabel) ? Strings.all : allLabel });

            dgvItems.ItemsSource = _filtered;
            foreach (var i in _all) _filtered.Add(i);
            UpdateCount();
            RefreshSearchHint();

            Loaded += (s, e) =>
            {
                txtSearch.Focus();
                if (_filtered.Count > 0) dgvItems.SelectedIndex = 0;
            };
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = (txtSearch.Text ?? "").Trim();
            RefreshSearchHint();
            btnClearSearch.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

            _filtered.Clear();
            if (string.IsNullOrEmpty(q))
            {
                foreach (var i in _all) _filtered.Add(i);
            }
            else
            {
                foreach (var i in _all.Where(i =>
                    i.Name.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    i.Detail.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    _filtered.Add(i);
                }
            }

            pnlEmptyState.Visibility = _filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_filtered.Count > 0) dgvItems.SelectedIndex = 0;
            UpdateCount();
        }

        private void RefreshSearchHint()
        {
            lblSearchHint.Visibility = string.IsNullOrEmpty(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateCount()
        {
            lblCount.Text = string.Format(Strings.wholesale_item_count, _filtered.Count);
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            txtSearch.Focus();
        }

        private async Task<bool> SaveNewClientAsync()
        {
            var dialog = new CustomerDialog { Owner = this };
            if (dialog.ShowDialog() != true) return false;

            try
            {
                string sql = @"INSERT INTO Clients (Nom_Client, Telephone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Notes, UserID) 
                             VALUES (@nom, @phone, @address, @email, @nif, @ice, @rc, @nis, @credit, @versement, @notes, @userId)";
                await DatabaseService.ExecuteAsync(sql, new[]
                {
                    new FbParameter("@nom", dialog.Nom),
                    new FbParameter("@phone", dialog.Phone),
                    new FbParameter("@address", dialog.Address),
                    new FbParameter("@email", dialog.Email),
                    new FbParameter("@nif", dialog.Nif),
                    new FbParameter("@ice", dialog.Ice),
                    new FbParameter("@rc", dialog.Rc),
                    new FbParameter("@nis", dialog.Nis),
                    new FbParameter("@credit", dialog.Credit),
                    new FbParameter("@versement", dialog.Versement),
                    new FbParameter("@notes", dialog.Notes),
                    new FbParameter("@userId", UserSession.UserID)
                });
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.client_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private async Task<bool> SaveNewSupplierAsync()
        {
            var dialog = new SupplierDialog { Owner = this };
            if (dialog.ShowDialog() != true) return false;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "INSERT INTO Fournisseurs (Nom, Phone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Notes, UserID) " +
                    "VALUES (@nom, @phone, @address, @email, @nif, @ice, @rc, @nis, @credit, @versement, @notes, @userId)",
                    new[]
                    {
                        new FbParameter("@nom", dialog.Nom),
                        new FbParameter("@phone", string.IsNullOrWhiteSpace(dialog.Phone) ? (object)DBNull.Value : dialog.Phone),
                        new FbParameter("@address", string.IsNullOrWhiteSpace(dialog.Address) ? (object)DBNull.Value : dialog.Address),
                        new FbParameter("@email", string.IsNullOrWhiteSpace(dialog.Email) ? (object)DBNull.Value : dialog.Email),
                        new FbParameter("@nif", string.IsNullOrWhiteSpace(dialog.Nif) ? (object)DBNull.Value : dialog.Nif),
                        new FbParameter("@ice", string.IsNullOrWhiteSpace(dialog.Ice) ? (object)DBNull.Value : dialog.Ice),
                        new FbParameter("@rc", string.IsNullOrWhiteSpace(dialog.Rc) ? (object)DBNull.Value : dialog.Rc),
                        new FbParameter("@nis", string.IsNullOrWhiteSpace(dialog.Nis) ? (object)DBNull.Value : dialog.Nis),
                        new FbParameter("@credit", dialog.Credit),
                        new FbParameter("@versement", dialog.Versement),
                        new FbParameter("@notes", string.IsNullOrWhiteSpace(dialog.Notes) ? (object)DBNull.Value : dialog.Notes),
                        new FbParameter("@userId", UserSession.UserID)
                    });
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int prevMax = _all.Count > 0 ? _all.Max(i => i.Id) : 0;

                bool saved = _kind switch
                {
                    PickerKind.Client => await SaveNewClientAsync(),
                    PickerKind.Supplier => await SaveNewSupplierAsync(),
                    _ => false
                };

                if (!saved || _reloadItems == null) return;

                var newItems = (await _reloadItems())?.ToList() ?? new List<EntityItem>();
                _all.Clear();
                foreach (var i in newItems) _all.Add(i);
                _filtered.Clear();
                foreach (var i in _all) _filtered.Add(i);
                UpdateCount();
                RefreshSearchHint();

                // Select and return the freshly added entity (highest new Id).
                var fresh = _all.Where(i => i.Id > prevMax).OrderByDescending(i => i.Id).FirstOrDefault();
                if (fresh != null)
                {
                    SelectedItem = fresh;
                    DialogResult = true;
                    Close();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void DgvItems_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgvItems.SelectedItem is EntityItem c) Choose(c);
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (dgvItems.SelectedItem is EntityItem c) Choose(c);
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (dgvItems.SelectedItem is EntityItem c) Choose(c);
                else if (_filtered.Count > 0) Choose(_filtered[0]);
            }
        }

        private void Choose(EntityItem item)
        {
            SelectedItem = item;
            DialogResult = true;
            Close();
        }
    }
}