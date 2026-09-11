using FirebirdSql.Data.FirebirdClient;
using Microsoft.Win32;
using Nexus.Resources;
using Nexus.Services;
using QuestPDF.Fluent;
using System.IO;
using System.Linq;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace Nexus.Views
{
    public partial class BarcodeDialog : Window
    {
        private readonly int _productId;
        private readonly string _reference;
        private readonly string _designation;
        private readonly decimal _prixDetail;
        private readonly decimal _prixGros;
        private readonly int _initialQuantity;
        private string _barcode = "";
        private bool _isLoaded = false;
        private double _zoomLevel = 1.0;

        public BarcodeDialog(int productId, string reference, string designation, decimal prixDetail, decimal prixGros, int initialQuantity)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            _productId = productId;
            _reference = reference;
            _designation = designation;
            _prixDetail = prixDetail;
            _prixGros = prixGros;
            _initialQuantity = initialQuantity;

            previewPaper.MouseWheel += (s, e) =>
            {
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    _zoomLevel = Math.Clamp(_zoomLevel + (e.Delta > 0 ? 0.15 : -0.15), 0.25, 4.0);
                    ApplyZoom();
                    e.Handled = true;
                }
            };

            _isLoaded = true;
            LoadInitialData();
            _ = LoadExistingBarcodeAsync();
        }

        private void LoadInitialData()
        {
            txtReferenceDisplay.Text = string.Format(Strings.barcode_ref_format, _reference);
            txtCopies.Text = _initialQuantity > 0 ? _initialQuantity.ToString() : "1";

            // Populate Printers
            foreach (string printer in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
            {
                cmbPrinters.Items.Add(printer);
            }
            if (cmbPrinters.Items.Count > 0) cmbPrinters.SelectedIndex = 0;

            DisplayBarcode();
        }

        private async Task LoadExistingBarcodeAsync()
        {
            var dt = await DatabaseService.QueryAsync(
                "SELECT Code_barres FROM Stock WHERE ID_Article = @Id",
                new[] { new FbParameter("@Id", _productId) }
            );

            if (dt.Rows.Count > 0 && dt.Rows[0]["Code_barres"] != DBNull.Value)
            {
                string? existingBarcode = dt.Rows[0]["Code_barres"]?.ToString();
                if (!string.IsNullOrWhiteSpace(existingBarcode))
                {
                    _barcode = existingBarcode;
                    AutoSelectFormatForContent(_barcode);
                    DisplayBarcode();
                    return;
                }
            }
            previewContainer.Content = CreateEmptyPreviewVisual();
        }

        private void AutoSelectFormatForContent(string barcode)
        {
            bool isEan = barcode.Length is 12 or 13 && barcode.All(char.IsDigit);
            int targetIndex = isEan ? 0 : 1;
            if (cmbBarcodeType.SelectedIndex != targetIndex)
                cmbBarcodeType.SelectedIndex = targetIndex;
        }

        private void DisplayBarcode()
        {
            int.TryParse(txtCopies.Text, out int copies);
            txtLabelCount.Text = copies.ToString();

            if (string.IsNullOrWhiteSpace(_barcode))
            {
                previewContainer.Content = CreateEmptyPreviewVisual();
                return;
            }

            bool isA4 = (cmbLabelFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "A4";

            if (isA4)
            {
                previewContainer.Content = CreateA4PageVisual(copies);
            }
            else
            {
                var (pw, ph) = GetLabelPaperSize(cmbPrinters.SelectedItem?.ToString() ?? "");
                previewContainer.Content = CreateLabelVisual(pw, ph);
            }
        }

        private FrameworkElement CreateEmptyPreviewVisual()
        {
            return new Border
            {
                Width = 144,
                Height = 94,
                Background = System.Windows.Media.Brushes.White,
                Child = new TextBlock { Text = Strings.stock_barcode_no_barcode, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center, FontSize = 10 }
            };
        }

        private void OnSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_isLoaded) DisplayBarcode();
        }

        private void CmbBarcodeType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoaded) DisplayBarcode();
        }

        private async Task<bool> IsBarcodeUniqueAsync(string barcode)
        {
            var dt = await DatabaseService.QueryAsync("SELECT ID_Article FROM Stock WHERE Code_barres = @b AND ID_Article <> @id",
                new[] { new FbParameter("@b", barcode), new FbParameter("@id", _productId) });
            return dt.Rows.Count == 0;
        }

        private BarcodeFormat GetSelectedBarcodeFormat()
        {
            int selectedIndex = cmbBarcodeType.SelectedIndex;
            return selectedIndex switch
            {
                0 => BarcodeFormat.EAN_13,
                1 => BarcodeFormat.CODE_128,
                2 => BarcodeFormat.QR_CODE,
                _ => BarcodeFormat.EAN_13
            };
        }

        private (float width, float height) GetLabelPaperSize(string printerName)
        {
            var labelSize = PrintSettingsManager.GetSettings().BarcodeLabelSize;
            if (!string.IsNullOrEmpty(labelSize))
            {
                return labelSize switch
                {
                    "100x60" => (378f, 227f),
                    "75x50" => (283f, 189f),
                    "50x30" => (189f, 113f),
                    _ => (144f, 94f)
                };
            }

            if (string.IsNullOrEmpty(printerName))
                return (144f, 94f);

            bool isA4 = (cmbLabelFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "A4";
            if (isA4) return (794f, 1123f);

            try
            {
                var printer = new System.Drawing.Printing.PrinterSettings { PrinterName = printerName };
                float minW = float.MaxValue, minH = float.MaxValue;
                foreach (System.Drawing.Printing.PaperSize ps in printer.PaperSizes)
                {
                    if (ps.Width > 400 || ps.Height > 600) continue;
                    if (ps.Width < minW) minW = ps.Width;
                    if (ps.Height < minH) minH = ps.Height;
                }
                if (minW < float.MaxValue && minH < float.MaxValue)
                {
                    float w = minW / 100f * 96f;
                    float h = minH / 100f * 96f;
                    return (Math.Clamp(w, 120f, 400f), Math.Clamp(h, 60f, 600f));
                }
            }
            catch { }
            return (144f, 96f);
        }

        private async void BtnGenerateNew_Click(object sender, RoutedEventArgs e)
        {
            BarcodeFormat format = GetSelectedBarcodeFormat();
            string newBarcode = "";
            string baseRef = _reference?.Trim() ?? _productId.ToString();

            switch (format)
            {
                case BarcodeFormat.EAN_13:
                    if (baseRef.Length >= 12 && long.TryParse(baseRef.Substring(0, 12), out _))
                        newBarcode = GenerateEAN13FromBase(baseRef.Substring(0, 12));
                    else
                    {
                        long baseNum = 613000000000L + (_productId * 1000) + new Random().Next(100, 999);
                        newBarcode = GenerateEAN13FromBase(baseNum.ToString().Substring(0, 12));
                    }
                    break;
                case BarcodeFormat.CODE_128:
                case BarcodeFormat.QR_CODE:
                    newBarcode = baseRef;
                    break;
                default:
                    newBarcode = baseRef;
                    break;
            }

            if (await IsBarcodeUniqueAsync(newBarcode))
            {
                _barcode = newBarcode;
                DisplayBarcode();
            }
            else
            {
                if (format == BarcodeFormat.CODE_128 || format == BarcodeFormat.QR_CODE)
                {
                    _barcode = baseRef + "-" + new Random().Next(10, 99);
                    DisplayBarcode();
                }
                else
                {
                    MessageBox.Show(Strings.stock_barcode_exists, Strings.stock_barcode_attention, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private string GenerateEAN13FromBase(string base12)
        {
            int sum = 0;
            for (int i = 0; i < 12; i++)
            {
                int digit = base12[i] - '0';
                sum += (i % 2 == 0) ? digit : digit * 3;
            }
            int check = (10 - (sum % 10)) % 10;
            return base12 + check;
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Stock SET Code_barres = @Barcode WHERE ID_Article = @Id",
                    new[] { new FbParameter("@Barcode", _barcode), new FbParameter("@Id", _productId) }
                );
                MessageBox.Show(Strings.stock_barcode_save_success, Strings.stock_barcode_save_success_title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.stock_barcode_print_error, ex.Message), Strings.stock_barcode_error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int.TryParse(txtCopies.Text, out int copies);
                string printType = (cmbPrintType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Direct";

                if (printType == "PDF")
                {
                    await ExportToPdf(copies);
                }
                else
                {
                    PrintLabels(copies);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.stock_barcode_print_error, ex.Message), Strings.stock_barcode_error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PrintLabels(int copies)
        {
            string? printerName = cmbPrinters.SelectedItem?.ToString();
            bool isA4 = (cmbLabelFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "A4";

            var printDialog = new PrintDialog();

            if (!string.IsNullOrEmpty(printerName))
            {
                try { printDialog.PrintQueue = new LocalPrintServer().GetPrintQueue(printerName); }
                catch { }
            }

            if (printDialog.ShowDialog() == true)
            {
                // Use the final printer/page settings from the dialog
                string finalPrinter = printDialog.PrintQueue?.Name ?? printerName ?? "";
                var (w, h) = isA4 ? (794f, 1123f) : GetLabelPaperSize(finalPrinter);
                printDialog.PrintTicket = new PrintTicket
                {
                    PageMediaSize = new PageMediaSize(w, h)
                };

                if (isA4)
                {
                    var page = CreateA4PageVisual(copies);
                    printDialog.PrintVisual(page, "Barcode Sheet");
                }
                else
                {
                    for (int i = 0; i < copies; i++)
                    {
                        var label = CreateLabelVisual(w, h);
                        printDialog.PrintVisual(label, "Barcode Label");
                    }
                }
            }
        }

        private async Task ExportToPdf(int copies)
        {
            var saveDialog = new SaveFileDialog
            {
                Filter = "PDF files (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                FileName = $"Barcodes_{_reference}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf"
            };

            if (saveDialog.ShowDialog() != true) return;

            string tempImage = Path.Combine(Path.GetTempPath(), $"barcode_{Guid.NewGuid()}.png");
            try
            {
                var pixelData = new ZXing.BarcodeWriterPixelData
                {
                    Format = GetSelectedBarcodeFormat(),
                    Options = new ZXing.Common.EncodingOptions { Width = 300, Height = 100, Margin = 10 }
                }.Write(_barcode);

                using (var bitmap = new System.Drawing.Bitmap(pixelData.Width, pixelData.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    var bd = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, pixelData.Width, pixelData.Height),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    try { System.Runtime.InteropServices.Marshal.Copy(pixelData.Pixels, 0, bd.Scan0, pixelData.Pixels.Length); }
                    finally { bitmap.UnlockBits(bd); }
                    bitmap.Save(tempImage, System.Drawing.Imaging.ImageFormat.Png);
                }

                var pdfDoc = QuestPDF.Fluent.Document.Create(doc =>
                {
                    doc.Page(page =>
                    {
                        page.Size(QuestPDF.Helpers.PageSizes.A4);
                        page.Margin(10);
                        page.Content().Column(col =>
                        {
                            int perRow = 4;

                            for (int i = 0; i < copies; i += perRow)
                            {
                                int n = Math.Min(perRow, copies - i);
                                int idx = i;
                                col.Item().Row(row =>
                                {
                                    for (int j = 0; j < n; j++)
                                    {
                                        var cell = row.RelativeItem().Padding(3);
                                        cell.Border(0.5f).BorderColor(QuestPDF.Helpers.Colors.Grey.Lighten1).Column(c =>
                                        {
                                            if (chkShowDescription.IsChecked == true)
                                                c.Item().Padding(2).Text(_designation).FontSize(9).Bold().AlignCenter();

                                            c.Item().Height(40).AlignCenter().Image(tempImage).FitHeight();

                                            c.Item().Padding(1).Text(_barcode).FontSize(7).AlignCenter();

                                            c.Item().Padding(1).Row(r =>
                                            {
                                                r.RelativeItem().Text(string.Format(Strings.barcode_ref_format, _reference)).FontSize(7).FontColor(QuestPDF.Helpers.Colors.Grey.Darken1);
                                                if (chkShowPrice.IsChecked == true)
                                                {
                                                    decimal price = (cmbPriceType.SelectedIndex == 1) ? _prixGros : _prixDetail;
                                                    r.AutoItem().Text(string.Format(Strings.barcode_price_format, price)).FontSize(9).Bold().FontColor(QuestPDF.Helpers.Colors.Green.Darken1);
                                                }
                                            });
                                        });
                                    }
                                });
                            }
                        });
                    });
                });
                await Task.Run(() => pdfDoc.GeneratePdf(saveDialog.FileName));

                MessageBox.Show(Strings.stock_barcode_pdf_success, Strings.stock_barcode_info, MessageBoxButton.OK, MessageBoxImage.Information);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(saveDialog.FileName) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"PDF export failed: {ex.Message}", Strings.stock_barcode_error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (File.Exists(tempImage)) File.Delete(tempImage);
            }
        }

        private FrameworkElement CreateA4PageVisual(int copies)
        {
            int labelsPerRow = 4;
            int cols = Math.Min(labelsPerRow, copies);
            int rows = (int)Math.Ceiling((double)copies / labelsPerRow);

            double totalWidth = cols * (144 + 8) + 20;
            double totalHeight = rows * (94 + 8) + 20;

            var page = new Border
            {
                Width = Math.Max(794, totalWidth),
                Height = Math.Max(1123, totalHeight),
                Background = System.Windows.Media.Brushes.White,
                Padding = new Thickness(10)
            };
            var wrapPanel = new WrapPanel();
            for (int i = 0; i < copies; i++)
            {
                var label = CreateLabelVisual();
                label.Margin = new Thickness(4);
                wrapPanel.Children.Add(label);
            }
            page.Child = wrapPanel;
            return page;
        }

        private FrameworkElement CreateLabelVisual(double labelWidth = 144, double labelHeight = 96)
        {
            double scale = Math.Min(labelWidth / 144.0, labelHeight / 96.0);
            double baseFont = Math.Max(5, 9 * scale);
            double smallFont = Math.Max(4, 7 * scale);
            double priceFont = Math.Max(5, 9 * scale);
            var format = GetSelectedBarcodeFormat();
            int imgW, imgH;
            double maxW, maxH;
            if (format == ZXing.BarcodeFormat.QR_CODE)
            {
                int qrSize = (int)(180 * scale);
                imgW = qrSize; imgH = qrSize;
                maxW = 130 * scale;
                maxH = 130 * scale;
            }
            else
            {
                imgW = (int)(300 * scale);
                imgH = (int)(100 * scale);
                maxW = 130 * scale;
                maxH = 40 * scale;
            }

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16, GridUnitType.Star) });

            if (chkShowDescription.IsChecked == true)
            {
                var txtDesig = new TextBlock
                {
                    Text = _designation,
                    FontSize = baseFont,
                    FontWeight = FontWeights.Bold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Margin = new Thickness(4 * scale, 0, 4 * scale, 0)
                };
                Grid.SetRow(txtDesig, 0);
                grid.Children.Add(txtDesig);
            }

            var img = new System.Windows.Controls.Image
            {
                Stretch = Stretch.Uniform,
                MaxWidth = maxW,
                MaxHeight = maxH,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            img.Source = GenerateBarcodeImageSource(_barcode, GetSelectedBarcodeFormat(), imgW, imgH);
            Grid.SetRow(img, 1);
            grid.Children.Add(img);

            var txtBar = new TextBlock
            {
                Text = _barcode,
                FontSize = smallFont,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            Grid.SetRow(txtBar, 2);
            grid.Children.Add(txtBar);

            var footer = new Grid { Margin = new Thickness(2 * scale, 0, 2 * scale, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txtRef = new TextBlock
            {
                Text = string.Format(Strings.barcode_ref_format, _reference),
                FontSize = smallFont,
                Foreground = System.Windows.Media.Brushes.Gray,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            footer.Children.Add(txtRef);

            if (chkShowPrice.IsChecked == true)
            {
                decimal currentPrice = (cmbPriceType.SelectedIndex == 1) ? _prixGros : _prixDetail;
                var txtP = new TextBlock
                {
                    Text = string.Format(Strings.barcode_price_format, currentPrice),
                    FontSize = priceFont,
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = System.Windows.Media.Brushes.Green,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                };
                Grid.SetColumn(txtP, 1);
                footer.Children.Add(txtP);
            }

            Grid.SetRow(footer, 3);
            grid.Children.Add(footer);

            var border = new Border
            {
                Background = System.Windows.Media.Brushes.White,
                Width = labelWidth,
                Height = labelHeight,
                BorderBrush = System.Windows.Media.Brushes.LightGray,
                BorderThickness = new Thickness(0.5),
                Child = grid
            };
            return border;
        }

        private ImageSource? GenerateBarcodeImageSource(string content, BarcodeFormat format, int width = 300, int height = 100)
        {
            if (string.IsNullOrEmpty(content)) return null;
            try
            {
                var writer = new ZXing.BarcodeWriterPixelData
                {
                    Format = format,
                    Options = new EncodingOptions { Width = width, Height = height, Margin = Math.Max(2, 10 * width / 300) }
                };

                var pixelData = writer.Write(content);
                using (var bitmap = new System.Drawing.Bitmap(pixelData.Width, pixelData.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    var bitmapData = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, pixelData.Width, pixelData.Height),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    try
                    {
                        System.Runtime.InteropServices.Marshal.Copy(pixelData.Pixels, 0, bitmapData.Scan0, pixelData.Pixels.Length);
                    }
                    finally
                    {
                        bitmap.UnlockBits(bitmapData);
                    }

                    using (var ms = new MemoryStream())
                    {
                        bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        ms.Position = 0;
                        var bitmapImage = new BitmapImage();
                        bitmapImage.BeginInit();
                        bitmapImage.StreamSource = ms;
                        bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                        bitmapImage.EndInit();
                        return bitmapImage;
                    }
                }
            }
            catch
            {
                if (format == BarcodeFormat.EAN_13)
                    return GenerateBarcodeImageSource(content, BarcodeFormat.CODE_128, width, height);
                return null;
            }
        }

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e)
        {
            _zoomLevel = Math.Min(_zoomLevel + 0.25, 4.0);
            ApplyZoom();
        }

        private void BtnZoomOut_Click(object sender, RoutedEventArgs e)
        {
            _zoomLevel = Math.Max(_zoomLevel - 0.25, 0.25);
            ApplyZoom();
        }

        private void ApplyZoom()
        {
            previewScale.ScaleX = _zoomLevel;
            previewScale.ScaleY = _zoomLevel;
            txtZoomLevel.Text = $"{(int)(_zoomLevel * 100)}%";
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

        private void BtnMinusCopies_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtCopies.Text, out int copies) && copies > 1) txtCopies.Text = (--copies).ToString();
            if (_isLoaded) DisplayBarcode();
        }

        private void BtnPlusCopies_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtCopies.Text, out int copies)) txtCopies.Text = (++copies).ToString();
            else txtCopies.Text = "1";
            if (_isLoaded) DisplayBarcode();
        }
    }
}
