using System.Windows;
using System.Windows.Controls;

namespace Nexus.Helpers
{
    public static class DataGridHelper
    {
        public static readonly DependencyProperty ShowRowNumbersProperty =
            DependencyProperty.RegisterAttached("ShowRowNumbers", typeof(bool), typeof(DataGridHelper),
                new PropertyMetadata(false, OnShowRowNumbersChanged));

        public static void SetShowRowNumbers(DataGrid element, bool value) =>
            element.SetValue(ShowRowNumbersProperty, value);
        public static bool GetShowRowNumbers(DataGrid element) =>
            (bool)element.GetValue(ShowRowNumbersProperty);

        private static void OnShowRowNumbersChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DataGrid grid && (bool)e.NewValue)
            {
                grid.LoadingRow += (s, args) =>
                    args.Row.Header = args.Row.GetIndex() + 1;
            }
        }
    }
}
