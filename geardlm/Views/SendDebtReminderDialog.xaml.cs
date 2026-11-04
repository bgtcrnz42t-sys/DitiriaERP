using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FirebirdSql.Data.FirebirdClient;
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
        private static readonly SolidColorBrush BrushCredit = new(Color.FromRgb(190, 18, 60));      // #BE123C Rose
        private static readonly SolidColorBrush BrushVersement = new(Color.FromRgb(4, 120, 87));    // #047857 Emerald
        private static readonly SolidColorBrush BrushShop = new(Color.FromRgb(180, 83, 9));         // #B45309 Amber
        private static readonly SolidColorBrush BrushMeta = new(Color.FromRgb(71, 85, 105));        // #475569 Slate
        private static readonly SolidColorBrush BrushDefault = new(Color.FromRgb(30, 41, 59));      // #1E293B Dark Slate

        private readonly int _clientId;
        private string _customerName;
        private decimal _debt;
        private decimal _totalCredit;
        private decimal _versement;
        private string? _pdfPath;
        private ShopInfo? _shop;

        public SendDebtReminderDialog(
            int clientId = 0,
            string customerName = "",
            string phone = "",
            decimal debt = 0,
            string? pdfPath = null,
            decimal totalCredit = 0,
            decimal versement = 0)
        {
            InitializeComponent();
            _clientId = clientId;
            _customerName = customerName;
            _debt = debt;
            _pdfPath = pdfPath;
            _totalCredit = totalCredit;
            _versement = versement;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
            {
                FlowDirection = dir;
            }

            txtCustomerNameDisplay.Text = !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            UpdateBadges();
            txtPhone.Text = phone ?? "";
        }

        private void UpdateBadges()
        {
            lblDebtBadge.Text = $"{_debt:N0} DA";
            if (lblCreditBadge != null)
                lblCreditBadge.Text = $"{Strings.supplier_col_credit}: {_totalCredit:N0} DA";
            if (lblVersementBadge != null)
                lblVersementBadge.Text = $"{Strings.supplier_col_versement}: {_versement:N0} DA";

            if (brdCreditBadge != null)
                brdCreditBadge.Visibility = _totalCredit > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (brdVersementBadge != null)
                brdVersementBadge.Visibility = _versement > 0 ? Visibility.Visible : Visibility.Collapsed;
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

                // Load contact and balance details from database if needed
                if (_clientId > 0)
                {
                    try
                    {
                        var dtC = await DatabaseService.QueryAsync(
                            "SELECT Nom_Client, Telephone, Email, Credit, Versement FROM Clients WHERE ID_Client = @id",
                            new[] { new FbParameter("@id", _clientId) });
                        if (dtC.Rows.Count > 0)
                        {
                            var r0 = dtC.Rows[0];
                            if (string.IsNullOrWhiteSpace(_customerName) && r0["Nom_Client"] != DBNull.Value)
                                _customerName = r0["Nom_Client"]?.ToString() ?? "";
                            if (string.IsNullOrWhiteSpace(txtPhone.Text) && r0["Telephone"] != DBNull.Value)
                                txtPhone.Text = r0["Telephone"]?.ToString() ?? "";
                            if (string.IsNullOrWhiteSpace(txtEmail.Text) && r0["Email"] != DBNull.Value)
                                txtEmail.Text = r0["Email"]?.ToString() ?? "";
                            if (_totalCredit <= 0 && r0["Credit"] != DBNull.Value)
                                _totalCredit = Convert.ToDecimal(r0["Credit"]);
                            if (_versement <= 0 && r0["Versement"] != DBNull.Value)
                                _versement = Convert.ToDecimal(r0["Versement"]);
                            if (_debt <= 0)
                                _debt = Math.Max(0m, _totalCredit - _versement);

                            txtCustomerNameDisplay.Text = !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
                            UpdateBadges();
                        }
                    }
                    catch { }
                }

                // Handle statement PDF
                if (!string.IsNullOrEmpty(_pdfPath) && File.Exists(_pdfPath))
                {
                    lblPdfFileName.Text = Path.GetFileName(_pdfPath);
                    try
                    {
                        var fi = new FileInfo(_pdfPath);
                        lblPdfFileSize.Text = $"PDF • {fi.Length / 1024} KB";
                    }
                    catch
                    {
                        lblPdfFileSize.Text = "PDF";
                    }
                }
                else if (_clientId > 0)
                {
                    lblPdfFileName.Text = string.Format(Strings.client_report_account_statement, _customerName);
                    lblPdfFileSize.Text = Strings.send_invoice_sending + "...";

                    _ = Task.Run(async () =>
                    {
                        var path = await InvoiceDeliveryService.GenerateCustomerStatementPdfAsync(_clientId, _customerName);
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        {
                            _pdfPath = path;
                            Dispatcher.Invoke(() =>
                            {
                                lblPdfFileName.Text = Path.GetFileName(_pdfPath);
                                try
                                {
                                    var fi = new FileInfo(_pdfPath);
                                    lblPdfFileSize.Text = $"PDF • {fi.Length / 1024} KB";
                                }
                                catch
                                {
                                    lblPdfFileSize.Text = "PDF";
                                }
                            });
                        }
                    });
                }

                // Pre-populate message with actual VALUES and distinct colored highlights
                string customTmpl = await DatabaseService.GetDebtReminderTemplateAsync();
                string template = !string.IsNullOrWhiteSpace(customTmpl)
                    ? customTmpl
                    : InvoiceDeliveryService.GetDefaultDebtReminderTemplate();

                string populatedMsg = InvoiceDeliveryService.FormatDebtReminderTemplate(
                    template, _customerName, _debt, _totalCredit, _versement, _shop);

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
            if (lower.Contains("credit") && !lower.Contains("apres")) return BrushCredit;
            if (lower.Contains("versement") || lower.Contains("paid") || lower.Contains("paye")) return BrushVersement;
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("reste") || lower.Contains("total")) return BrushDebt;
            if (lower.Contains("shop")) return BrushShop;
            if (lower.Contains("date") || lower.Contains("phone")) return BrushMeta;
            return BrushDefault;
        }

        private string GetValueForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client"))
                return !string.IsNullOrWhiteSpace(_customerName) ? _customerName : Strings.sale_retail_passenger;
            if (lower.Contains("credit") && !lower.Contains("apres"))
                return _totalCredit > 0 ? $"{_totalCredit:N0}" : "0";
            if (lower.Contains("versement") || lower.Contains("paid") || lower.Contains("paye"))
                return _versement > 0 ? $"{_versement:N0}" : "0";
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("reste") || lower.Contains("total"))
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

            if (_totalCredit > 0)
            {
                targets.Add(($"{_totalCredit:N0}", BrushCredit, true));
                targets.Add(($"{_totalCredit:N2}", BrushCredit, true));
            }

            if (_versement > 0)
            {
                targets.Add(($"{_versement:N0}", BrushVersement, true));
                targets.Add(($"{_versement:N2}", BrushVersement, true));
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
            targets.Add(("{credit}", BrushCredit, true));
            targets.Add(("{total_credit}", BrushCredit, true));
            targets.Add(("{versement}", BrushVersement, true));
            targets.Add(("{paid}", BrushVersement, true));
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

            if (_totalCredit > 0)
            {
                tmpl = tmpl.Replace($"{_totalCredit:N0}", "{credit}");
                tmpl = tmpl.Replace($"{_totalCredit:N2}", "{credit}");
            }

            if (_versement > 0)
            {
                tmpl = tmpl.Replace($"{_versement:N0}", "{versement}");
                tmpl = tmpl.Replace($"{_versement:N2}", "{versement}");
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
                    defaultTmpl, _customerName, _debt, _totalCredit, _versement, _shop);
                RenderColoredMessage(populatedMsg);
            }
            catch { }
        }

        private async void BtnCopyPdf_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_pdfPath) || !File.Exists(_pdfPath)) return;
            try
            {
                var files = new System.Collections.Specialized.StringCollection { _pdfPath };
                Clipboard.SetFileDropList(files);

                btnCopyPdf.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                btnCopyPdf.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                txtCopyPdfLabel.Text = Strings.send_invoice_file_copied;

                await Task.Delay(2000);

                btnCopyPdf.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                btnCopyPdf.Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                txtCopyPdfLabel.Text = Strings.send_invoice_copy_file;
            }
            catch { }
        }

        private void AttachedFile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1 && !string.IsNullOrEmpty(_pdfPath) && File.Exists(_pdfPath))
            {
                try
                {
                    var files = new System.Collections.Specialized.StringCollection { _pdfPath };
                    var data = new DataObject(DataFormats.FileDrop, files);
                    DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy);
                }
                catch { }
            }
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

        private async void BtnWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            string phone = txtPhone.Text.Trim();
            if (string.IsNullOrWhiteSpace(phone))
            {
                MessageBox.Show(Strings.send_invoice_invalid_phone, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                txtPhone.Focus();
                return;
            }

            string message = GetCurrentMessageText();

            // Ensure statement PDF is generated
            if (string.IsNullOrEmpty(_pdfPath) || !File.Exists(_pdfPath))
            {
                pnlSending.Visibility = Visibility.Visible;
                lblSendingStatus.Text = Strings.send_invoice_sending;
                try
                {
                    _pdfPath = await InvoiceDeliveryService.GenerateCustomerStatementPdfAsync(_clientId, _customerName);
                }
                finally
                {
                    pnlSending.Visibility = Visibility.Collapsed;
                }
            }

            var (success, resultMsg) = InvoiceDeliveryService.OpenWhatsAppWithFile(phone, _pdfPath, message);
            if (success)
            {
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

            // Ensure statement PDF is ready
            if (string.IsNullOrEmpty(_pdfPath) || !File.Exists(_pdfPath))
            {
                pnlSending.Visibility = Visibility.Visible;
                lblSendingStatus.Text = Strings.send_invoice_sending;
                try
                {
                    _pdfPath = await InvoiceDeliveryService.GenerateCustomerStatementPdfAsync(_clientId, _customerName);
                }
                finally
                {
                    pnlSending.Visibility = Visibility.Collapsed;
                }
            }

            if (string.IsNullOrEmpty(_pdfPath) || !File.Exists(_pdfPath))
            {
                MessageBox.Show("PDF statement not found.", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            pnlSending.Visibility = Visibility.Visible;
            lblSendingStatus.Text = Strings.send_invoice_sending;
            try
            {
                string message = GetCurrentMessageText();
                var (success, resultMsg) = await InvoiceDeliveryService.SendInvoiceEmailAsync(
                    email,
                    $"STMT-{_clientId}",
                    _pdfPath,
                    _customerName,
                    _shop,
                    total: _totalCredit,
                    paid: _versement,
                    remaining: _debt,
                    customMessage: message);

                if (success)
                {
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
