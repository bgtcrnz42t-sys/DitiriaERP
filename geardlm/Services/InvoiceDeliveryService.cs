using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.Win32;
using QuestPDF.Fluent;
using Nexus.Reports;
using Nexus.Resources;

namespace Nexus.Services
{
    public static class InvoiceDeliveryService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_CONTROL = 0x11;
        private const byte VK_V = 0x56;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        public static void SimulateCtrlV()
        {
            try
            {
                keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
                keybd_event(VK_V, 0, 0, UIntPtr.Zero);
                System.Threading.Thread.Sleep(50);
                keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }

        public static bool IsWhatsAppDesktopInstalled()
        {
            try
            {
                using var k1 = Registry.CurrentUser.OpenSubKey(@"Software\Classes\whatsapp");
                if (k1 != null) return true;

                using var k2 = Registry.ClassesRoot.OpenSubKey("whatsapp");
                if (k2 != null) return true;
            }
            catch { }
            return false;
        }

        public static string GetDefaultTemplate(decimal ancienCredit = 0)
        {
            string lblTotal = Strings.rpt_summary_total_general?.TrimEnd(' ', ':') ?? Strings.sale_total;
            string lblAncien = Strings.rpt_invoice_ancien_credit?.TrimEnd(' ', ':') ?? "الدين السابق";
            string lblPaid = Strings.sale_paid?.TrimEnd(' ', ':') ?? Strings.rpt_invoice_payments?.TrimEnd(' ', ':') ?? "المدفوع";
            string lblRemaining = Strings.rpt_invoice_remaining?.TrimEnd(' ', ':') ?? Strings.sale_remaining;
            string lblCurrentDebt = Strings.rpt_invoice_current_credit?.TrimEnd(' ', ':') ?? "الدين الحالي";

            return $"{Strings.send_invoice_email_greeting} {{client}} 🌸\n" +
                   $"{Strings.send_invoice_email_thanks} {{shop}}.\n\n" +
                   $"📄 {Strings.rpt_ticket_facture}: #{{invoice}}\n" +
                   $"• {lblTotal}: {{total}} DA\n" +
                   $"• {lblAncien}: {{ancien_credit}} DA\n" +
                   $"• {lblPaid}: {{paid}} DA\n" +
                   $"• {lblRemaining}: {{remaining}} DA\n" +
                   $"• {lblCurrentDebt}: {{credit_apres}} DA";
        }

        public static string GetDefaultDebtReminderTemplate()
        {
            return Strings.client_whatsapp_reminder_template;
        }

        public static string FormatDebtReminderTemplate(
            string? template,
            string customerName,
            decimal debt,
            ShopInfo? shop = null)
        {
            return FormatDebtReminderTemplate(template, customerName, debt, 0m, 0m, shop);
        }

        public static string FormatDebtReminderTemplate(
            string? template,
            string customerName,
            decimal debt,
            decimal totalCredit,
            decimal versement,
            ShopInfo? shop = null)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                template = GetDefaultDebtReminderTemplate();
            }

            shop ??= new ShopInfo();
            string shopName = !string.IsNullOrWhiteSpace(shop.ShopName) ? shop.ShopName : "Nexus";
            string client = !string.IsNullOrWhiteSpace(customerName) ? customerName : Strings.sale_retail_passenger;

            string strDebt = debt > 0 ? $"{debt:N0}" : "0";
            string strCredit = totalCredit > 0 ? $"{totalCredit:N0}" : "0";
            string strVersement = versement > 0 ? $"{versement:N0}" : "0";

            return template
                .Replace("{client}", client)
                .Replace("{client_name}", client)
                .Replace("{debt}", strDebt)
                .Replace("{remaining}", strDebt)
                .Replace("{reste}", strDebt)
                .Replace("{credit}", strCredit)
                .Replace("{total_credit}", strCredit)
                .Replace("{versement}", strVersement)
                .Replace("{paid}", strVersement)
                .Replace("{paye}", strVersement)
                .Replace("{total}", strCredit != "0" ? strCredit : strDebt)
                .Replace("{shop}", shopName)
                .Replace("{shop_name}", shopName)
                .Replace("{phone}", shop.Phone ?? "")
                .Replace("{date}", DateTime.Now.ToString("dd/MM/yyyy"));
        }

        public static string GetDefaultSupplierOrderTemplate()
        {
            return Strings.supplier_order_whatsapp_template;
        }

        public static string FormatSupplierOrderTemplate(
            string? template,
            string supplierName,
            string orderNo,
            int itemsCount,
            decimal total,
            ShopInfo? shop = null)
        {
            if (string.IsNullOrWhiteSpace(template))
                template = GetDefaultSupplierOrderTemplate();

            shop ??= new ShopInfo();
            string shopName = !string.IsNullOrWhiteSpace(shop.ShopName) ? shop.ShopName : "Nexus";
            string supp = !string.IsNullOrWhiteSpace(supplierName) ? supplierName : Strings.supplier_title;

            string strTotal = total > 0 ? $"{total:N2}" : "0.00";
            string strTotalN0 = total > 0 ? $"{total:N0}" : "0";

            return template
                .Replace("{fournisseur}", supp)
                .Replace("{supplier}", supp)
                .Replace("{client}", supp)
                .Replace("{order_no}", orderNo)
                .Replace("{order}", orderNo)
                .Replace("{invoice}", orderNo)
                .Replace("{items_count}", itemsCount.ToString())
                .Replace("{total}", strTotal)
                .Replace("{total_n0}", strTotalN0)
                .Replace("{montant}", strTotal)
                .Replace("{credit}", strTotal)
                .Replace("{total_order}", strTotal)
                .Replace("{shop}", shopName)
                .Replace("{shop_name}", shopName)
                .Replace("{phone}", shop.Phone ?? "")
                .Replace("{date}", DateTime.Now.ToString("dd/MM/yyyy"));
        }

        public static string GetDefaultSupplierStatementTemplate()
        {
            return Strings.supplier_statement_whatsapp_template;
        }

        public static string FormatSupplierStatementTemplate(
            string? template,
            string supplierName,
            decimal totalCredit,
            decimal versement,
            decimal debt,
            ShopInfo? shop = null)
        {
            if (string.IsNullOrWhiteSpace(template))
                template = GetDefaultSupplierStatementTemplate();

            shop ??= new ShopInfo();
            string shopName = !string.IsNullOrWhiteSpace(shop.ShopName) ? shop.ShopName : "Nexus";
            string supp = !string.IsNullOrWhiteSpace(supplierName) ? supplierName : Strings.supplier_title;

            string strDebt = debt > 0 ? $"{debt:N0}" : "0";
            string strCredit = totalCredit > 0 ? $"{totalCredit:N0}" : "0";
            string strVersement = versement > 0 ? $"{versement:N0}" : "0";

            return template
                .Replace("{fournisseur}", supp)
                .Replace("{supplier}", supp)
                .Replace("{client}", supp)
                .Replace("{credit}", strCredit)
                .Replace("{total_credit}", strCredit)
                .Replace("{total}", strCredit)
                .Replace("{versement}", strVersement)
                .Replace("{paid}", strVersement)
                .Replace("{paye}", strVersement)
                .Replace("{debt}", strDebt)
                .Replace("{reste}", strDebt)
                .Replace("{remaining}", strDebt)
                .Replace("{solde}", strDebt)
                .Replace("{shop}", shopName)
                .Replace("{shop_name}", shopName)
                .Replace("{phone}", shop.Phone ?? "")
                .Replace("{date}", DateTime.Now.ToString("dd/MM/yyyy"));
        }

        public static string FormatMessageTemplate(
            string? template,
            string invoiceNo,
            string customerName,
            ShopInfo? shop = null,
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            decimal ancienCredit = 0,
            decimal creditApres = 0)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                template = GetDefaultTemplate(ancienCredit);
            }

            if (paid <= 0 && remaining <= 0 && total > 0)
            {
                paid = total;
                remaining = 0m;
            }

            if (creditApres <= 0 && (ancienCredit > 0 || remaining > 0))
            {
                creditApres = ancienCredit + remaining;
            }

            shop ??= new ShopInfo();
            string shopName = !string.IsNullOrWhiteSpace(shop.ShopName) ? shop.ShopName : "Nexus";
            string client = !string.IsNullOrWhiteSpace(customerName) ? customerName : Strings.sale_retail_passenger;

            string strTotal = total > 0 ? $"{total:N2}" : "0.00";
            string strPaid = paid > 0 ? $"{paid:N2}" : "0.00";
            string strRemaining = remaining > 0 ? $"{remaining:N2}" : "0.00";
            string strAncien = ancienCredit > 0 ? $"{ancienCredit:N2}" : "0.00";
            string strApres = creditApres > 0 ? $"{creditApres:N2}" : (remaining > 0 ? $"{remaining:N2}" : "0.00");

            return template
                .Replace("{client}", client)
                .Replace("{client_name}", client)
                .Replace("{invoice}", invoiceNo)
                .Replace("{invoice_no}", invoiceNo)
                .Replace("{total}", strTotal)
                .Replace("{montant}", strTotal)
                .Replace("{ancien_credit}", strAncien)
                .Replace("{ancien_solde}", strAncien)
                .Replace("{old_debt}", strAncien)
                .Replace("{credit_apres}", strApres)
                .Replace("{nouveau_solde}", strApres)
                .Replace("{solde_total}", strApres)
                .Replace("{current_debt}", strApres)
                .Replace("{paid}", strPaid)
                .Replace("{versement}", strPaid)
                .Replace("{paye}", strPaid)
                .Replace("{remaining}", strRemaining)
                .Replace("{reste}", strRemaining)
                .Replace("{debt}", strApres)
                .Replace("{shop}", shopName)
                .Replace("{shop_name}", shopName)
                .Replace("{phone}", shop.Phone ?? "")
                .Replace("{date}", DateTime.Now.ToString("dd/MM/yyyy"));
        }

        public static async Task<string> BuildInvoiceMessageAsync(
            string invoiceNo,
            string customerName,
            ShopInfo? shop = null,
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            decimal ancienCredit = 0,
            decimal creditApres = 0)
        {
            string customTmpl = await DatabaseService.GetInvoiceMessageTemplateAsync();
            return FormatMessageTemplate(customTmpl, invoiceNo, customerName, shop, total, paid, remaining, ancienCredit, creditApres);
        }

        public static string BuildInvoiceMessage(
            string invoiceNo,
            string customerName,
            ShopInfo? shop = null,
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            decimal ancienCredit = 0,
            decimal creditApres = 0)
        {
            return FormatMessageTemplate(null, invoiceNo, customerName, shop, total, paid, remaining, ancienCredit, creditApres);
        }

        public static async Task<(bool success, string message)> TestGmailConnectionAsync(string gmailUser, string appPassword, string senderName)
        {
            if (string.IsNullOrWhiteSpace(gmailUser) || string.IsNullOrWhiteSpace(appPassword))
            {
                return (false, Strings.settings_gmail_missing_creds);
            }

            string cleanEmail = gmailUser.Trim();
            string cleanPassword = appPassword.Replace(" ", "").Trim();

            try
            {
                using var client = new SmtpClient("smtp.gmail.com", 587)
                {
                    EnableSsl = true,
                    DeliveryMethod = SmtpDeliveryMethod.Network,
                    UseDefaultCredentials = false,
                    Credentials = new NetworkCredential(cleanEmail, cleanPassword),
                    Timeout = 15000
                };

                using var mail = new MailMessage
                {
                    From = new MailAddress(cleanEmail, string.IsNullOrWhiteSpace(senderName) ? "Nexus" : senderName),
                    Subject = "Nexus POS - Test Email / بريد تجريبي",
                    Body = "تم التحقق من ربط بريد Google Gmail بنجاح في برنامج Nexus!\nGoogle Gmail connection verified successfully!",
                    IsBodyHtml = false
                };

                mail.To.Add(cleanEmail);

                await client.SendMailAsync(mail);
                return (true, string.Format(Strings.settings_gmail_test_success, cleanEmail));
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static async Task<(bool success, string message)> SendInvoiceEmailAsync(
            string toEmail,
            string invoiceNo,
            string pdfPath,
            string customerName,
            ShopInfo? shop = null,
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            string? customMessage = null)
        {
            try
            {
                var gmail = await DatabaseService.GetGmailSettingsAsync();
                if (!gmail.IsConfigured)
                {
                    return (false, Strings.settings_gmail_not_configured);
                }

                if (string.IsNullOrWhiteSpace(toEmail) || !Regex.IsMatch(toEmail, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                {
                    return (false, Strings.send_invoice_invalid_email);
                }

                if (!File.Exists(pdfPath))
                {
                    return (false, "PDF file not found.");
                }

                shop ??= await DatabaseService.GetShopInfoAsync();
                string shopName = !string.IsNullOrWhiteSpace(gmail.SenderName) ? gmail.SenderName : shop.ShopName;
                string cleanPassword = gmail.GmailAppPassword.Replace(" ", "").Trim();

                using var client = new SmtpClient("smtp.gmail.com", 587)
                {
                    EnableSsl = true,
                    DeliveryMethod = SmtpDeliveryMethod.Network,
                    UseDefaultCredentials = false,
                    Credentials = new NetworkCredential(gmail.GmailUser.Trim(), cleanPassword),
                    Timeout = 25000
                };

                string subject;
                string attachName;
                if (invoiceNo.StartsWith("BC-", StringComparison.OrdinalIgnoreCase))
                {
                    subject = $"{shopName} - {Strings.supplier_order_title} #{invoiceNo[3..]}";
                    attachName = $"{invoiceNo}.pdf";
                }
                else if (invoiceNo.StartsWith("STMT-", StringComparison.OrdinalIgnoreCase))
                {
                    subject = $"{shopName} - {Strings.client_report_account_statement}";
                    attachName = $"{invoiceNo}.pdf";
                }
                else if (invoiceNo.StartsWith("FA-", StringComparison.OrdinalIgnoreCase))
                {
                    subject = $"{shopName} - {Strings.rpt_ticket_facture} #{invoiceNo[3..]}";
                    attachName = $"Facture_{invoiceNo[3..]}.pdf";
                }
                else
                {
                    subject = $"{shopName} - {Strings.rpt_ticket_facture} #{invoiceNo}";
                    attachName = $"Facture_{invoiceNo}.pdf";
                }

                using var mail = new MailMessage
                {
                    From = new MailAddress(gmail.GmailUser.Trim(), shopName),
                    Subject = subject,
                    IsBodyHtml = false
                };

                mail.To.Add(toEmail.Trim());

                if (!string.IsNullOrWhiteSpace(customMessage))
                {
                    mail.Body = customMessage;
                }
                else
                {
                    string greetingName = !string.IsNullOrWhiteSpace(customerName) ? customerName : Strings.sale_retail_passenger;
                    mail.Body = $"{Strings.send_invoice_email_greeting} {greetingName},\n\n" +
                                $"{Strings.send_invoice_email_body_prefix} #{invoiceNo}.\n\n" +
                                $"{Strings.send_invoice_email_thanks}\n\n" +
                                $"---\n" +
                                $"{shopName}\n" +
                                $"{shop.Phone}\n" +
                                $"{shop.Address}";
                }

                using var attachment = new Attachment(pdfPath, MediaTypeNames.Application.Pdf)
                {
                    Name = attachName
                };
                mail.Attachments.Add(attachment);

                await client.SendMailAsync(mail);
                return (true, Strings.send_invoice_sent_success);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static async Task<string?> GenerateCustomerStatementPdfAsync(int clientId, string? customerName = null)
        {
            if (clientId <= 0) return null;
            try
            {
                var shop = await DatabaseService.GetShopInfoAsync();

                string sql = @"
                    SELECT cp.Date_Versement, c.Nom_Client, cp.Notes, c.Credit, cp.Versement 
                    FROM CustomerPayments cp 
                    LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client 
                    WHERE cp.ID_Client = @id
                    ORDER BY cp.Date_Versement DESC";
                DataTable dtPayments = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", clientId) });

                DataTable dtC = await DatabaseService.QueryAsync("SELECT Nom_Client, Credit FROM Clients WHERE ID_Client = @id",
                    new[] { new FbParameter("@id", clientId) });

                decimal specificCredit = 0m;
                if (dtC.Rows.Count > 0)
                {
                    if (dtC.Rows[0]["Credit"] != DBNull.Value)
                        specificCredit = Convert.ToDecimal(dtC.Rows[0]["Credit"]);
                    if (string.IsNullOrWhiteSpace(customerName) && dtC.Rows[0]["Nom_Client"] != DBNull.Value)
                        customerName = dtC.Rows[0]["Nom_Client"]?.ToString() ?? "";
                }

                if (string.IsNullOrWhiteSpace(customerName))
                    customerName = Strings.settings_client_label;

                string title = string.Format(Strings.client_report_account_statement, customerName);
                string safeName = string.Join("_", customerName.Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(Path.GetTempPath(), $"Kashf_Client_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<SupplierSummaryItem>();
                    foreach (DataRow r in dtPayments.Rows)
                    {
                        DateTime d = DateTime.MinValue;
                        if (r["Date_Versement"] != DBNull.Value)
                        {
                            if (r["Date_Versement"] is DateTime dtVal) d = dtVal;
                            else DateTime.TryParse(r["Date_Versement"].ToString(), out d);
                        }

                        decimal v = 0m;
                        if (r["Versement"] != DBNull.Value)
                            decimal.TryParse(r["Versement"].ToString(), out v);

                        decimal gc = 0m;
                        if (r["Credit"] != DBNull.Value)
                            decimal.TryParse(r["Credit"].ToString(), out gc);

                        items.Add(new SupplierSummaryItem
                        {
                            Date = d,
                            Name = r["Nom_Client"]?.ToString() ?? "",
                            Notes = r["Notes"]?.ToString() ?? "",
                            GlobalCredit = gc,
                            Versement = v
                        });
                    }

                    var report = new CustomerAccountReport(
                        shop,
                        () => Strings.client_report_statement_client,
                        () => title);
                    report.CustomerName = customerName;
                    report.SummaryItems = items;
                    report.SpecificCustomerCredit = specificCredit;
                    report.GeneratePdf(path);
                });

                return path;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<string?> GenerateSupplierStatementPdfAsync(int supplierId, string? supplierName = null)
        {
            if (supplierId <= 0) return null;
            try
            {
                var shop = await DatabaseService.GetShopInfoAsync();

                string sql = @"
                    SELECT fp.Date_Versement, f.Nom, fp.Notes, f.Credit, fp.Versement 
                    FROM FournisseurPayments fp 
                    LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs 
                    WHERE fp.ID_Fournisseurs = @id
                    ORDER BY fp.Date_Versement DESC";
                DataTable dtPayments = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", supplierId) });

                DataTable dtC = await DatabaseService.QueryAsync("SELECT Nom, Credit FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", supplierId) });

                decimal specificCredit = 0m;
                if (dtC.Rows.Count > 0)
                {
                    if (dtC.Rows[0]["Credit"] != DBNull.Value)
                        specificCredit = Convert.ToDecimal(dtC.Rows[0]["Credit"]);
                    if (string.IsNullOrWhiteSpace(supplierName) && dtC.Rows[0]["Nom"] != DBNull.Value)
                        supplierName = dtC.Rows[0]["Nom"]?.ToString() ?? "";
                }

                if (string.IsNullOrWhiteSpace(supplierName))
                    supplierName = Strings.supplier_title;

                string title = string.Format(Strings.supplier_report_account_statement, supplierName);
                string safeName = string.Join("_", supplierName.Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(Path.GetTempPath(), $"Kashf_Fournisseur_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<SupplierSummaryItem>();
                    foreach (DataRow r in dtPayments.Rows)
                    {
                        DateTime d = DateTime.MinValue;
                        if (r["Date_Versement"] != DBNull.Value)
                        {
                            if (r["Date_Versement"] is DateTime dtVal) d = dtVal;
                            else DateTime.TryParse(r["Date_Versement"].ToString(), out d);
                        }

                        decimal v = 0m;
                        if (r["Versement"] != DBNull.Value)
                            decimal.TryParse(r["Versement"].ToString(), out v);

                        decimal gc = 0m;
                        if (r["Credit"] != DBNull.Value)
                            decimal.TryParse(r["Credit"].ToString(), out gc);

                        items.Add(new SupplierSummaryItem
                        {
                            Date = d,
                            Name = r["Nom"]?.ToString() ?? "",
                            Notes = r["Notes"]?.ToString() ?? "",
                            GlobalCredit = gc,
                            Versement = v
                        });
                    }

                    var report = new SupplierAccountReport(
                        shop,
                        () => Strings.supplier_report_supplier_statement,
                        () => title);
                    report.SupplierName = supplierName;
                    report.SummaryItems = items;
                    report.SpecificSupplierCredit = specificCredit;
                    report.GeneratePdf(path);
                });

                return path;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<string?> GenerateSupplierOrderPdfAsync(SupplierOrderReport orderReport)
        {
            try
            {
                string safeName = string.Join("_", (orderReport.SupplierName ?? "Order").Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(Path.GetTempPath(), $"Bon_Commande_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
                await Task.Run(() =>
                {
                    orderReport.GeneratePdf(path);
                });
                return path;
            }
            catch
            {
                return null;
            }
        }

        public static (bool success, string message) OpenWhatsAppWithFile(
            string phone,
            string? pdfPath,
            string message)
        {
            if (string.IsNullOrWhiteSpace(phone))
            {
                return (false, Strings.send_invoice_invalid_phone);
            }

            string cleanPhone = FormatPhoneNumber(phone);
            if (string.IsNullOrEmpty(cleanPhone))
            {
                return (false, Strings.send_invoice_invalid_phone);
            }

            // 1. Copy the PDF file to Windows Clipboard as FileDrop
            bool fileExists = !string.IsNullOrWhiteSpace(pdfPath) && File.Exists(pdfPath);
            if (fileExists)
            {
                try
                {
                    var files = new System.Collections.Specialized.StringCollection { pdfPath! };
                    Clipboard.SetFileDropList(files);
                }
                catch { }
            }

            bool hasDesktop = IsWhatsAppDesktopInstalled();

            // 2. If WhatsApp Desktop is installed, open it directly (0 browser windows!)
            if (hasDesktop)
            {
                try
                {
                    string desktopUri = $"whatsapp://send?phone={cleanPhone}&text={Uri.EscapeDataString(message)}";
                    Process.Start(new ProcessStartInfo(desktopUri) { UseShellExecute = true });

                    // 3. Automatically paste the file into WhatsApp input after it opens
                    if (fileExists)
                    {
                        Task.Run(async () =>
                        {
                            // Give WhatsApp Desktop time to open and activate the chat window
                            await Task.Delay(2000);
                            SimulateCtrlV();
                        });
                    }

                    return (true, Strings.send_invoice_wa_ready);
                }
                catch { }
            }

            // 3. Fallback: If WhatsApp Desktop is NOT installed on the PC, open WhatsApp Web in default browser
            try
            {
                string webUrl = $"https://web.whatsapp.com/send?phone={cleanPhone}&text={Uri.EscapeDataString(message)}";
                Process.Start(new ProcessStartInfo(webUrl) { UseShellExecute = true });

                return (true, Strings.send_invoice_wa_web_ready);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static (bool success, string message) OpenWhatsAppWithInvoice(
            string phone,
            string invoiceNo,
            string pdfPath,
            string customerName,
            ShopInfo? shop = null,
            decimal total = 0,
            decimal paid = 0,
            decimal remaining = 0,
            string? customMessage = null)
        {
            shop ??= new ShopInfo();
            string message = !string.IsNullOrWhiteSpace(customMessage)
                ? customMessage
                : BuildInvoiceMessage(invoiceNo, customerName, shop, total, paid, remaining);

            return OpenWhatsAppWithFile(phone, pdfPath, message);
        }

        public static (bool success, string message) SendWhatsAppTextMessage(string phone, string message)
        {
            return OpenWhatsAppWithFile(phone, null, message);
        }

        public static string FormatPhoneNumber(string rawPhone)
        {
            if (string.IsNullOrWhiteSpace(rawPhone)) return "";
            string digits = new string(rawPhone.Where(char.IsDigit).ToArray());

            // Algerian standard formatting
            if (digits.StartsWith("0") && digits.Length == 10)
            {
                return "213" + digits.Substring(1);
            }
            if (digits.Length == 9 && (digits.StartsWith("5") || digits.StartsWith("6") || digits.StartsWith("7")))
            {
                return "213" + digits;
            }

            return digits;
        }
    }
}
