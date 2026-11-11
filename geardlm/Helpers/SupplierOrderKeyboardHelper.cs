using System;
using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Models;
using Nexus.Services;

namespace Nexus.Helpers
{
    /// <summary>
    /// Shared keyboard navigation, multiplier parsing, and row focus helpers for Supplier Order views.
    /// </summary>
    public static class SupplierOrderKeyboardHelper
    {
        /// <summary>
        /// Returns true when keyboard focus or the routed event source resides inside an editable text box.
        /// </summary>
        public static bool IsTextInputFocused(DependencyObject? originalSource)
        {
            if (Keyboard.FocusedElement is TextBoxBase)
                return true;

            var current = originalSource;
            while (current != null)
            {
                if (current is TextBoxBase)
                    return true;
                current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        /// <summary>
        /// Focuses a specific DataGridRow container (not the outer DataGrid card) so Up/Down/Del/+- keys act on rows immediately.
        /// </summary>
        public static void FocusDataGridRow(DataGrid grid, int index = -1)
        {
            if (grid.Items.Count == 0) return;

            if (index < 0)
                index = grid.SelectedIndex >= 0 ? grid.SelectedIndex : 0;

            index = Math.Clamp(index, 0, grid.Items.Count - 1);
            grid.SelectedIndex = index;
            var item = grid.Items[index];
            grid.CurrentItem = item;
            grid.ScrollIntoView(item);

            if (grid.Columns.Count > 0)
                grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);

            grid.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                grid.UpdateLayout();
                if (grid.ItemContainerGenerator.ContainerFromIndex(index) is DataGridRow row)
                {
                    row.Focusable = true;
                    row.IsSelected = true;
                    row.Focus();
                    Keyboard.Focus(row);
                }
                else
                {
                    grid.Focus();
                }
            }));
        }

        /// <summary>
        /// Parses POS multiplier syntax ("5*query" or "query*5") into quantity multiplier and clean query string.
        /// </summary>
        public static (decimal Multiplier, string Query) ParseMultiplierQuery(string raw)
        {
            decimal multiplier = 1;
            string query = raw;

            if (raw.Contains('*'))
            {
                var parts = raw.Split('*');
                if (parts.Length == 2)
                {
                    if (TryParsePositiveDecimal(parts[0], out decimal m1))
                    {
                        multiplier = m1;
                        query = parts[1].Trim();
                    }
                    else if (TryParsePositiveDecimal(parts[1], out decimal m2))
                    {
                        multiplier = m2;
                        query = parts[0].Trim();
                    }
                }
            }

            return (multiplier, query);
        }

        private static bool TryParsePositiveDecimal(string text, out decimal value)
        {
            if (decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value) && value > 0)
                return true;
            if (decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out value) && value > 0)
                return true;
            value = 0;
            return false;
        }

        /// <summary>
        /// Handles Up/Down/PageUp/PageDown arrow navigation on the autocomplete popup without leaving the search TextBox.
        /// </summary>
        public static bool TryNavigateSearchPopup(KeyEventArgs e, Popup popup, ListBox resultsList)
        {
            if (!popup.IsOpen || resultsList.Items.Count == 0)
                return false;

            int count = resultsList.Items.Count;
            int current = resultsList.SelectedIndex;
            int nextIndex;

            switch (e.Key)
            {
                case Key.Down:
                    nextIndex = current + 1;
                    if (nextIndex >= count) nextIndex = 0;
                    break;
                case Key.Up:
                    nextIndex = current - 1;
                    if (nextIndex < 0) nextIndex = count - 1;
                    break;
                case Key.PageDown:
                    nextIndex = Math.Min((current < 0 ? 0 : current) + 5, count - 1);
                    break;
                case Key.PageUp:
                    nextIndex = Math.Max((current < 0 ? 0 : current) - 5, 0);
                    break;
                default:
                    return false;
            }

            resultsList.SelectedIndex = nextIndex;
            resultsList.ScrollIntoView(resultsList.SelectedItem);
            e.Handled = true;
            return true;
        }

        /// <summary>
        /// Queries Stock for an exact barcode or reference match (for barcode scanners and instant shortcuts).
        /// </summary>
        public static async Task<SupplierOrderItem?> FindExactProductAsync(string code)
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

        /// <summary>
        /// Deletes the currently selected row from the order grid and immediately re-focuses the replacement row.
        /// </summary>
        public static void DeleteSelectedOrderRow(
            DataGrid grid,
            ObservableCollection<SupplierOrderItem> items,
            TextBox fallbackSearchBox,
            Action updateTotals)
        {
            if (grid.SelectedItem is not SupplierOrderItem selected)
                return;

            int idx = grid.SelectedIndex;
            items.Remove(selected);
            updateTotals();

            if (items.Count > 0)
            {
                int nextIdx = Math.Min(idx, items.Count - 1);
                FocusDataGridRow(grid, nextIdx);
            }
            else
            {
                fallbackSearchBox.Focus();
                fallbackSearchBox.SelectAll();
            }
        }

        /// <summary>
        /// Handles row-level keyboard shortcuts inside the order DataGrid while preserving inline cell TextBox editing.
        /// </summary>
        public static bool HandleOrderTablePreviewKeyDown(
            KeyEventArgs e,
            DataGrid grid,
            ObservableCollection<SupplierOrderItem> items,
            TextBox fallbackSearchBox,
            Action updateTotals)
        {
            if (IsTextInputFocused(e.OriginalSource as DependencyObject))
            {
                if (e.Key == Key.Enter || e.Key == Key.Escape)
                {
                    FocusDataGridRow(grid, grid.SelectedIndex);
                    e.Handled = true;
                    return true;
                }
                return false;
            }

            if (grid.SelectedItem is not SupplierOrderItem selected)
                return false;

            if (e.Key == Key.Delete || e.Key == Key.Back)
            {
                DeleteSelectedOrderRow(grid, items, fallbackSearchBox, updateTotals);
                e.Handled = true;
                return true;
            }

            if (e.Key == Key.Add || e.Key == Key.OemPlus)
            {
                decimal step = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control ? 10 : 1;
                selected.OrderQty += step;
                updateTotals();
                e.Handled = true;
                return true;
            }

            if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
            {
                decimal step = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control ? 10 : 1;
                selected.OrderQty = selected.OrderQty > step ? selected.OrderQty - step : 1;
                updateTotals();
                e.Handled = true;
                return true;
            }

            if (e.Key == Key.F4 || e.Key == Key.Escape)
            {
                fallbackSearchBox.Focus();
                fallbackSearchBox.SelectAll();
                e.Handled = true;
                return true;
            }

            return false;
        }
    }
}
