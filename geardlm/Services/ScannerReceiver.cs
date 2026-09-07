using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexus;

namespace Nexus.Services
{
    public static class ScannerReceiver
    {
        public static void FireBarcodeScanned(string barcode)
        {
            barcode = barcode?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(barcode)) return;
            if (Application.Current?.Dispatcher == null) return;

            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var mainWindow = Application.Current.MainWindow as MainWindow
                        ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                    if (mainWindow == null) return;

                    // Find the focused TextBox in the current page's visual tree
                    var page = mainWindow.CurrentPage as DependencyObject;
                    TextBox? targetBox = FindFocusedTextBox(page);

                    // Fallback: try Keyboard.FocusedElement
                    if (targetBox == null)
                        targetBox = System.Windows.Input.Keyboard.FocusedElement as TextBox;

                    if (targetBox != null)
                    {
                        targetBox.Text = barcode;
                        targetBox.CaretIndex = barcode.Length;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"ScannerReceiver error: {ex.Message}");
                }
            });
        }

        private static TextBox? FindFocusedTextBox(DependencyObject? parent)
        {
            if (parent == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is TextBox tb && tb.IsFocused)
                    return tb;
                var result = FindFocusedTextBox(child);
                if (result != null)
                    return result;
            }
            return null;
        }
    }
}
