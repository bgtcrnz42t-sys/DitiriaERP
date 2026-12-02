using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Nexus.Helpers;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class InvoiceDetailsDialog : Window
    {
        public class InvoiceItem
        {
            public string Reference { get; set; } = "";
            public string Designation { get; set; } = "";
            public string Marque { get; set; } = "";
            public string Unit { get; set; } = "";
            public string UnitDisplay => UnitHelper.GetLocalizedName(Unit);
            public decimal Qty { get; set; }
            public decimal OriginalPrice { get; set; }
            public decimal DiscountPercent { get; set; }
            public string DiscountDisplay => DiscountPercent > 0m ? $"-{DiscountPercent:0.##}%" : "-";
            public decimal Price { get; set; }
            public decimal Total => Qty * Price;
        }

        public string InvoiceNo { get; private set; } = "";
        public string InvoiceType { get; private set; } = "";

        public InvoiceDetailsDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
        }

        public InvoiceDetailsDialog(string title, string subtitle, string invoiceNo, DateTime date,
                                     string client, decimal total, List<InvoiceItem> items, string invoiceType = "Sale")
            : this()
        {
            InvoiceNo = invoiceNo;
            InvoiceType = invoiceType;
            lblTitle.Text = title;
            lblSubtitle.Text = subtitle;
            txtInvoiceNo.Text = invoiceNo;
            txtDate.Text = date.ToString("dd/MM/yyyy HH:mm");
            txtClient.Text = client;
            txtTotal.Text = string.Format(Strings.invoice_total_amount_format, total.ToString("N2"));

            dgvItems.ItemsSource = items;
            bool hasDisc = items.Any(i => i.DiscountPercent > 0m);
            if (colOrigPrice != null) colOrigPrice.Visibility = hasDisc ? Visibility.Visible : Visibility.Collapsed;
            if (colDiscountPct != null) colDiscountPct.Visibility = hasDisc ? Visibility.Visible : Visibility.Collapsed;
            if (pnlEmptyState != null)
                pnlEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (InvoiceType == "Purchase")
            {
                btnAddProduct.Visibility = Visibility.Visible;
                btnDelete.Visibility = Visibility.Visible;
            }
            else
            {
                btnAddProduct.Visibility = Visibility.Collapsed;
                btnDelete.Visibility = Visibility.Collapsed;
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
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

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(Strings.invoice_print_not_implemented, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnAddProduct_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(Strings.invoice_add_product_not_implemented, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(Strings.invoice_delete_product_not_implemented, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}