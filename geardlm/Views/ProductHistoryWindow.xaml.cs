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
        private string _selectedProductDesignation = "";

        public ProductHistoryWindow() : this("")
        {
        }

        public ProductHistoryWindow(string initialSearch = "")
        {
            InitializeComponent();
            _currentSearch = initialSearch ?? "";
            Loaded += ProductHistoryWindow_Loaded;
            btnClose.Click += btnClose_Click;
            txtSearch.TextChanged += txtSearch_TextChanged;
        }

        public ProductHistoryWindow(string initialSearch, string selectedProductDesignation = "")
            : this(initialSearch)
        {
            _selectedProductDesignation = selectedProductDesignation ?? "";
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
                var data = DatabaseService.GetProductHistory();

                if (data != null)
                {
                    _history.Clear();
                    foreach (DataRow row in data.Rows)
                    {
                        string design = row.Table.Columns.Contains("Design") ? row["Design"]?.ToString() ?? "" : "";
                        string reference = row.Table.Columns.Contains("Reference") ? row["Reference"]?.ToString() ?? "" : "";
                        if (!string.IsNullOrEmpty(reference) && !design.Contains(reference))
                            design = $"[{reference}] {design>";

                        if (!string.IsNullOrEmpty(_selectedProductDesignation) && design != _selectedProductDesignation)
                            continue;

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
                            Design = design,
                            QuantInitiale = quant,
                            PrixAchat = prix,
                            DateAchat = date,
                            Fournisseur = fournisseur
                        });
                    }
                    ApplyFilter();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error loading product history: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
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
                var filtered = _history.Where(i =>
                    (i.Design != null && i.Design.Contains(_currentSearch, StringComparison.OrdinalIgnoreCase)) ||
                    (i.Fournisseur != null && i.Fournisseur.Contains(_currentSearch, StringComparison.OrdinalIgnoreCase)) ||
                    (i.QuantInitiale != null && i.QuantInitiale.Contains(_currentSearch)) ||
                    (i.PrixAchat != null && i.PrixAchat.Contains(_currentSearch)));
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

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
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
        public string PrixAchat { get; set; } = "0.00";
        public string DateAchat { get; set; } = "";
        public string Fournisseur { get; set; } = "";
    }
}