using Nexus.Resources;
using Nexus.Services;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class ImageSelectionDialog : Window
    {
        private readonly ImageSearchService _imageService = new();
        private readonly List<string> _imageUrls = new();
        private readonly List<byte[]> _pastedImages = new();
        private string? _selectedUrl = null;
        private byte[]? _selectedImageData = null;
        private Border? _selectedBorder = null;
        private int _selectedIndex = -1;

        public string? SelectedUrl => _selectedUrl;
        public byte[]? SelectedImageData => _selectedImageData;

        public ImageSelectionDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            PreviewKeyDown += Window_KeyDown;
        }

        public void SetSearchParams(string reference, string designation, string marque)
        {
            var parts = new[] { reference, designation, marque }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim());
            var query = string.Join(" ", parts);
            if (string.IsNullOrWhiteSpace(query))
                query = "product";
            txtSearch.Text = query;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedIndex >= 0)
            {
                var url = _imageUrls[_selectedIndex];
                _selectedUrl = url.StartsWith("pasted://") ? null : url;
                _selectedImageData = url.StartsWith("pasted://") ? _pastedImages[_selectedIndex] : null;
                DialogResult = true;
                Close();
            }
        }

        private async void BtnOpenBrowser_Click(object sender, RoutedEventArgs e)
        {
            var query = txtSearch.Text.Trim();
            if (string.IsNullOrWhiteSpace(query)) return;
            var url = $"https://www.google.com/search?q={Uri.EscapeDataString(query)}&tbm=isch";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        private async void BtnPasteClipboard_Click(object sender, RoutedEventArgs e)
        {
            if (!Clipboard.ContainsImage())
            {
                MessageBox.Show(Strings.stock_dialog_image_paste_empty, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_imageUrls.Count >= 6)
            {
                MessageBox.Show(Strings.stock_dialog_image_max_reached, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            btnPasteClipboard.IsEnabled = false;

            try
            {
                var source = Clipboard.GetImage();
                if (source == null)
                {
                    MessageBox.Show(Strings.stock_dialog_image_paste_empty, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                var bytes = ms.ToArray();

                var index = _imageUrls.Count;
                _imageUrls.Add($"pasted://{index}");
                _pastedImages.Add(bytes);

                var card = CreateCardFromBytes(bytes, index);
                imagesPanel.Children.Add(card);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Paste] {ex.Message}");
            }
            finally
            {
                btnPasteClipboard.IsEnabled = true;
            }
        }

        private async void BtnLoadUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = txtUrlPaste.Text.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                MessageBox.Show(Strings.stock_dialog_image_url_empty, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            {
                MessageBox.Show(Strings.stock_dialog_image_url_invalid, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_imageUrls.Count >= 6)
            {
                MessageBox.Show(Strings.stock_dialog_image_max_reached, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            btnLoadUrl.IsEnabled = false;
            _imageUrls.Add(url);
            var card = await CreateImageCardAsync(url, _imageUrls.Count - 1);
            if (card == null)
            {
                _imageUrls.RemoveAt(_imageUrls.Count - 1);
                MessageBox.Show(Strings.stock_dialog_image_url_load_error, Strings.stock_dialog_error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                imagesPanel.Children.Add(card);
                txtUrlPaste.Clear();
            }
            btnLoadUrl.IsEnabled = true;
        }

        private async Task<Border?> CreateImageCardAsync(string url, int index)
        {
            try
            {
                var data = await _imageService.DownloadImageAsync(url);
                if (data == null) return null;
                return CreateCardFromBytes(data, index);
            }
            catch
            {
                return null;
            }
        }

        private Border CreateCardFromBytes(byte[] data, int index)
        {
            using var ms = new MemoryStream(data);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            var img = new System.Windows.Controls.Image
            {
                Source = bitmap,
                Width = 140,
                Height = 140,
                Stretch = Stretch.UniformToFill
            };

            var border = new Border
            {
                Width = 150,
                Height = 150,
                Margin = new Thickness(6),
                CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
                BorderThickness = new Thickness(1),
                Child = img,
                Tag = index,
                Cursor = Cursors.Hand,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 270,
                    ShadowDepth = 2,
                    BlurRadius = 8,
                    Opacity = 0.06
                }
            };

            border.MouseLeftButtonUp += (s, e2) =>
            {
                if (_selectedBorder != null)
                    _selectedBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0"));

                _selectedBorder = border;
                _selectedBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4F46E5"));
                _selectedBorder.BorderThickness = new Thickness(2);

                _selectedIndex = (int)border.Tag;
                btnConfirm.IsEnabled = true;
            };

            return border;
        }
    }
}
