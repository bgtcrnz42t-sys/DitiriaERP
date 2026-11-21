using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Reports;
using QuestPDF.Fluent;

namespace Nexus.Services
{
    /// <summary>
    /// خيارات توليد تقرير الفاتورة الممررة ديناميكياً من تطبيق الهاتف (Nexus Mobile)
    /// </summary>
    public class InvoicePdfOptions
    {
        public string? Language { get; set; }
        public bool? ShowDebtSummary { get; set; }
        public bool? ShowPriceHt { get; set; }
        public bool? ShowTvaRate { get; set; }
        public bool? SaleTotalTtc { get; set; }
        public int? ThermalPaperWidth { get; set; }
        public bool? DisableLogo { get; set; }
    }

    /// <summary>
    /// خدمة توليد تقارير الفواتير كملفات PDF للأجهزة المتصلة عبر API (Mobile App).
    /// تضمن تطابق الفاتورة بنسبة 100% مع تقارير سطح المكتب (Nexus Desktop).
    /// </summary>
    public static class InvoiceReportApiService
    {
        public static Task<byte[]?> GenerateInvoicePdfAsync(string invoiceNumber, string reportType, string? lang)
        {
            return GenerateInvoicePdfAsync(invoiceNumber, reportType, new InvoicePdfOptions { Language = lang });
        }

        public static async Task<byte[]?> GenerateInvoicePdfAsync(string invoiceNumber, string reportType = "a4", InvoicePdfOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber)) return null;

            try
            {
                // Ensure QuestPDF license is active
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                string rawInv = (invoiceNumber ?? "").Trim();
                string cleanInv = rawInv
                    .Replace("Ticket_", "")
                    .Replace("Facture_", "")
                    .Replace("Invoice_", "")
                    .Trim();
                cleanInv = System.Text.RegularExpressions.Regex.Replace(cleanInv, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
                string trimmedInv = cleanInv.TrimStart('0');
                if (string.IsNullOrEmpty(trimmedInv)) trimmedInv = cleanInv;

                string sql = @"SELECT 
                    vg.N_Facture, vg.ID_Client, vg.ID_Article, vg.Reference, vg.Marque, vg.Designation, 
                    vg.Quant, vg.Prix_Gros, vg.Montant, vg.Unit, vg.Date_Vente,
                    c.Nom_Client as ClientName, c.NIF as ClientNIF, c.ICE as ClientICE, c.RC as ClientRC, c.NIS as ClientNIS,
                    s.Code_barres, s.Category,
                    vg.Prix_HT, vg.TVA_TAUX
                FROM VentesG vg
                LEFT JOIN Clients c ON c.ID_Client = vg.ID_Client
                LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                WHERE vg.N_Facture = @inv OR vg.N_Facture = @rawInv OR vg.N_Facture = @trimmedInv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] {
                    new FbParameter("@inv", cleanInv),
                    new FbParameter("@rawInv", rawInv),
                    new FbParameter("@trimmedInv", trimmedInv)
                });
                if (dt == null || dt.Rows.Count == 0) return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                string invNo = dt.Rows[0]["N_Facture"]?.ToString()?.Trim() ?? cleanInv;

                decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                var debt = await DatabaseService.GetInvoiceDebtAsync("VenteDetails", invNo);
                if (debt.HasValue)
                {
                    ancienCredit = debt.Value.AncienCredit;
                    montantPaye = debt.Value.MontantPaye;
                    creditApres = debt.Value.CreditApres;
                    montantRestant = debt.Value.MontantRestant;
                }

                var items = new List<WholesaleSaleItem>();
                foreach (DataRow r in dt.Rows)
                {
                    items.Add(new WholesaleSaleItem
                    {
                        InvoiceNo = r["N_Facture"]?.ToString()?.Trim() ?? "",
                        Designation = r["Designation"]?.ToString()?.Trim() ?? "",
                        Reference = r["Reference"]?.ToString()?.Trim() ?? "",
                        Marque = r["Marque"]?.ToString()?.Trim() ?? "",
                        CodeBarres = dt.Columns.Contains("Code_barres") ? r["Code_barres"]?.ToString()?.Trim() ?? "" : "",
                        Category = dt.Columns.Contains("Category") ? r["Category"]?.ToString()?.Trim() ?? "" : "",
                        Client = r["ClientName"]?.ToString()?.Trim() ?? "",
                        NIF = r["ClientNIF"]?.ToString()?.Trim() ?? "",
                        ClientICE = r["ClientICE"]?.ToString()?.Trim() ?? "",
                        ClientRC = r["ClientRC"]?.ToString()?.Trim() ?? "",
                        ClientNIS = r["ClientNIS"]?.ToString()?.Trim() ?? "",
                        Qty = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m,
                        Price = r["Prix_Gros"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Gros"]) : 0m,
                        PriceHT = dt.Columns.Contains("Prix_HT") && r["Prix_HT"] != DBNull.Value ? Convert.ToDecimal(r["Prix_HT"]) : (r["Prix_Gros"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Gros"]) : 0m),
                        TvaRate = dt.Columns.Contains("TVA_TAUX") && r["TVA_TAUX"] != DBNull.Value ? Convert.ToDecimal(r["TVA_TAUX"]) : 0m,
                        Unit = r["Unit"]?.ToString()?.Trim() ?? "",
                        Date = r["Date_Vente"] != DBNull.Value ? Convert.ToDateTime(r["Date_Vente"]) : DateTime.Now,
                        AncienCredit = ancienCredit,
                        MontantPaye = montantPaye,
                        CreditApres = creditApres,
                        MontantRestant = montantRestant
                    });
                }

                if (items.Count == 0) return null;

                bool isTicket = string.Equals(reportType, "ticket", StringComparison.OrdinalIgnoreCase);

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        var invSettings = PrintSettingsManager.GetSettings();

                        // تطبيق إخفاء الشعار إذا تم طلبه صراحة من هاتف الموبايل
                        if (options?.DisableLogo == true)
                        {
                            shop.LogoBytes = null;
                            shop.ShowLogo = false;
                        }

                        if (isTicket)
                        {
                            int widthMm = options?.ThermalPaperWidth ?? (invSettings.TicketWidth > 0 ? (int)invSettings.TicketWidth : 80);
                            float pageWidth = widthMm == 58 ? 160f : 227f;
                            float qrSize = invSettings.QrSize;

                            var doc = new ThermalTicketReport(items, shop,
                                () => Resources.Strings.sales_report_invoice_title,
                                () => string.Format(Resources.Strings.sales_report_invoice_detail_format, invNo),
                                pageWidth: pageWidth, qrSize: qrSize);
                            return doc.GeneratePdf();
                        }
                        else
                        {
                            var doc = new WholesaleSummaryReport(items, shop,
                                () => Resources.Strings.sales_report_invoice_title,
                                () => string.Format(Resources.Strings.sales_report_invoice_detail_format, invNo),
                                true);
                            doc.ShowDebtSummary = options?.ShowDebtSummary ?? true;
                            doc.ShowPriceHtColumn = options?.ShowPriceHt ?? invSettings.InvoiceShowPriceHtColumn;
                            doc.ShowTvaRateColumn = options?.ShowTvaRate ?? invSettings.InvoiceShowTvaRateColumn;
                            doc.SaleTotalTtc = options?.SaleTotalTtc ?? invSettings.InvoiceSaleTotalTtc;
                            return doc.GeneratePdf();
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate invoice PDF for {invoiceNumber}: {ex.Message}", ex);
                return null;
            }
        }
    }
}
