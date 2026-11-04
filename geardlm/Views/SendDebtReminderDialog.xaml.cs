using System;
using System.Collections.Generic;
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
    public partial class SendDebtReminderDialog : Window
    {
        // Distinct Colors for Variables & Values
        private static readonly SolidColorBrush BrushClient = new(Color.FromRgb(29, 78, 216));      // #1D4ED8 Blue
        private static readonly SolidColorBrush BrushDebt = new(Color.FromRgb(185, 28, 28));        // #B91C1C Red
        private static readonly SolidColorBrush BrushShop = new(Color.FromRgb(180, 83, 9));         // #B45309 Amber
        private static readonly SolidColorBrush BrushMeta = new(Color.FromRgb(71, 85, 105));        // #475569 Slate
        private static readonly SolidColorBrush BrushDefault = new(Color.FromRgb(30, 41, 59));      // #1E293B Dark Slate

        private readonly int _clientId;
        private string _customerName;
        private readonly decimal _debt;
        private ShopInfo? _shop;

        public SendDebtReminderDialog(
            int clientId = 0,
            string customerName = "",
            string phone = "",
            decimal debt = 0)
        {
            InitializeComponent();
            _clientId = clientId;
            _customerName = customerName;
            _debt = debt;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
            {
                FlowDirection = dir;
            }

            txtCustomerNameDisplay.Text = !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            lblDebtBadge.Text = $"{_debt:N0} DA";
            txtPhone.Text = phone ?? "";
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _shop = await DatabaseService.GetShopInfoAsync();

                // Detect WhatsApp Desktop vs Web
                bool isDesktop = InvoiceDeliveryService.IsWhatsAppDesktopInstalled();
                txtWhatsAppBtnLabel.Text = isDesktop
                    ? (Strings.send_invoice_whatsapp + " (Desktop)")
                    : (Strings.send_invoice_whatsapp + " (Web)");

                // Pre-populate message with actual VALUES and distinct colored highlights
                string customTmpl = await DatabaseService.GetDebtReminderTemplateAsync();
                string template = !string.IsNullOrWhiteSpace(customTmpl)
                    ? customTmpl
                    : InvoiceDeliveryService.GetDefaultDebtReminderTemplate();

                string populatedMsg = InvoiceDeliveryService.FormatDebtReminderTemplate(
                    template, _customerName, _debt, _shop);

                RenderColoredMessage(populatedMsg);

                if (string.IsNullOrWhiteSpace(txtPhone.Text))
                {
                    txtPhone.Focus();
                }
            }
            catch { }
        }

        private static SolidColorBrush GetBrushForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client")) return BrushClient;
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("total")) return BrushDebt;
            if (lower.Contains("shop")) return BrushShop;
            if (lower.Contains("date") || lower.Contains("phone")) return BrushMeta;
            return BrushDefault;
        }

        private string GetValueForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client"))
                return !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("total"))
                return _debt > 0 ? $"{_debt:N0}" : "0";
            if (lower.Contains("shop"))
                return !string.IsNullOrWhiteSpace(_shop?.ShopName) ? _shop.ShopName : "Nexus";
            if (lower.Contains("phone"))
                return _shop?.Phone ?? "";
            if (lower.Contains("date"))
                return DateTime.Now.ToString("dd/MM/yyyy");
            return tag;
        }

        private void RenderColoredMessage(string contentToParse)
        {
            contentToParse ??= "";

            var targets = new List<(string token, SolidColorBrush brush, bool bold)>();

            // 1. Highlight the actual values with their designated colors
            if (!string.IsNullOrWhiteSpace(_customerName) && _customerName != Strings.sale_retail_passenger)
                targets.Add((_customerName, BrushClient, true));

            if (_debt > 0)
            {
                targets.Add(($"{_debt:N0}", BrushDebt, true));
                targets.Add(($"{_debt:N2}", BrushDebt, true));
            }

            string shopName = _shop?.ShopName ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
                targets.Add((shopName, BrushShop, true));

            string shopPhone = _shop?.Phone ?? "";
            if (!string.IsNullOrWhiteSpace(shopPhone))
                targets.Add((shopPhone, BrushMeta, true));

            targets.Add((DateTime.Now.ToString("dd/MM/yyyy"), BrushMeta, true));

            // Also support raw tags in case user pastes them
            targets.Add(("{client}", BrushClient, true));
            targets.Add(("{client_name}", BrushClient, true));
            targets.Add(("{debt}", BrushDebt, true));
            targets.Add(("{remaining}", BrushDebt, true));
            targets.Add(("{shop}", BrushShop, true));
            targets.Add(("{shop_name}", BrushShop, true));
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
                    Margin = new Thickness(0, 0, 0, 3),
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

            if (_debt > 0)
            {
                tmpl = tmpl.Replace($"{_debt:N0}", "{debt}");
                tmpl = tmpl.Replace($"{_debt:N2}", "{debt}");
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
                await DatabaseService.SaveDebtReminderTemplateAsync(templateToSave);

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
                await DatabaseService.SaveDebtReminderTemplateAsync("");
                _shop ??= await DatabaseService.GetShopInfoAsync();
                string defaultTmpl = InvoiceDeliveryService.GetDefaultDebtReminderTemplate();
                string populatedMsg = InvoiceDeliveryService.FormatDebtReminderTemplate(
                    defaultTmpl, _customerName, _debt, _shop);
                RenderColoredMessage(populatedMsg);
            }
            catch { }
        }

        private async void BtnCopyMessage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = GetCurrentMessageText();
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

        private void BtnWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            string phone = txtPhone.Text.Trim();
            if (string.IsNullOrWhiteSpace(phone))
            {
                MessageBox.Show(Strings.send_invoice_invalid_phone, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPhone.Focus();
                return;
            }

            string message = GetCurrentMessageText();
            var (success, resultMsg) = InvoiceDeliveryService.SendWhatsAppTextMessage(phone, message);
            if (success)
            {
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(resultMsg, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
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
