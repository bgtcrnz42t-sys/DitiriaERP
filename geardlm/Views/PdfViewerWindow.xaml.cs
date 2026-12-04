using Nexus.Resources;
using Nexus.Reports;
using Nexus.Services;
using System.Drawing.Printing;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PdfDocument = PdfiumViewer.PdfDocument;

namespace Nexus.Views
{
    public partial class PdfViewerWindow : Window
    {
        // Optional metadata needed to re-generate a sale invoice PDF when the TVA
        // toggles change (so the preview is refreshed without reopening the window).
        public class SaleInvoiceContext
        {
            public System.Collections.Generic.List<WholesaleSaleItem> Items { get; set; } = new();
            public ShopInfo Shop { get; set; } = new();
            public System.Func<string> TitleFactory { get; set; } = () => "";
            public System.Func<string> SubTitleFactory { get; set; } = () => "";
            public bool ShowClientInfo { get; set; } = true;
            public bool ShowDebtSummary { get; set; }
            public decimal Paid { get; set; }
            public decimal Remaining { get; set; }
            public decimal AncienCredit { get; set; }
            public decimal CreditApres { get; set; }
            public int ClientId { get; set; }
            public string CustomerName { get; set; } = "";

            public bool HasCustomer
            {
                get
                {
                    if (ClientId > 0) return true;
                    string name = CustomerName;
                    if (string.IsNullOrWhiteSpace(name) && Items != null && Items.Count > 0)
                        name = Items[0].Client ?? "";
                    name = (name ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(name)) return false;
                    if (name.Equals(Strings.report_sale_no_customer, StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals(Strings.sale_retail_passenger, StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("بدون عميل", StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("زبون عادي", StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("Sans client", StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("Client Comptoir", StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("Without customer", StringComparison.OrdinalIgnoreCase)) return false;
                    if (name.Equals("Passenger", StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                }
            }
        }

        private string _pdfPath;
        private PdfDocument? _pdfDocument;

        // Optional thermal ticket companion file (sale invoices only)
        private string? _ticketPdfPath;

        private SaleInvoiceContext? _saleInvoiceContext;

        public PdfViewerWindow(string pdfPath, string? title = null, string? ticketPdfPath = null, SaleInvoiceContext? saleInvoiceContext = null)
        {
            InitializeComponent();
            _pdfPath = pdfPath;
            _ticketPdfPath = ticketPdfPath;
            _saleInvoiceContext = saleInvoiceContext;
            this.Title = $"{(title ?? Strings.pdf_default_title)} - Ditiria Soft";

            Enum.TryParse<System.Windows.FlowDirection>(Strings.app_flow_direction, out var dir);
            this.FlowDirection = dir;

            this.Loaded += PdfViewerWindow_Loaded;
            this.Closed += PdfViewerWindow_Closed;
        }

        private async void PdfViewerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadPrinters();
            SetupPrintTypeSelector();
            SetupTvaSection();
            LoadPdf();
            await UpdateSendButtonStateAsync();
        }

        private async Task UpdateSendButtonStateAsync()
        {
            if (btnSendInvoice == null) return;

            bool hasCustomer = false;
            if (_saleInvoiceContext != null)
            {
                hasCustomer = _saleInvoiceContext.HasCustomer;
            }

            if (!hasCustomer)
            {
                var meta = GetInvoiceMetadata();
                if (!string.IsNullOrWhiteSpace(meta.invoiceNo))
                {
                    var cust = await DatabaseService.GetCustomerForInvoiceAsync(meta.invoiceNo, explicitClientId: 0, explicitClientName: meta.clientName);
                    if (cust != null && cust.ClientId > 0)
                        hasCustomer = true;
                }
            }

            btnSendInvoice.IsEnabled = hasCustomer;
            btnSendInvoice.Opacity = hasCustomer ? 1.0 : 0.4;
            btnSendInvoice.ToolTip = hasCustomer 
                ? Strings.send_invoice_title 
                : Strings.report_sale_no_customer;
        }

        private void SetupTvaSection()
        {
            if (gridTvaGroup == null) return;

            bool isSaleInvoice = _saleInvoiceContext != null;
            gridTvaGroup.Visibility = isSaleInvoice ? Visibility.Visible : Visibility.Collapsed;
            if (!isSaleInvoice) return;

            var settings = PrintSettingsManager.GetSettings();
            if (chkPriceHt != null)
            {
                chkPriceHt.IsChecked = settings.InvoiceShowPriceHtColumn;
                chkPriceHt.Checked += ChkTva_Changed;
                chkPriceHt.Unchecked += ChkTva_Changed;
            }
            if (chkTvaRate != null)
            {
                chkTvaRate.IsChecked = settings.InvoiceShowTvaRateColumn;
                chkTvaRate.Checked += ChkTva_Changed;
                chkTvaRate.Unchecked += ChkTva_Changed;
            }
            if (chkTotalTtc != null)
            {
                chkTotalTtc.IsChecked = settings.InvoiceSaleTotalTtc;
                chkTotalTtc.Checked += ChkTva_Changed;
                chkTotalTtc.Unchecked += ChkTva_Changed;
            }
            UpdateTvaSectionForPrintType();
        }

        private void UpdateTvaSectionForPrintType()
        {
            if (gridTvaGroup == null) return;

            // The TVA toggles only affect the A4 invoice PDF; hide them while a
            // thermal ticket is displayed.
            bool showingTicket = cbPrintType?.SelectedIndex == 1 && !string.IsNullOrEmpty(_ticketPdfPath);
            gridTvaGroup.Visibility = _saleInvoiceContext != null && !showingTicket ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void ChkTva_Changed(object sender, RoutedEventArgs e)
        {
            if (_saleInvoiceContext == null || chkPriceHt == null || chkTvaRate == null || chkTotalTtc == null) return;
            if (cbPrintType?.SelectedIndex == 1 && !string.IsNullOrEmpty(_ticketPdfPath)) return;

            var settings = PrintSettingsManager.GetSettings();
            settings.InvoiceShowPriceHtColumn = chkPriceHt.IsChecked == true;
            settings.InvoiceShowTvaRateColumn = chkTvaRate.IsChecked == true;
            settings.InvoiceSaleTotalTtc = chkTotalTtc.IsChecked == true;
            PrintSettingsManager.SaveSettings(settings);

            await RebuildInvoicePdfAsync();
        }

        private async Task RebuildInvoicePdfAsync()
        {
            try
            {
                var ctx = _saleInvoiceContext;
                if (ctx == null) return;
                var settings = PrintSettingsManager.GetSettings();

                byte[] bytes = await Task.Run(() =>
                {
                    var doc = new WholesaleSummaryReport(ctx.Items, ctx.Shop,
                        ctx.TitleFactory,
                        ctx.SubTitleFactory,
                        true);
                    doc.ShowClientInfo = ctx.ShowClientInfo;
                    doc.ShowDebtSummary = ctx.ShowDebtSummary;
                    doc.ShowPriceHtColumn = settings.InvoiceShowPriceHtColumn;
                    doc.ShowTvaRateColumn = settings.InvoiceShowTvaRateColumn;
                    doc.SaleTotalTtc = settings.InvoiceSaleTotalTtc;
                    return doc.GeneratePdfBytes();
                });

                string path = Path.Combine(Path.GetTempPath(), $"Facture_Tva_{DateTime.Now:yyyyMMdd_HHmmss_fff}.pdf");
                File.WriteAllBytes(path, bytes);

                _pdfPath = path;
                LoadPdf();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.pdf_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SetupPrintTypeSelector()
        {
            if (gridPrintType == null || cbPrintType == null) return;

            bool hasTicket = !string.IsNullOrEmpty(_ticketPdfPath) && File.Exists(_ticketPdfPath);
            gridPrintType.Visibility = hasTicket ? Visibility.Visible : Visibility.Collapsed;
            if (!hasTicket) return;

            // Default selection follows the general print settings
            cbPrintType.SelectedIndex =
                PrintSettingsManager.GetSettings().PrintType == "Ticket" ? 1 : 0;
            cbPrintType.SelectionChanged += CbPrintType_SelectionChanged;
            UpdateTvaSectionForPrintType();
        }

        private void CbPrintType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (gridPrintType == null || cbPrintType == null) return;
            if (cbPrintType.SelectedIndex < 0) return;

            string target = cbPrintType.SelectedIndex == 1 && !string.IsNullOrEmpty(_ticketPdfPath)
                ? _ticketPdfPath
                : _pdfPath;
            if (target == null) return;
            _pdfPath = target;
            LoadPdf();
            UpdateTvaSectionForPrintType();
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                this.DragMove();
            }
        }

        private void LoadPrinters()
        {
            try
            {
                cbPrinters.Items.Clear();
                foreach (string printer in PrinterSettings.InstalledPrinters)
                {
                    cbPrinters.Items.Add(printer);
                }

                // Select default printer
                PrinterSettings settings = new PrinterSettings();
                string defaultPrinter = settings.PrinterName;
                if (cbPrinters.Items.Contains(defaultPrinter))
                {
                    cbPrinters.SelectedItem = defaultPrinter;
                }
                else if (cbPrinters.Items.Count > 0)
                {
                    cbPrinters.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.pdf_printer_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadPdf()
        {
            try
            {
                if (_pdfDocument != null)
                {
                    pdfRenderer.Document = null;
                    _pdfDocument.Dispose();
                    _pdfDocument = null;
                }

                if (File.Exists(_pdfPath))
                {
                    _pdfDocument = PdfDocument.Load(_pdfPath);
                    pdfRenderer.Document = _pdfDocument;

                    // Set dynamic sheet label
                    if (txtPagesLabel != null && _pdfDocument != null)
                    {
                        int pageCount = _pdfDocument.PageCount;
                        txtPagesLabel.Text = string.Format(Strings.pdf_pages_label, pageCount);
                    }
                }
                else
                {
                    MessageBox.Show(Strings.pdf_file_not_found, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.pdf_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CbPages_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (gridCustomPages == null) return;

            if (cbPages.SelectedIndex == 1) // Custom
            {
                gridCustomPages.Visibility = Visibility.Visible;
            }
            else
            {
                gridCustomPages.Visibility = Visibility.Collapsed;
            }
        }

        private void TxtCopies_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            // Only allow digits
            e.Handled = !char.IsDigit(e.Text, e.Text.Length - 1);
        }

        private void BtnMinusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtCopies.Text, out int val) && val > 1)
            {
                txtCopies.Text = (val - 1).ToString();
            }
            else
            {
                txtCopies.Text = "1";
            }
        }

        private void BtnPlusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtCopies.Text, out int val))
            {
                txtCopies.Text = (val + 1).ToString();
            }
            else
            {
                txtCopies.Text = "1";
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private async void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!File.Exists(_pdfPath))
                {
                    MessageBox.Show(Strings.pdf_file_missing, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                string? selectedPrinter = cbPrinters.SelectedItem?.ToString();
                if (string.IsNullOrEmpty(selectedPrinter))
                {
                    MessageBox.Show(Strings.pdf_select_printer, Strings.error_warning, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                int copies = 1;
                int.TryParse(txtCopies.Text, out copies);
                if (copies < 1) copies = 1;

                bool isColor = cbColor.SelectedIndex == 0;

                // Capture UI values before background thread
                int pageMode = cbPages.SelectedIndex;
                string pageRangeText = txtCustomPages.Text.Trim();

                // Save print settings as default if checkbox is checked
                if (chkSkipPrintDialog.IsChecked == true)
                {
                    SaveDefaultPrintSettings(selectedPrinter, copies, isColor, true);
                }

                await Task.Run(() =>
                {
                    using (var doc = PdfDocument.Load(_pdfPath))
                    {
                        using (var printDoc = doc.CreatePrintDocument())
                        {
                            printDoc.PrinterSettings.PrinterName = selectedPrinter;
                            printDoc.PrinterSettings.Copies = (short)copies;
                            printDoc.DefaultPageSettings.Color = isColor;

                            // Auto-detect thermal printer and apply thermal formatting
                            string printerLower = selectedPrinter.ToLower();
                            if (printerLower.Contains("thermal") || printerLower.Contains("pos") || printerLower.Contains("xprinter") || printerLower.Contains("80") || printerLower.Contains("receipt") || printerLower.Contains("58"))
                            {
                                PaperSize? thermalSize = null;
                                foreach (PaperSize size in printDoc.PrinterSettings.PaperSizes)
                                {
                                    string nameLower = size.PaperName.ToLower();
                                    if (nameLower.Contains("80") || nameLower.Contains("roll") || nameLower.Contains("receipt") || nameLower.Contains("ticket"))
                                    {
                                        thermalSize = size;
                                        break;
                                    }
                                }

                                if (thermalSize != null)
                                {
                                    printDoc.DefaultPageSettings.PaperSize = thermalSize;
                                }

                                printDoc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
                            }

                            // Custom page range
                            if (pageMode == 1) // Custom
                            {
                                if (!string.IsNullOrEmpty(pageRangeText))
                                {
                                    printDoc.PrinterSettings.PrintRange = PrintRange.SomePages;

                                    var parts = pageRangeText.Split('-');
                                    if (parts.Length == 2 && int.TryParse(parts[0], out int from) && int.TryParse(parts[1], out int to))
                                    {
                                        printDoc.PrinterSettings.FromPage = from;
                                        printDoc.PrinterSettings.ToPage = to;
                                    }
                                    else if (int.TryParse(pageRangeText, out int singlePage))
                                    {
                                        printDoc.PrinterSettings.FromPage = singlePage;
                                        printDoc.PrinterSettings.ToPage = singlePage;
                                    }
                                }
                            }

                            printDoc.Print();
                        }
                    }
                });

                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.pdf_print_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveDefaultPrintSettings(string printer, int copies, bool isColor, bool skipDialog)
        {
            try
            {
                string color = isColor ? "Color" : "Black and white";

                var current = PrintSettingsManager.GetSettings();
                var settings = new DatabaseService.PrintSettings
                {
                    DefaultPrinter = printer,
                    DefaultCopies = copies,
                    DefaultLayout = "Portrait",
                    DefaultColor = color,
                    SkipPrintDialog = skipDialog,
                    DisableLogo = current.DisableLogo
                };

                PrintSettingsManager.SaveSettings(settings);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.pdf_save_settings_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PdfViewerWindow_Closed(object? sender, EventArgs? e)
        {
            if (_pdfDocument != null)
            {
                pdfRenderer.Document = null;
                _pdfDocument.Dispose();
                _pdfDocument = null;
            }
        }
    
        private string GetActivePdfPath()
        {
            return (cbPrintType?.SelectedIndex == 1 && !string.IsNullOrEmpty(_ticketPdfPath))
                ? _ticketPdfPath
                : _pdfPath;
        }

        private (string invoiceNo, string clientName, decimal total, decimal paid, decimal remaining, decimal ancienCredit, decimal creditApres) GetInvoiceMetadata()
        {
            string invoiceNo = "";
            string clientName = "";
            decimal total = 0;
            decimal paid = _saleInvoiceContext?.Paid ?? 0;
            decimal remaining = _saleInvoiceContext?.Remaining ?? 0;
            decimal ancienCredit = _saleInvoiceContext?.AncienCredit ?? 0;
            decimal creditApres = _saleInvoiceContext?.CreditApres ?? 0;

            if (_saleInvoiceContext?.Items != null && _saleInvoiceContext.Items.Count > 0)
            {
                var first = _saleInvoiceContext.Items[0];
                invoiceNo = first.InvoiceNo ?? "";
                clientName = first.Client ?? "";
                total = _saleInvoiceContext.Items.Sum(i => i.Qty * i.Price);
                if (paid <= 0 && first.MontantPaye > 0) paid = first.MontantPaye;
                if (remaining <= 0 && first.MontantRestant > 0) remaining = first.MontantRestant;
                if (ancienCredit <= 0 && first.AncienCredit > 0) ancienCredit = first.AncienCredit;
                if (creditApres <= 0 && first.CreditApres > 0) creditApres = first.CreditApres;
                if (paid <= 0 && remaining <= 0 && total > 0) paid = total;
            }

            if (string.IsNullOrEmpty(invoiceNo))
            {
                string activePdf = GetActivePdfPath();
                string rawName = Path.GetFileNameWithoutExtension(activePdf)
                    .Replace("Ticket_", "")
                    .Replace("Facture_", "")
                    .Replace("Invoice_", "")
                    .Trim();
                invoiceNo = System.Text.RegularExpressions.Regex.Replace(rawName, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
                if (string.IsNullOrWhiteSpace(invoiceNo))
                    invoiceNo = rawName;
            }

            return (invoiceNo, clientName, total, paid, remaining, ancienCredit, creditApres);
        }

        private async Task<DatabaseService.InvoiceCustomerInfo?> ResolveCustomerAsync()
        {
            var meta = GetInvoiceMetadata();
            return await DatabaseService.GetCustomerForInvoiceAsync(meta.invoiceNo, explicitClientId: 0, explicitClientName: meta.clientName);
        }

        private async void BtnSendInvoice_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string activePdf = GetActivePdfPath();
                if (!File.Exists(activePdf)) return;

                var meta = GetInvoiceMetadata();

                // If totals or client info or debt summary are not populated from context, fetch directly from facture in database
                if (meta.total <= 0 || (meta.paid <= 0 && meta.remaining <= 0) || string.IsNullOrWhiteSpace(meta.clientName) || (meta.ancienCredit <= 0 && meta.creditApres <= 0))
                {
                    var fin = await DatabaseService.GetInvoiceFinancialsAsync(meta.invoiceNo);
                    if (fin != null && fin.Total > 0)
                    {
                        if (meta.total <= 0) meta.total = fin.Total;
                        if (meta.paid <= 0 && fin.Paid > 0) meta.paid = fin.Paid;
                        if (meta.remaining <= 0 && fin.Remaining > 0) meta.remaining = fin.Remaining;
                        if (meta.ancienCredit <= 0 && fin.AncienCredit > 0) meta.ancienCredit = fin.AncienCredit;
                        if (meta.creditApres <= 0 && fin.CreditApres > 0) meta.creditApres = fin.CreditApres;
                        if (meta.paid <= 0 && meta.remaining <= 0 && meta.total > 0) meta.paid = meta.total;
                        if (string.IsNullOrWhiteSpace(meta.clientName) && !string.IsNullOrWhiteSpace(fin.ClientName))
                            meta.clientName = fin.ClientName;
                    }
                }

                var cust = await DatabaseService.GetCustomerForInvoiceAsync(meta.invoiceNo, explicitClientId: 0, explicitClientName: meta.clientName);

                var dlg = new SendInvoiceDialog(
                    meta.invoiceNo,
                    activePdf,
                    clientId: cust?.ClientId ?? 0,
                    customerName: cust?.ClientName ?? meta.clientName,
                    phone: cust?.Phone ?? "",
                    email: cust?.Email ?? "",
                    total: meta.total,
                    paid: meta.paid,
                    remaining: meta.remaining,
                    ancienCredit: meta.ancienCredit,
                    creditApres: meta.creditApres)
                {
                    Owner = this
                };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
