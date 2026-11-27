using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Nexus.Models;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class SupplierOrderDialog : Window
    {
        private readonly SupplierOrderPage _orderPage;
        public ObservableCollection<SupplierOrderItem> Items => _orderPage.Items;

        public SupplierOrderDialog(int supplierId = 0)
        {
            InitializeComponent();
            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            _orderPage = new SupplierOrderPage(supplierId);
            HostFrame.Content = _orderPage;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                Close();
                e.Handled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
