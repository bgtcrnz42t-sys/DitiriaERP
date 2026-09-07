using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class RestoreDialog : Window
    {
        public List<int> SelectedIds { get; private set; } = new();

        public RestoreDialog(List<RestoreItem> items, string title)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            lblTitle.Text = title;

            foreach (var item in items)
            {
                var cb = new CheckBox
                {
                    Content = string.Format(Strings.restore_format, item.Name, item.Detail, item.Nif),
                    Tag = item.Id,
                    IsChecked = false,
                    Margin = new Thickness(0, 0, 0, 8),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B"))
                };
                pnlItems.Children.Add(cb);
            }
        }

        private void BtnRestore_Click(object sender, RoutedEventArgs e)
        {
            SelectedIds = pnlItems.Children
                .OfType<CheckBox>()
                .Where(cb => cb.IsChecked == true)
                .Select(cb => (int)cb.Tag)
                .ToList();

            if (SelectedIds.Count == 0)
            {
                MessageBox.Show(Strings.restore_select_error, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }
    }

    public class RestoreItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Nif { get; set; } = "";
    }
}
