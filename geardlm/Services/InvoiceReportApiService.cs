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
    /// خدمة توليد تقارير الفواتير كملفات PDF للأجهزة المتصلة عبر API (Mobile App).
    /// تضمن تطابق الفاتورة بنسبة 100% مع تقارير سطح المكتب (Nexus Desktop).
    /// </summary>
    public static class InvoiceReportApiService
    {
        public static async Task<byte[]?> GenerateInvoicePdfAsync(string invoiceNumber, string reportType = "a4", string? lang = null)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber)) return null;

            try
            {
                string sql = @"SELECT 
                    vg.N_Facture, vg.ID_Client, vg.ID_Article, vg.Reference, vg.Marque, vg.Designation, 
                    vg.Quant, vg.Prix_Gros, vg.Montant, vg.Unit, vg.Date_Vente,
                    c.Nom_Client as ClientName, c.NIF as ClientNIF, c.ICE as ClientICE, c.RC as ClientRC, c.NIS as ClientNIS,
                    s.Code_barres, s.Category,
                    vg.Prix_HT, vg.TVA_TAUX
                FROM VentesG vg
                LEFT JOIN Clients c ON c.ID_Client = vg.ID_Client
                LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                WHERE vg.N_Facture = @inv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });
                if (dt == null || dt.Rows.Count == 0) return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                string invNo = invoiceNumber;

                decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                var debt = await DatabaseService.GetInvoiceDebtAsync("VenteDetails", invoiceNumber);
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
                    using (ReportHelper.PushInvoiceCulture(lang))
                    {
                        if (isTicket)
                        {
                            var printSettings = PrintSettingsManager.GetSettings();
                            float pageWidth = printSettings.TicketWidth > 0 ? printSettings.TicketWidth * 72f / 25.4f : 227f;
                            if (pageWidth < 0) pageWidth = 227f;
                            float qrSize = printSettings.QrSize;

                            var doc = new ThermalTicketReport(items, shop,
                                () => Resources.Strings.sales_report_invoice_title,
                                () => string.Format(Resources.Strings.sales_report_invoice_detail_format, invNo),
                                pageWidth: pageWidth, qrSize: qrSize);
                            return doc.GeneratePdf();
                        }
                        else
                        {
                            var invSettings = PrintSettingsManager.GetSettings();
                            var doc = new WholesaleSummaryReport(items, shop,
                                () => Resources.Strings.sales_report_invoice_title,
                                () => string.Format(Resources.Strings.sales_report_invoice_detail_format, invNo),
                                true);
                            doc.ShowDebtSummary = true;
                            doc.ShowPriceHtColumn = invSettings.InvoiceShowPriceHtColumn;
                            doc.ShowTvaRateColumn = invSettings.InvoiceShowTvaRateColumn;
                            doc.SaleTotalTtc = invSettings.InvoiceSaleTotalTtc;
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
