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
    public partial class SendSupplierDocDialog : Window
    {
        public enum SupplierDocType
        {
            Statement,
            PurchaseInvoice,
            PurchaseOrder
        }

        private static readonly SolidColorBrush BrushSupplier = new(Color.FromRgb(29, 78, 216));   // #1D4ED8 Blue
        private static readonly SolidColorBrush BrushOrderNo = new(Color.FromRgb(109, 40, 217));    // #6D28D9 Purple
        private static readonly SolidColorBrush BrushTotal = new(Color.FromRgb(4, 120, 87));       // #047857 Emerald Green
        private static readonly SolidColorBrush BrushItemsCount = new(Color.FromRgb(14, 116, 144));// #0E7490 Cyan
        private static readonly SolidColorBrush BrushCredit = new(Color.FromRgb(190, 18, 60));     // #BE123C Rose
        private static readonly SolidColorBrush BrushVersement = new(Color.FromRgb(4, 120, 87));   // #047857 Emerald
        private static readonly SolidColorBrush BrushDebt = new(Color.FromRgb(185, 28, 28));       // #B91C1C Red
        private static readonly SolidColorBrush BrushShop = new(Color.FromRgb(180, 83, 9));        // #B45309 Amber
        private static readonly SolidColorBrush BrushMeta = new(Color.FromRgb(71, 85, 105));       // #475569 Slate
        private static readonly SolidColorBrush BrushDefault = new(Color.FromRgb(30, 41, 59));     // #1E293B

        private readonly int _supplierId;
        private string _supplierName;
        private decimal _totalCredit;
        private decimal _versement;
        private decimal _debt;
        private string? _pdfPath;
        private readonly string _docNo;
        private readonly SupplierDocType _docType;
        private readonly int _itemsCount;
        private readonly int _orderId;
        private readonly bool _hidePrices;
        private ShopInfo? _shop;

        public SendSupplierDocDialog(
            int supplierId = 0,
            string supplierName = "",
            string phone = "",
            string email = "",
            decimal totalCredit = 0,
            decimal versement = 0,
            decimal debt = 0,
            string? pdfPath = null,
            string docNo = "",
            SupplierDocType docType = SupplierDocType.Statement,
            int itemsCount = 0,
            int orderId = 0,
            bool hidePrices = false)
        {
            InitializeComponent();
            _supplierId = supplierId;
            _supplierName = supplierName;
            _totalCredit = hidePrices ? 0 : totalCredit;
            _versement = versement;
            _debt = hidePrices ? 0 : debt;
            _pdfPath = pdfPath;
            _docNo = docNo;
            _docType = docType;
            _itemsCount = itemsCount;
            _orderId = orderId;
            _hidePrices = hidePrices;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            txtSupplierNameDisplay.Text = !string.IsNullOrWhiteSpace(_supplierName) ? _supplierName : Strings.supplier_title;
            txtPhone.Text = phone ?? "";
            txtEmail.Text = email ?? "";

            UpdateHeaderAndBadges();
        }

        private void UpdateHeaderAndBadges()
        {
            switch (_docType)
            {
                case SupplierDocType.PurchaseOrder:
                    txtTitleDisplay.Text = Strings.send_supplier_order_title;
                    lblCreditBadge.Text = $"{Strings.supplier_order_btn}: #{_docNo}";
                    lblVersementBadge.Text = $"{Strings.rpt_date}: {DateTime.Now:dd/MM/yyyy}";
                    lblDebtBadge.Text = _hidePrices
                        ? Strings.supplier_order_qty_only_badge
                        : $"{Strings.supplier_order_total_estimated}: {_totalCredit:N0} DA";
                    brdCreditBadge.Visibility = Visibility.Visible;
                    brdVersementBadge.Visibility = Visibility.Visible;
                    brdDebtBadge.Visibility = (_hidePrices || _totalCredit > 0) ? Visibility.Visible : Visibility.Collapsed;
                    break;

                case SupplierDocType.PurchaseInvoice:
                    txtTitleDisplay.Text = Strings.send_supplier_purchase_title;
                    lblCreditBadge.Text = $"{Strings.rpt_ticket_facture}: #{_docNo}";
                    lblVersementBadge.Text = $"{Strings.supplier_col_versement}: {_versement:N0} DA";
                    lblDebtBadge.Text = $"{Strings.supplier_col_reste}: {_debt:N0} DA";
                    brdCreditBadge.Visibility = Visibility.Visible;
                    brdVersementBadge.Visibility = _versement > 0 ? Visibility.Visible : Visibility.Collapsed;
                    brdDebtBadge.Visibility = _debt > 0 ? Visibility.Visible : Visibility.Collapsed;
                    break;

                default: // Statement
                    txtTitleDisplay.Text = Strings.send_supplier_statement_title;
                    lblCreditBadge.Text = $"{Strings.supplier_col_credit}: {_totalCredit:N0} DA";
                    lblVersementBadge.Text = $"{Strings.supplier_col_versement}: {_versement:N0} DA";
                    lblDebtBadge.Text = $"{Strings.supplier_doc_balance_owed}: {_debt:N0} DA";
                    brdCreditBadge.Visibility = _totalCredit > 0 ? Visibility.Visible : Visibility.Collapsed;
                    brdVersementBadge.Visibility = _versement > 0 ? Visibility.Visible : Visibility.Collapsed;
                    brdDebtBadge.Visibility = Visibility.Visible;
                    break;
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _shop = await DatabaseService.GetShopInfoAsync();

                // Setup dynamic chips based on document type
                SetupVariableChips();

                // Detect WhatsApp Desktop vs Web
                bool isDesktop = InvoiceDeliveryService.IsWhatsAppDesktopInstalled();
                txtWhatsAppBtnLabel.Text = isDesktop
                    ? (Strings.send_invoice_whatsapp + " (Desktop)")
                    : (Strings.send_invoice_whatsapp + " (Web)");

                // Load contact details from database if needed
                if (_supplierId > 0 && (string.IsNullOrWhiteSpace(txtPhone.Text) || string.IsNullOrWhiteSpace(txtEmail.Text)))
                {
                    var contact = await DatabaseService.GetSupplierContactInfoAsync(_supplierId, _supplierName);
                    if (contact != null)
                    {
                        if (string.IsNullOrWhiteSpace(txtPhone.Text) && !string.IsNullOrWhiteSpace(contact.Phone))
                            txtPhone.Text = contact.Phone;
                        if (string.IsNullOrWhiteSpace(txtEmail.Text) && !string.IsNullOrWhiteSpace(contact.Email))
                            txtEmail.Text = contact.Email;
                        if (string.IsNullOrWhiteSpace(_supplierName) && !string.IsNullOrWhiteSpace(contact.SupplierName))
                        {
                            _supplierName = contact.SupplierName;
                            txtSupplierNameDisplay.Text = _supplierName;
                        }
                    }
                }

                // Load message template
                string template = "";
                if (_docType == SupplierDocType.PurchaseOrder)
                {
                    template = await DatabaseService.GetSupplierOrderTemplateAsync();
                    if (string.IsNullOrWhiteSpace(template))
                        template = InvoiceDeliveryService.GetDefaultSupplierOrderTemplate();
                }
                else
                {
                    template = await DatabaseService.GetSupplierStatementTemplateAsync();
                    if (string.IsNullOrWhiteSpace(template))
                        template = InvoiceDeliveryService.GetDefaultSupplierStatementTemplate();
                }

                PopulateMessage(template);
            }
            catch { }
        }

        private void SetupVariableChips()
        {
            if (pnlVariableChips == null) return;
            pnlVariableChips.Children.Clear();

            void AddChip(string content, string tag, string bgHex, string fgHex, string borderHex, string toolTip = "")
            {
                var bc = new BrushConverter();
                var btn = new Button
                {
                    Content = content,
                    Tag = tag,
                    Style = (Style)FindResource("TagChipButton"),
                    Background = (SolidColorBrush)bc.ConvertFromString(bgHex)!,
                    Foreground = (SolidColorBrush)bc.ConvertFromString(fgHex)!,
                    BorderBrush = (SolidColorBrush)bc.ConvertFromString(borderHex)!,
                    ToolTip = toolTip,
                    Margin = new Thickness(0, 0, 6, 4)
                };
                btn.Click += BtnInsertTag_Click;
                pnlVariableChips.Children.Add(btn);
            }

            if (_docType == SupplierDocType.PurchaseOrder)
            {
                AddChip("+ {fournisseur}", "{fournisseur}", "#EFF6FF", "#1D4ED8", "#BFDBFE", Strings.supplier_title);
                AddChip("+ {order_no}", "{order_no}", "#F5F3FF", "#6D28D9", "#DDD6FE", Strings.supplier_order_title);
                AddChip("+ {total}", "{total}", "#ECFDF5", "#047857", "#A7F3D0", Strings.supplier_order_total_estimated);
                AddChip("+ {items_count}", "{items_count}", "#F0FDFA", "#0F766E", "#99F6E4", Strings.supplier_order_items_list);
                AddChip("+ {shop}", "{shop}", "#FEF3C7", "#B45309", "#FDE68A", Strings.settings_shop_info);
                AddChip("+ {date}", "{date}", "#F1F5F9", "#475569", "#E2E8F0", Strings.rpt_date);
                AddChip("+ {phone}", "{phone}", "#F1F5F9", "#475569", "#E2E8F0", Strings.contact_phone);
            }
            else if (_docType == SupplierDocType.PurchaseInvoice)
            {
                AddChip("+ {fournisseur}", "{fournisseur}", "#EFF6FF", "#1D4ED8", "#BFDBFE", Strings.supplier_title);
                AddChip("+ {invoice}", "{invoice}", "#F5F3FF", "#6D28D9", "#DDD6FE", Strings.rpt_ticket_facture);
                AddChip("+ {total}", "{total}", "#FFF1F2", "#BE123C", "#FECDD3", Strings.purchase_col_amount);
                AddChip("+ {versement}", "{versement}", "#ECFDF5", "#047857", "#A7F3D0", Strings.supplier_col_versement);
                AddChip("+ {reste}", "{reste}", "#FEF2F2", "#B91C1C", "#FECACA", Strings.supplier_col_reste);
                AddChip("+ {shop}", "{shop}", "#FEF3C7", "#B45309", "#FDE68A", Strings.settings_shop_info);
                AddChip("+ {date}", "{date}", "#F1F5F9", "#475569", "#E2E8F0", Strings.rpt_date);
            }
            else // Statement
            {
                AddChip("+ {fournisseur}", "{fournisseur}", "#EFF6FF", "#1D4ED8", "#BFDBFE", Strings.supplier_title);
                AddChip("+ {credit}", "{credit}", "#FFF1F2", "#BE123C", "#FECDD3", Strings.supplier_col_credit);
                AddChip("+ {versement}", "{versement}", "#ECFDF5", "#047857", "#A7F3D0", Strings.supplier_col_versement);
                AddChip("+ {reste}", "{reste}", "#FEF2F2", "#B91C1C", "#FECACA", Strings.supplier_doc_balance_owed);
                AddChip("+ {shop}", "{shop}", "#FEF3C7", "#B45309", "#FDE68A", Strings.settings_shop_info);
                AddChip("+ {date}", "{date}", "#F1F5F9", "#475569", "#E2E8F0", Strings.rpt_date);
                AddChip("+ {phone}", "{phone}", "#F1F5F9", "#475569", "#E2E8F0", Strings.contact_phone);
            }
        }

        private void PopulateMessage(string template)
        {
            string message = "";
            if (_docType == SupplierDocType.PurchaseOrder)
            {
                message = InvoiceDeliveryService.FormatSupplierOrderTemplate(
                    template, _supplierName, _docNo, _itemsCount, _totalCredit, _shop);
            }
            else
            {
                message = InvoiceDeliveryService.FormatSupplierStatementTemplate(
                    template, _supplierName, _totalCredit, _versement, _debt, _shop);
            }

            RenderColoredMessage(message);
        }

        private string GetValueForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("fournisseur") || lower.Contains("supplier") || lower.Contains("client"))
            {
                return !string.IsNullOrWhiteSpace(_supplierName) ? _supplierName : Strings.supplier_title;
            }
            if (lower.Contains("order") || lower.Contains("invoice") || lower.Contains("doc"))
            {
                return !string.IsNullOrWhiteSpace(_docNo) ? _docNo : "BC-0001";
            }
            if (lower.Contains("items_count") || lower.Contains("count") || lower.Contains("articles"))
            {
                return _itemsCount > 0 ? _itemsCount.ToString() : "1";
            }
            if (lower.Contains("total") || lower.Contains("montant"))
            {
                return _totalCredit > 0 ? $"{_totalCredit:N2}" : "0.00";
            }
            if (lower.Contains("credit"))
            {
                return _totalCredit > 0 ? $"{_totalCredit:N2}" : "0.00";
            }
            if (lower.Contains("versement") || lower.Contains("paid") || lower.Contains("paye"))
            {
                return _versement > 0 ? $"{_versement:N2}" : "0.00";
            }
            if (lower.Contains("reste") || lower.Contains("debt") || lower.Contains("solde") || lower.Contains("remaining"))
            {
                return _debt > 0 ? $"{_debt:N2}" : "0.00";
            }
            if (lower.Contains("shop") || lower.Contains("magasin"))
            {
                return !string.IsNullOrWhiteSpace(_shop?.ShopName) ? _shop.ShopName : "Ditiria";
            }
            if (lower.Contains("phone") || lower.Contains("tel"))
            {
                return _shop?.Phone ?? "";
            }
            if (lower.Contains("date"))
            {
                return DateTime.Now.ToString("dd/MM/yyyy");
            }
            return tag;
        }

        private static SolidColorBrush GetBrushForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("fournisseur") || lower.Contains("supplier") || lower.Contains("client"))
                return BrushSupplier;
            if (lower.Contains("order") || lower.Contains("invoice") || lower.Contains("doc"))
                return BrushOrderNo;
            if (lower.Contains("items_count") || lower.Contains("count") || lower.Contains("articles"))
                return BrushItemsCount;
            if (lower.Contains("total") || lower.Contains("montant"))
                return BrushTotal;
            if (lower.Contains("credit"))
                return BrushCredit;
            if (lower.Contains("versement") || lower.Contains("paid"))
                return BrushVersement;
            if (lower.Contains("reste") || lower.Contains("debt") || lower.Contains("solde"))
                return BrushDebt;
            if (lower.Contains("shop"))
                return BrushShop;
            if (lower.Contains("date") || lower.Contains("phone"))
                return BrushMeta;
            return BrushDefault;
        }

        private void RenderColoredMessage(string contentToParse)
        {
            if (rtbMessage == null) return;
            contentToParse ??= "";

            var targets = new List<(string token, SolidColorBrush brush, bool bold)>();

            // 1. Highlight the actual values with their designated colors
            if (!string.IsNullOrWhiteSpace(_supplierName) && _supplierName != Strings.supplier_title)
                targets.Add((_supplierName, BrushSupplier, true));

            if (!string.IsNullOrWhiteSpace(_docNo))
            {
                targets.Add(("#" + _docNo, BrushOrderNo, true));
                targets.Add((_docNo, BrushOrderNo, true));
            }

            if (_itemsCount > 0)
            {
                targets.Add((_itemsCount.ToString(), BrushItemsCount, true));
            }

            if (_totalCredit > 0)
            {
                targets.Add(($"{_totalCredit:N2}", BrushTotal, true));
                targets.Add(($"{_totalCredit:N0}", BrushTotal, true));
                targets.Add(($"{_totalCredit:0.00}", BrushTotal, true));
            }

            if (_versement > 0)
            {
                targets.Add(($"{_versement:N2}", BrushVersement, true));
                targets.Add(($"{_versement:N0}", BrushVersement, true));
            }

            if (_debt > 0)
            {
                targets.Add(($"{_debt:N2}", BrushDebt, true));
                targets.Add(($"{_debt:N0}", BrushDebt, true));
            }

            string shopName = _shop?.ShopName ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
                targets.Add((shopName, BrushShop, true));

            string shopPhone = _shop?.Phone ?? "";
            if (!string.IsNullOrWhiteSpace(shopPhone))
                targets.Add((shopPhone, BrushMeta, true));

            targets.Add((DateTime.Now.ToString("dd/MM/yyyy"), BrushMeta, true));

            // Also support raw tags in case user pastes them
            targets.Add(("{fournisseur}", BrushSupplier, true));
            targets.Add(("{supplier}", BrushSupplier, true));
            targets.Add(("{order_no}", BrushOrderNo, true));
            targets.Add(("{order}", BrushOrderNo, true));
            targets.Add(("{invoice}", BrushOrderNo, true));
            targets.Add(("{items_count}", BrushItemsCount, true));
            targets.Add(("{total}", BrushTotal, true));
            targets.Add(("{credit}", BrushCredit, true));
            targets.Add(("{versement}", BrushVersement, true));
            targets.Add(("{paid}", BrushVersement, true));
            targets.Add(("{reste}", BrushDebt, true));
            targets.Add(("{debt}", BrushDebt, true));
            targets.Add(("{shop}", BrushShop, true));
            targets.Add(("{phone}", BrushMeta, true));
            targets.Add(("{date}", BrushMeta, true));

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
                    LineHeight = 17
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
                    var bestTarget = (token: "", brush: BrushDefault, bold: false);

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
                            Foreground = BrushDefault
                        });
                        break;
                    }

                    if (bestIdx > pos)
                    {
                        p.Inlines.Add(new Run(line.Substring(pos, bestIdx - pos))
                        {
                            Foreground = BrushDefault
                        });
                    }

                    p.Inlines.Add(new Run(line.Substring(bestIdx, bestTarget.token.Length))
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
                if (rtbMessage == null) return "";
                var range = new TextRange(rtbMessage.Document.ContentStart, rtbMessage.Document.ContentEnd);
                return range.Text.TrimEnd('\r', '\n');
            }
            catch { return ""; }
        }

        private string GetFinalFormattedMessage()
        {
            string raw = GetCurrentMessageText();
            if (_docType == SupplierDocType.PurchaseOrder)
            {
                return InvoiceDeliveryService.FormatSupplierOrderTemplate(
                    raw, _supplierName, _docNo, _itemsCount, _totalCredit, _shop);
            }
            else
            {
                return InvoiceDeliveryService.FormatSupplierStatementTemplate(
                    raw, _supplierName, _totalCredit, _versement, _debt, _shop);
            }
        }

        private string ConvertValuesToTemplate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";

            string tmpl = text;
            if (!string.IsNullOrWhiteSpace(_supplierName) && _supplierName != Strings.supplier_title)
            {
                tmpl = tmpl.Replace(_supplierName, "{fournisseur}");
            }

            if (!string.IsNullOrWhiteSpace(_docNo))
            {
                tmpl = tmpl.Replace("#" + _docNo, "#{order_no}");
                tmpl = tmpl.Replace(_docNo, "{order_no}");
            }

            if (_totalCredit > 0)
            {
                tmpl = tmpl.Replace($"{_totalCredit:N2}", "{total}");
                tmpl = tmpl.Replace($"{_totalCredit:N0}", "{total}");
                tmpl = tmpl.Replace($"{_totalCredit:0.00}", "{total}");
            }

            if (_versement > 0)
            {
                tmpl = tmpl.Replace($"{_versement:N2}", "{versement}");
                tmpl = tmpl.Replace($"{_versement:N0}", "{versement}");
            }

            if (_debt > 0)
            {
                tmpl = tmpl.Replace($"{_debt:N2}", "{reste}");
                tmpl = tmpl.Replace($"{_debt:N0}", "{reste}");
            }

            string shopName = _shop?.ShopName ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
            {
                tmpl = tmpl.Replace(shopName, "{shop}");
            }

            string shopPhone = _shop?.Phone ?? "";
            if (!string.IsNullOrWhiteSpace(shopPhone))
            {
                tmpl = tmpl.Replace(shopPhone, "{phone}");
            }

            return tmpl;
        }

        private void BtnInsertTag_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button btn && btn.Tag is string tag && rtbMessage != null)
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
            string current = GetCurrentMessageText();
            if (string.IsNullOrWhiteSpace(current)) return;

            string templateToSave = ConvertValuesToTemplate(current);

            try
            {
                if (_docType == SupplierDocType.PurchaseOrder)
                    await DatabaseService.SaveSupplierOrderTemplateAsync(templateToSave);
                else
                    await DatabaseService.SaveSupplierStatementTemplateAsync(templateToSave);

                lblSaveTemplate.Text = Strings.send_invoice_template_saved;
                await Task.Delay(2000);
                lblSaveTemplate.Text = Strings.send_invoice_save_template;
            }
            catch { }
        }

        private void BtnResetTemplate_Click(object sender, RoutedEventArgs e)
        {
            string defaultTmpl = _docType == SupplierDocType.PurchaseOrder
                ? InvoiceDeliveryService.GetDefaultSupplierOrderTemplate()
                : InvoiceDeliveryService.GetDefaultSupplierStatementTemplate();

            PopulateMessage(defaultTmpl);
        }

        private async void BtnCopyMessage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = GetFinalFormattedMessage();
                if (!string.IsNullOrEmpty(text))
                {
                    Clipboard.SetText(text);
                    txtCopyMsgLabel.Text = Strings.send_invoice_msg_copied;
                    await Task.Delay(2000);
                    txtCopyMsgLabel.Text = Strings.send_invoice_copy_msg;
                }
            }
            catch { }
        }

        private async void BtnCopyFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await EnsurePdfReadyAsync();
                if (!string.IsNullOrEmpty(_pdfPath) && File.Exists(_pdfPath))
                {
                    var files = new System.Collections.Specialized.StringCollection { _pdfPath };
                    Clipboard.SetFileDropList(files);
                    txtCopyFileLabel.Text = Strings.send_invoice_file_copied;
                    await Task.Delay(2000);
                    txtCopyFileLabel.Text = Strings.send_invoice_copy_file;
                }
            }
            catch { }
        }

        private async Task EnsurePdfReadyAsync()
        {
            if (!string.IsNullOrEmpty(_pdfPath) && File.Exists(_pdfPath)) return;

            pnlSending.Visibility = Visibility.Visible;
            lblSendingStatus.Text = Strings.send_invoice_sending;
            try
            {
                if (_docType == SupplierDocType.Statement && _supplierId > 0)
                {
                    _pdfPath = await InvoiceDeliveryService.GenerateSupplierStatementPdfAsync(_supplierId, _supplierName);
                }
            }
            finally
            {
                pnlSending.Visibility = Visibility.Collapsed;
            }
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

            // Save contact update
            if (_supplierId > 0)
                _ = DatabaseService.SaveSupplierContactAsync(_supplierId, phone, txtEmail.Text.Trim());

            string message = GetFinalFormattedMessage();
            await EnsurePdfReadyAsync();

            var (success, resultMsg) = InvoiceDeliveryService.OpenWhatsAppWithFile(phone, _pdfPath, message);
            if (success)
            {
                if (_orderId > 0 && _docType == SupplierDocType.PurchaseOrder)
                    await SupplierOrderService.UpdateOrderStatusAsync(_orderId, "Sent");

                MessageBox.Show(resultMsg, Strings.sale_recorded, MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(resultMsg, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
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

            // Save contact update
            if (_supplierId > 0)
                _ = DatabaseService.SaveSupplierContactAsync(_supplierId, txtPhone.Text.Trim(), email);

            await EnsurePdfReadyAsync();
            if (string.IsNullOrEmpty(_pdfPath) || !File.Exists(_pdfPath))
            {
                MessageBox.Show("PDF statement not found.", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            pnlSending.Visibility = Visibility.Visible;
            lblSendingStatus.Text = Strings.send_invoice_sending;
            try
            {
                string message = GetFinalFormattedMessage();
                string docTitle = _docType switch
                {
                    SupplierDocType.PurchaseOrder => $"BC-{_docNo}",
                    SupplierDocType.PurchaseInvoice => $"FA-{_docNo}",
                    _ => $"STMT-{_supplierId}"
                };

                var (success, resultMsg) = await InvoiceDeliveryService.SendInvoiceEmailAsync(
                    email,
                    docTitle,
                    _pdfPath,
                    _supplierName,
                    _shop,
                    total: _totalCredit,
                    paid: _versement,
                    remaining: _debt,
                    customMessage: message);

                if (success)
                {
                    if (_orderId > 0 && _docType == SupplierDocType.PurchaseOrder)
                        await SupplierOrderService.UpdateOrderStatusAsync(_orderId, "Sent");

                    MessageBox.Show(resultMsg, Strings.sale_recorded, MessageBoxButton.OK, MessageBoxImage.Information);
                    DialogResult = true;
                    Close();
                }
                else
                {
                    MessageBox.Show(resultMsg, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlSending.Visibility = Visibility.Collapsed;
            }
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
