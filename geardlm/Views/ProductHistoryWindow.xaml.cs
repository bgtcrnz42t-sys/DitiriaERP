using Nexus.Resources;
using Nexus.Services;
using System;
using System.Collections.ObjectModel;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class ProductHistoryWindow : Window
    {
        private ObservableCollection<ProductHistoryItem> _history = new();
        private string _currentSearch = "";
        private int _articleId = 0;

        public ProductHistoryWindow() : this(0, "")
        {
        }

        public ProductHistoryWindow(int articleId, string initialSearch = "")
        {
            InitializeComponent();
            _articleId = articleId;
            _currentSearch = initialSearch ?? "";
            Loaded += ProductHistoryWindow_Loaded;
        }

        private void ProductHistoryWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_currentSearch))
            {
                txtSearch.Text = _currentSearch;
            }
            LoadHistoryData();
            txtSearch.Focus();
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                txtSearch.SelectAll();
            }
        }

        private void LoadHistoryData()
        {
            try
            {
                var data = DatabaseService.GetProductHistory(_articleId);

                if (data != null)
                {
                    _history.Clear();
                    foreach (DataRow row in data.Rows)
                    {
                        string rawDesign = row.Table.Columns.Contains("Design") ? row["Design"]?.ToString() ?? "" : "";

                        string quant = "0";
                        if (row.Table.Columns.Contains("QuantInitiale") && row["QuantInitiale"] != DBNull.Value)
                        {
                            try { quant = Convert.ToDecimal(row["QuantInitiale"]).ToString("G29"); }
                            catch { quant = row["QuantInitiale"]?.ToString() ?? "0"; }
                        }

                        string prix = "0.00";
                        if (row.Table.Columns.Contains("PrixAchat") && row["PrixAchat"] != DBNull.Value)
                        {
                            try { prix = $"{Convert.ToDecimal(row["PrixAchat"]):N2} DA"; }
                            catch { prix = $"{row["PrixAchat"]} DA"; }
                        }

                        string date = "";
                        if (row.Table.Columns.Contains("DateAchat") && row["DateAchat"] != DBNull.Value)
                        {
                            if (row["DateAchat"] is DateTime dt)
                                date = dt.ToString("dd/MM/yyyy");
                            else
                                date = row["DateAchat"]?.ToString() ?? "";
                        }

                        string fournisseur = row.Table.Columns.Contains("Fournisseur") ? row["Fournisseur"]?.ToString() ?? "" : "";

                        _history.Add(new ProductHistoryItem
                        {
                            Design = rawDesign,
                            QuantInitiale = quant,
                            QuantRestante = (row.Table.Columns.Contains("QuantRestante") && row["QuantRestante"] != DBNull.Value) ? Convert.ToDecimal(row["QuantRestante"]).ToString("G29") : "0",
                            DatePeremption = (row.Table.Columns.Contains("DatePeremption") && row["DatePeremption"] != DBNull.Value && row["DatePeremption"] is DateTime dtP) ? dtP.ToString("dd/MM/yyyy") : "",
                            PrixAchat = prix,
                            DateAchat = date,
                            Fournisseur = fournisseur
                        });
                    }
                    ApplyFilter();
                    UpdateEmptyState();
                }
            }
            catch (Exception ex)
            {
                UpdateEmptyState();
                MessageBox.Show(string.Format(Strings.product_history_error, ex.Message), Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateEmptyState()
        {
            if (pnlEmptyHistory == null || dgvHistory == null) return;
            bool empty = _history.Count == 0;
            pnlEmptyHistory.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            dgvHistory.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void txtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            _currentSearch = txtSearch.Text;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (string.IsNullOrWhiteSpace(_currentSearch))
            {
                dgvHistory.ItemsSource = _history;
            }
            else
            {
                var search = _currentSearch.Trim();
                var filtered = _history.Where(i =>
                    (i.Design != null && i.Design.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                    (i.Fournisseur != null && i.Fournisseur.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                    (i.QuantInitiale != null && i.QuantInitiale.Contains(search)) ||
                    (i.PrixAchat != null && i.PrixAchat.Contains(search)) ||
                    (i.DateAchat != null && i.DateAchat.Contains(search)));
                dgvHistory.ItemsSource = new ObservableCollection<ProductHistoryItem>(filtered);
            }
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void btnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            txtSearch.Focus();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch { }
            }
        }
    }

    /// <summary>
    /// Item model for product history grid
    /// </summary>
    public class ProductHistoryItem
    {
        public string Design { get; set; } = "";
        public string QuantInitiale { get; set; } = "0";
        public string QuantRestante { get; set; } = "0";
        public string DatePeremption { get; set; } = "";
        public string PrixAchat { get; set; } = "0.00";
        public string DateAchat { get; set; } = "";
        public string Fournisseur { get; set; } = "";
    }
}