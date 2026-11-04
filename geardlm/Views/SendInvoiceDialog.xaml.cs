using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class SendInvoiceDialog : Window
    {
        // Distinct Colors for Variables & Values
        private static readonly SolidColorBrush BrushClient = new(Color.FromRgb(29, 78, 216));      // #1D4ED8 Blue
        private static readonly SolidColorBrush BrushInvoice = new(Color.FromRgb(109, 40, 217));    // #6D28D9 Purple
        private static readonly SolidColorBrush BrushTotal = new(Color.FromRgb(4, 120, 87));        // #047857 Emerald Green
        private static readonly SolidColorBrush BrushPaid = new(Color.FromRgb(15, 118, 110));       // #0F766E Teal
        private static readonly SolidColorBrush BrushRemaining = new(Color.FromRgb(185, 28, 28));   // #B91C1C Red
        private static readonly SolidColorBrush BrushAncienCredit = new(Color.FromRgb(217, 119, 6)); // #D97706 Warm Amber
        private static readonly SolidColorBrush BrushCreditApres = new(Color.FromRgb(190, 24, 93));   // #BE185D Rose / Magenta
        private static readonly SolidColorBrush BrushShop = new(Color.FromRgb(180, 83, 9));         // #B45309 Amber
        private static readonly SolidColorBrush BrushMeta = new(Color.FromRgb(71, 85, 105));        // #475569 Slate
        private static readonly SolidColorBrush BrushDefault = new(Color.FromRgb(30, 41, 59));      // #1E293B Dark Slate

        private readonly string _invoiceNo;
        private readonly string _pdfPath;
        private int _resolvedClientId;
        private string _customerName;
        private decimal _total;
        private decimal _paid;
        private decimal _remaining;
        private decimal _ancienCredit;
        private decimal _creditApres;
        private readonly bool? _preferWhatsApp;
        private ShopInfo? _shop;

        public SendInvoiceDialog(
            string invoiceNo,
            string pdfPath,
            int clientId = 0,
            string customerName = "",
            string phone = "",
            string email = "",
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            decimal ancienCredit = 0,
            decimal creditApres = 0,
            bool? preferWhatsApp = null)
        {
            InitializeComponent();
            string cleanInv = (invoiceNo ?? "")
                .Replace("Ticket_", "")
                .Replace("Facture_", "")
                .Replace("Invoice_", "")
                .Trim();
            cleanInv = System.Text.RegularExpressions.Regex.Replace(cleanInv, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
            _invoiceNo = !string.IsNullOrWhiteSpace(cleanInv) ? cleanInv : (invoiceNo ?? "");
            _pdfPath = pdfPath;
            _resolvedClientId = clientId;
            _customerName = customerName;
            _total = total;
            _paid = paid;
            _remaining = remaining;
            _ancienCredit = ancienCredit;
            _creditApres = creditApres;
            _preferWhatsApp = preferWhatsApp;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
            {
                FlowDirection = dir;
            }

            lblInvoiceSubtitle.Text = $"{Strings.rpt_ticket_facture} #{_invoiceNo}";
            txtCustomerNameDisplay.Text = !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            txtPhone.Text = phone ?? "";
            txtEmail.Text = email ?? "";

            InitPdfCard();

            if (_resolvedClientId <= 0)
            {
                chkSaveContact.Visibility = Visibility.Collapsed;
            }
        }

        private void InitPdfCard()
        {
            try
            {
                if (File.Exists(_pdfPath))
                {
                    lblPdfFileName.Text = Path.GetFileName(_pdfPath);
                    long bytes = new FileInfo(_pdfPath).Length;
                    lblPdfFileSize.Text = $"PDF • {bytes / 1024} KB";
                }
                else
                {
                    lblPdfFileName.Text = $"Facture_{_invoiceNo}.pdf";
                    lblPdfFileSize.Text = "PDF";
                }
            }
            catch
            {
                lblPdfFileName.Text = $"Facture_{_invoiceNo}.pdf";
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _shop = await DatabaseService.GetShopInfoAsync();

                // 1. Fetch exact invoice financials directly from the Facture in database
                var financials = await DatabaseService.GetInvoiceFinancialsAsync(_invoiceNo, _resolvedClientId, _customerName);
                if (financials != null)
                {
                    if (_total <= 0 && financials.Total > 0)
                        _total = financials.Total;

                    if (_paid <= 0 && financials.Paid > 0)
                        _paid = financials.Paid;

                    if (_remaining <= 0 && financials.Remaining > 0)
                        _remaining = financials.Remaining;

                    if (_ancienCredit <= 0 && financials.AncienCredit > 0)
                        _ancienCredit = financials.AncienCredit;

                    if (_creditApres <= 0 && financials.CreditApres > 0)
                        _creditApres = financials.CreditApres;

                    // If paid and remaining are still 0 but total > 0, full cash sale
                    if (_paid <= 0 && _remaining <= 0 && _total > 0)
                    {
                        _paid = _total;
                        _remaining = 0m;
                    }

                    if (_creditApres <= 0 && (_ancienCredit > 0 || _remaining > 0))
                    {
                        _creditApres = _ancienCredit + _remaining;
                    }

                    if (_resolvedClientId <= 0 && financials.ClientId > 0)
                        _resolvedClientId = financials.ClientId;

                    if ((string.IsNullOrWhiteSpace(_customerName) || _customerName == Strings.sale_retail_passenger || _customerName == Strings.pos_no_client) && !string.IsNullOrWhiteSpace(financials.ClientName))
                    {
                        _customerName = financials.ClientName;
                        txtCustomerNameDisplay.Text = financials.ClientName;
                    }

                    if (string.IsNullOrWhiteSpace(txtPhone.Text) && !string.IsNullOrWhiteSpace(financials.Phone))
                    {
                        txtPhone.Text = financials.Phone;
                    }

                    if (string.IsNullOrWhiteSpace(txtEmail.Text) && !string.IsNullOrWhiteSpace(financials.Email))
                    {
                        txtEmail.Text = financials.Email;
                    }
                }

                // 2. Automatically retrieve phone/email from client profile if still missing
                if (_resolvedClientId <= 0 || string.IsNullOrWhiteSpace(txtPhone.Text) || string.IsNullOrWhiteSpace(txtEmail.Text))
                {
                    var cust = await DatabaseService.GetCustomerForInvoiceAsync(_invoiceNo, _resolvedClientId, _customerName);
                    if (cust != null)
                    {
                        if (_resolvedClientId <= 0) _resolvedClientId = cust.ClientId;
                        if (!string.IsNullOrWhiteSpace(cust.ClientName) && 
                            (string.IsNullOrWhiteSpace(_customerName) || _customerName == Strings.sale_retail_passenger || _customerName == Strings.pos_no_client))
                        {
                            _customerName = cust.ClientName;
                            txtCustomerNameDisplay.Text = cust.ClientName;
                        }
                        if (string.IsNullOrWhiteSpace(txtPhone.Text) && !string.IsNullOrWhiteSpace(cust.Phone))
                        {
                            txtPhone.Text = cust.Phone;
                        }
                        if (string.IsNullOrWhiteSpace(txtEmail.Text) && !string.IsNullOrWhiteSpace(cust.Email))
                        {
                            txtEmail.Text = cust.Email;
                        }
                    }
                }

                // 3. Pre-populate message with actual facture VALUES
                string customTmpl = await DatabaseService.GetInvoiceMessageTemplateAsync();
                string template = (!string.IsNullOrWhiteSpace(customTmpl) && customTmpl.Contains("{ancien_credit}"))
                    ? customTmpl
                    : InvoiceDeliveryService.GetDefaultTemplate(_ancienCredit);
                string populatedMsg = InvoiceDeliveryService.FormatMessageTemplate(
                    template, _invoiceNo, _customerName, _shop, _total, _paid, _remaining, _ancienCredit, _creditApres);
                RenderColoredMessage(populatedMsg);

                // Detect WhatsApp Desktop vs Web
                bool isDesktop = InvoiceDeliveryService.IsWhatsAppDesktopInstalled();
                txtWhatsAppBtnLabel.Text = isDesktop
                    ? (Strings.send_invoice_whatsapp + " (Desktop)")
                    : (Strings.send_invoice_whatsapp + " (Web)");

                if (_resolvedClientId > 0)
                {
                    chkSaveContact.Visibility = Visibility.Visible;
                    chkSaveContact.IsChecked = true;
                }
                else
                {
                    chkSaveContact.Visibility = Visibility.Collapsed;
                }

                if (_preferWhatsApp == true && string.IsNullOrWhiteSpace(txtPhone.Text))
                {
                    txtPhone.Focus();
                }
                else if (_preferWhatsApp == false && string.IsNullOrWhiteSpace(txtEmail.Text))
                {
                    txtEmail.Focus();
                }
            }
            catch { }
        }

        private static SolidColorBrush GetBrushForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client")) return BrushClient;
            if (lower.Contains("invoice")) return BrushInvoice;
            if (lower.Contains("total") || lower.Contains("montant")) return BrushTotal;
            if (lower.Contains("ancien") || lower.Contains("old")) return BrushAncienCredit;
            if (lower.Contains("paid") || lower.Contains("paye") || lower.Contains("versement")) return BrushPaid;
            if (lower.Contains("remaining") || lower.Contains("reste")) return BrushRemaining;
            if (lower.Contains("apres") || lower.Contains("solde") || lower.Contains("current_debt") || lower.Contains("debt")) return BrushCreditApres;
            if (lower.Contains("shop")) return BrushShop;
            if (lower.Contains("date") || lower.Contains("phone")) return BrushMeta;
            return BrushDefault;
        }

        private string GetValueForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client"))
                return !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            if (lower.Contains("invoice"))
                return _invoiceNo;
            if (lower.Contains("total") || lower.Contains("montant"))
                return _total > 0 ? $"{_total:N2}" : "0.00";
            if (lower.Contains("ancien") || lower.Contains("old"))
                return _ancienCredit > 0 ? $"{_ancienCredit:N2}" : "0.00";
            if (lower.Contains("paid") || lower.Contains("paye") || lower.Contains("versement"))
                return _paid > 0 ? $"{_paid:N2}" : "0.00";
            if (lower.Contains("remaining") || lower.Contains("reste"))
                return _remaining > 0 ? $"{_remaining:N2}" : "0.00";
            if (lower.Contains("apres") || lower.Contains("solde") || lower.Contains("current_debt") || lower.Contains("debt"))
                return _creditApres > 0 ? $"{_creditApres:N2}" : (_remaining > 0 ? $"{_remaining:N2}" : "0.00");
            if (lower.Contains("shop"))
                return !string.IsNullOrWhiteSpace(_shop?.ShopName) ? _shop.ShopName : "Nexus";
            if (lower.Contains("date"))
                return DateTime.Now.ToString("dd/MM/yyyy");
            if (lower.Contains("phone"))
                return _shop?.Phone ?? "";
            return tag;
        }

        private void RenderColoredMessage(string contentToParse)
        {
            contentToParse ??= "";

            var targets = new List<(string token, SolidColorBrush brush, bool bold)>();

            // 1. Highlight the actual values with their designated colors
            if (!string.IsNullOrWhiteSpace(_customerName) && _customerName != Strings.sale_retail_passenger)
                targets.Add((_customerName, BrushClient, true));

            if (!string.IsNullOrWhiteSpace(_invoiceNo))
            {
                targets.Add(("#" + _invoiceNo, BrushInvoice, true));
                targets.Add((_invoiceNo, BrushInvoice, true));
            }

            if (_total > 0)
            {
                targets.Add((_total.ToString("N2"), BrushTotal, true));
                targets.Add((_total.ToString("0.00"), BrushTotal, true));
            }

            if (_ancienCredit > 0)
            {
                targets.Add((_ancienCredit.ToString("N2"), BrushAncienCredit, true));
                targets.Add((_ancienCredit.ToString("0.00"), BrushAncienCredit, true));
            }

            if (_paid > 0)
            {
                targets.Add((_paid.ToString("N2"), BrushPaid, true));
                targets.Add((_paid.ToString("0.00"), BrushPaid, true));
            }

            if (_remaining > 0)
            {
                targets.Add((_remaining.ToString("N2"), BrushRemaining, true));
                targets.Add((_remaining.ToString("0.00"), BrushRemaining, true));
            }

            if (_creditApres > 0)
            {
                targets.Add((_creditApres.ToString("N2"), BrushCreditApres, true));
                targets.Add((_creditApres.ToString("0.00"), BrushCreditApres, true));
            }

            string shopName = _shop?.ShopName ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
                targets.Add((shopName, BrushShop, true));

            // Highlight date
            targets.Add((DateTime.Now.ToString("dd/MM/yyyy"), BrushMeta, true));

            // Also support raw tags in case user pastes or types them
            targets.Add(("{client}", BrushClient, true));
            targets.Add(("{client_name}", BrushClient, true));
            targets.Add(("{invoice}", BrushInvoice, true));
            targets.Add(("{invoice_no}", BrushInvoice, true));
            targets.Add(("{total}", BrushTotal, true));
            targets.Add(("{montant}", BrushTotal, true));
            targets.Add(("{ancien_credit}", BrushAncienCredit, true));
            targets.Add(("{ancien_solde}", BrushAncienCredit, true));
            targets.Add(("{old_debt}", BrushAncienCredit, true));
            targets.Add(("{paid}", BrushPaid, true));
            targets.Add(("{versement}", BrushPaid, true));
            targets.Add(("{paye}", BrushPaid, true));
            targets.Add(("{remaining}", BrushRemaining, true));
            targets.Add(("{reste}", BrushRemaining, true));
            targets.Add(("{credit_apres}", BrushCreditApres, true));
            targets.Add(("{nouveau_solde}", BrushCreditApres, true));
            targets.Add(("{solde_total}", BrushCreditApres, true));
            targets.Add(("{current_debt}", BrushCreditApres, true));
            targets.Add(("{debt}", BrushCreditApres, true));
            targets.Add(("{shop}", BrushShop, true));
            targets.Add(("{shop_name}", BrushShop, true));
            targets.Add(("{date}", BrushMeta, true));
            targets.Add(("{phone}", BrushMeta, true));

            var distinctTargets = targets
                .Where(t => !string.IsNullOrEmpty(t.token))
                .GroupBy(t => t.token)
                .Select(g => g.First())
                .OrderByDescending(t => t.token.Length)
                .ToList();

            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = (Strings.app_flow_direction == "RightToLeft") ? TextAlignment.Right : TextAlignment.Left
            };

            string[] lines = contentToParse.Replace("\r\n", "\n").Split('\n');
            foreach (var line in lines)
            {
                var p = new Paragraph
                {
                    Margin = new Thickness(0, 0, 0, 2),
                    LineHeight = 16
                };

                if (string.IsNullOrEmpty(line))
                {
                    p.Inlines.Add(new Run(""));
                    doc.Blocks.Add(p);
                    continue;
                }

                int pos = 0;
                while (pos < line.Length)
                {
                    int bestIdx = -1;
                    (string token, SolidColorBrush brush, bool bold) bestTarget = default;

                    foreach (var target in distinctTargets)
                    {
                        int idx = line.IndexOf(target.token, pos, StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0 && (bestIdx == -1 || idx < bestIdx))
                        {
                            bestIdx = idx;
                            bestTarget = target;
                        }
                    }

                    if (bestIdx == -1)
                    {
                        p.Inlines.Add(new Run(line.Substring(pos))
                        {
                            Foreground = BrushDefault,
                            FontWeight = FontWeights.Normal
                        });
                        break;
                    }

                    if (bestIdx > pos)
                    {
                        p.Inlines.Add(new Run(line.Substring(pos, bestIdx - pos))
                        {
                            Foreground = BrushDefault,
                            FontWeight = FontWeights.Normal
                        });
                    }

                    string matchedText = line.Substring(bestIdx, bestTarget.token.Length);
                    p.Inlines.Add(new Run(matchedText)
                    {
                        Foreground = bestTarget.brush,
                        FontWeight = bestTarget.bold ? FontWeights.Bold : FontWeights.Normal
                    });

                    pos = bestIdx + bestTarget.token.Length;
                }

                doc.Blocks.Add(p);
            }

            rtbMessage.Document = doc;
        }

        private string GetCurrentMessageText()
        {
            try
            {
                var range = new TextRange(rtbMessage.Document.ContentStart, rtbMessage.Document.ContentEnd);
                return range.Text.TrimEnd('\r', '\n');
            }
            catch
            {
                return "";
            }
        }

        private string ConvertValuesToTemplate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";

            string tmpl = text;
            if (!string.IsNullOrWhiteSpace(_customerName) && _customerName != Strings.sale_retail_passenger)
            {
                tmpl = tmpl.Replace(_customerName, "{client}");
            }

            if (!string.IsNullOrWhiteSpace(_invoiceNo))
            {
                tmpl = tmpl.Replace("#" + _invoiceNo, "#{invoice}");
                tmpl = tmpl.Replace(_invoiceNo, "{invoice}");
            }

            if (_total > 0)
            {
                tmpl = tmpl.Replace($"{_total:N2}", "{total}");
                tmpl = tmpl.Replace($"{_total:0.00}", "{total}");
            }

            if (_ancienCredit > 0)
            {
                tmpl = tmpl.Replace($"{_ancienCredit:N2}", "{ancien_credit}");
                tmpl = tmpl.Replace($"{_ancienCredit:0.00}", "{ancien_credit}");
            }

            if (_paid > 0)
            {
                tmpl = tmpl.Replace($"{_paid:N2}", "{paid}");
                tmpl = tmpl.Replace($"{_paid:0.00}", "{paid}");
            }

            if (_remaining > 0)
            {
                tmpl = tmpl.Replace($"{_remaining:N2}", "{remaining}");
                tmpl = tmpl.Replace($"{_remaining:0.00}", "{remaining}");
            }

            if (_creditApres > 0)
            {
                tmpl = tmpl.Replace($"{_creditApres:N2}", "{credit_apres}");
                tmpl = tmpl.Replace($"{_creditApres:0.00}", "{credit_apres}");
            }

            string shopName = _shop?.ShopName ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
            {
                tmpl = tmpl.Replace(shopName, "{shop}");
            }

            return tmpl;
        }

        private string GetFinalFormattedMessage()
        {
            string raw = GetCurrentMessageText();
            return InvoiceDeliveryService.FormatMessageTemplate(
                raw, _invoiceNo, _customerName, _shop, _total, _paid, _remaining, _ancienCredit, _creditApres);
        }

        private void AttachedFacture_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && File.Exists(_pdfPath))
            {
                try
                {
                    var dataObject = new DataObject(DataFormats.FileDrop, new string[] { _pdfPath });
                    DragDrop.DoDragDrop(this, dataObject, DragDropEffects.Copy);
                }
                catch { }
            }
        }

        private async void BtnCopyPdf_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(_pdfPath)) return;
            try
            {
                var files = new System.Collections.Specialized.StringCollection { _pdfPath };
                Clipboard.SetFileDropList(files);

                // Visual feedback
                btnCopyPdf.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231)); // light green
                btnCopyPdf.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                txtCopyPdfLabel.Text = Strings.send_invoice_file_copied;

                await Task.Delay(2000);

                btnCopyPdf.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                btnCopyPdf.Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                txtCopyPdfLabel.Text = Strings.send_invoice_copy_file;
            }
            catch { }
        }

        private async void BtnCopyMessage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = GetFinalFormattedMessage();
                if (!string.IsNullOrEmpty(text))
                {
                    Clipboard.SetText(text);

                    // Visual feedback
                    txtCopyMsgLabel.Text = Strings.send_invoice_msg_copied;
                    await Task.Delay(2000);
                    txtCopyMsgLabel.Text = Strings.send_invoice_copy_msg;
                }
            }
            catch { }
        }

        private void BtnInsertVar_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button btn && btn.Tag is string tag)
                {
                    string valueToInsert = GetValueForVariable(tag);
                    var brush = GetBrushForVariable(tag);

                    var selection = rtbMessage.Selection;
                    if (selection != null)
                    {
                        selection.Text = valueToInsert;
                        selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
                        selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
                        rtbMessage.CaretPosition = selection.End;
                        rtbMessage.Focus();
                    }
                }
            }
            catch { }
        }

        private async void BtnSaveTemplate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string currentText = GetCurrentMessageText();
                if (string.IsNullOrWhiteSpace(currentText)) return;

                string templateToSave = ConvertValuesToTemplate(currentText);
                await DatabaseService.SaveInvoiceMessageTemplateAsync(templateToSave);

                // Visual confirmation
                lblSaveTemplate.Text = Strings.send_invoice_template_saved;
                await Task.Delay(2200);
                lblSaveTemplate.Text = Strings.send_invoice_save_template;
            }
            catch { }
        }

        private async void BtnResetTemplate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await DatabaseService.SaveInvoiceMessageTemplateAsync("");
                _shop ??= await DatabaseService.GetShopInfoAsync();
                string defaultTmpl = InvoiceDeliveryService.GetDefaultTemplate(_ancienCredit);
                string populatedMsg = InvoiceDeliveryService.FormatMessageTemplate(
                    defaultTmpl, _invoiceNo, _customerName, _shop, _total, _paid, _remaining, _ancienCredit, _creditApres);
                RenderColoredMessage(populatedMsg);
            }
            catch { }
        }

        private async void BtnWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            string phone = txtPhone.Text.Trim();
            if (string.IsNullOrWhiteSpace(phone))
            {
                MessageBox.Show(Strings.send_invoice_invalid_phone, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPhone.Focus();
                return;
            }

            _shop ??= await DatabaseService.GetShopInfoAsync();
            string finalMsg = GetFinalFormattedMessage();

            var result = InvoiceDeliveryService.OpenWhatsAppWithInvoice(
                phone, _invoiceNo, _pdfPath, _customerName, _shop, _total, _paid, _remaining, finalMsg);

            if (result.success)
            {
                await SaveCustomerContactIfNeededAsync();
                MessageBox.Show(result.message, Strings.sale_recorded, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            else
            {
                MessageBox.Show(result.message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void BtnEmail_Click(object sender, RoutedEventArgs e)
        {
            string email = txtEmail.Text.Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                MessageBox.Show(Strings.send_invoice_invalid_email, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtEmail.Focus();
                return;
            }

            try
            {
                pnlSending.Visibility = Visibility.Visible;
                _shop ??= await DatabaseService.GetShopInfoAsync();
                string finalMsg = GetFinalFormattedMessage();

                var result = await InvoiceDeliveryService.SendInvoiceEmailAsync(
                    email, _invoiceNo, _pdfPath, _customerName, _shop, _total, _paid, _remaining, finalMsg);

                pnlSending.Visibility = Visibility.Collapsed;

                if (result.success)
                {
                    await SaveCustomerContactIfNeededAsync();
                    MessageBox.Show(result.message, Strings.sale_recorded, MessageBoxButton.OK, MessageBoxImage.Information);
                    Close();
                }
                else
                {
                    MessageBox.Show(result.message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                pnlSending.Visibility = Visibility.Collapsed;
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task SaveCustomerContactIfNeededAsync()
        {
            if (_resolvedClientId <= 0 || chkSaveContact.IsChecked != true) return;
            await DatabaseService.SaveCustomerContactAsync(_resolvedClientId, txtPhone.Text.Trim(), txtEmail.Text.Trim());
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
