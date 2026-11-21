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

        public static async Task<byte[]?> GeneratePurchasePdfAsync(string invoiceNumber, InvoicePdfOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber)) return null;

            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                string rawInv = (invoiceNumber ?? "").Trim();
                string cleanInv = rawInv
                    .Replace("Facture_", "")
                    .Replace("Purchase_", "")
                    .Replace("Invoice_", "")
                    .Trim();
                cleanInv = System.Text.RegularExpressions.Regex.Replace(cleanInv, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
                string trimmedInv = cleanInv.TrimStart('0');
                if (string.IsNullOrEmpty(trimmedInv)) trimmedInv = cleanInv;

                string sql = @"SELECT 
                    a.N_Facture, a.Designation, a.Reference, a.Marque, a.Unit,
                    f.Nom as SupplierName, f.NIF as SupplierNIF, f.ICE as SuppICE, f.RC as SuppRC, f.NIS as SuppNIS,
                    a.Quant, a.Prix_Achat, a.Date_Achat, s.Code_barres, s.Category
                FROM Achats a
                LEFT JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs
                LEFT JOIN Stock s ON a.Reference = s.Reference
                WHERE a.N_Facture = @inv OR a.N_Facture = @rawInv OR a.N_Facture = @trimmedInv";

                DataTable dt = await DatabaseService.QueryAsync(sql, new[] {
                    new FbParameter("@inv", cleanInv),
                    new FbParameter("@rawInv", rawInv),
                    new FbParameter("@trimmedInv", trimmedInv)
                });
                if (dt == null || dt.Rows.Count == 0) return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                string invNo = dt.Rows[0]["N_Facture"]?.ToString()?.Trim() ?? cleanInv;

                decimal ancienCredit = 0m, montantPaye = 0m, creditApres = 0m, montantRestant = 0m;
                var debt = await DatabaseService.GetInvoiceDebtAsync("AchatDetails", invNo);
                if (debt.HasValue)
                {
                    ancienCredit = debt.Value.AncienCredit;
                    montantPaye = debt.Value.MontantPaye;
                    creditApres = debt.Value.CreditApres;
                    montantRestant = debt.Value.MontantRestant;
                }

                var items = new List<ProductPurchaseItem>();
                foreach (DataRow r in dt.Rows)
                {
                    items.Add(new ProductPurchaseItem
                    {
                        InvoiceNo = r["N_Facture"]?.ToString()?.Trim() ?? "",
                        Designation = r["Designation"]?.ToString()?.Trim() ?? "",
                        Reference = r["Reference"]?.ToString()?.Trim() ?? "",
                        Marque = r["Marque"]?.ToString()?.Trim() ?? "",
                        CodeBarres = dt.Columns.Contains("Code_barres") ? r["Code_barres"]?.ToString()?.Trim() ?? "" : "",
                        Category = dt.Columns.Contains("Category") ? r["Category"]?.ToString()?.Trim() ?? "" : "",
                        Supplier = r["SupplierName"]?.ToString()?.Trim() ?? "",
                        SupplierNIF = r["SupplierNIF"]?.ToString()?.Trim() ?? "",
                        SuppICE = r["SuppICE"]?.ToString()?.Trim() ?? "",
                        SuppRC = r["SuppRC"]?.ToString()?.Trim() ?? "",
                        SuppNIS = r["SuppNIS"]?.ToString()?.Trim() ?? "",
                        Qty = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m,
                        Price = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0m,
                        Unit = r["Unit"]?.ToString()?.Trim() ?? "",
                        Date = r["Date_Achat"] != DBNull.Value ? Convert.ToDateTime(r["Date_Achat"]) : DateTime.Now,
                        AncienCredit = ancienCredit,
                        MontantPaye = montantPaye,
                        CreditApres = creditApres,
                        MontantRestant = montantRestant
                    });
                }

                if (items.Count == 0) return null;

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true)
                        {
                            shop.LogoBytes = null;
                            shop.ShowLogo = false;
                        }

                        var doc = new PurchaseSummaryReport(items, shop,
                            () => Resources.Strings.purchase_report_invoice_detail_title,
                            () => string.Format(Resources.Strings.purchase_report_invoice_no_format, invNo),
                            isInvoiceMode: true);
                        doc.ShowDebtSummary = options?.ShowDebtSummary ?? true;
                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate purchase PDF for {invoiceNumber}: {ex.Message}", ex);
                return null;
            }
        }

        public static Task<byte[]?> GenerateStockAlertPdfAsync(InvoicePdfOptions? options = null)
        {
            return GenerateStockReportPdfAsync("alert", options);
        }

        public static async Task<byte[]?> GenerateStockReportPdfAsync(string mode = "alert", InvoicePdfOptions? options = null)
        {
            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                string cleanMode = (mode ?? "alert").Trim().ToLowerInvariant();
                string whereClause = cleanMode switch
                {
                    "out" or "rupture" => "WHERE Quant <= 0",
                    "all" => "WHERE 1=1",
                    _ => "WHERE Quant <= Stock_Min OR Quant <= 0"
                };

                string sql = $@"
                    SELECT ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail
                    FROM Stock
                    {whereClause}
                    ORDER BY Designation ASC";

                DataTable dt = await DatabaseService.QueryAsync(sql);

                var shop = await DatabaseService.GetShopInfoAsync();
                var items = new List<StockReportItem>();
                if (dt != null)
                {
                    foreach (DataRow r in dt.Rows)
                    {
                        items.Add(new StockReportItem
                        {
                            ID_Article = Convert.ToInt32(r["ID_Article"]),
                            Reference = r["Reference"]?.ToString() ?? "",
                            CodeBarres = r["Code_barres"]?.ToString() ?? "",
                            Designation = r["Designation"]?.ToString() ?? "",
                            Rayon = dt.Columns.Contains("Marque") ? r["Marque"]?.ToString() ?? "" : "",
                            Category = dt.Columns.Contains("Category") ? r["Category"]?.ToString() ?? "" : "",
                            Unit = r["Unit"]?.ToString() ?? "",
                            Quant = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m,
                            StockMin = r["Stock_Min"] != DBNull.Value ? Convert.ToDecimal(r["Stock_Min"]) : 0m,
                            PrixAchat = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0m,
                            PrixGros = r["Prix_Gros"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Gros"]) : 0m,
                            PrixVente = r["Prix_Detail"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Detail"]) : 0m
                        });
                    }
                }

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true)
                        {
                            shop.LogoBytes = null;
                            shop.ShowLogo = false;
                        }

                        Func<string> subTitleFunc = cleanMode switch
                        {
                            "out" or "rupture" => () => Resources.Strings.stock_reports_status_out_of_stock,
                            "all" => () => Resources.Strings.stock_reports_status_all,
                            _ => () => Resources.Strings.stock_reports_status_alert
                        };

                        var doc = new InventoryReport(shop,
                            () => Resources.Strings.stock_reports_inventory_title,
                            subTitleFunc,
                            items);
                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate stock report PDF ({mode}): {ex.Message}", ex);
                return null;
            }
        }

        public static async Task<byte[]?> GenerateCustomerStatementPdfAsync(int? clientId = null, InvoicePdfOptions? options = null)
        {
            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                var shop = await DatabaseService.GetShopInfoAsync();
                List<SupplierSummaryItem> items = new();
                decimal totalGlobalCredit = 0;
                string? specificClientName = null;
                decimal specificCredit = 0;

                if (clientId.HasValue && clientId.Value > 0)
                {
                    DataTable dt = await DatabaseService.QueryAsync(@"
                        SELECT ID_Client, Nom_Client, Telephone, Credit, Versement, Remise
                        FROM Clients
                        WHERE ID_Client = @id", new[] { new FbParameter("@id", clientId.Value) });

                    if (dt == null || dt.Rows.Count == 0) return null;
                    var r = dt.Rows[0];
                    specificClientName = r["Nom_Client"]?.ToString() ?? "";
                    specificCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;

                    items.Add(new SupplierSummaryItem
                    {
                        ID = Convert.ToInt32(r["ID_Client"]),
                        Name = specificClientName,
                        Phone = r["Telephone"]?.ToString() ?? "",
                        Credit = specificCredit,
                        Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m,
                        Remise = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : 0m
                    });
                }
                else
                {
                    DataTable dt = await DatabaseService.QueryAsync(@"
                        SELECT ID_Client, Nom_Client, Telephone, Credit, Versement, Remise
                        FROM Clients
                        WHERE (IsActive IS NULL OR IsActive = 1) AND Credit > 0
                        ORDER BY Credit DESC");

                    if (dt == null || dt.Rows.Count == 0) return null;
                    foreach (DataRow r in dt.Rows)
                    {
                        decimal c = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;
                        totalGlobalCredit += c;
                        items.Add(new SupplierSummaryItem
                        {
                            ID = Convert.ToInt32(r["ID_Client"]),
                            Name = r["Nom_Client"]?.ToString() ?? "",
                            Phone = r["Telephone"]?.ToString() ?? "",
                            Credit = c,
                            Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m,
                            Remise = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : 0m
                        });
                    }
                }

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true)
                        {
                            shop.LogoBytes = null;
                            shop.ShowLogo = false;
                        }

                        CustomerAccountReport doc;
                        if (!string.IsNullOrEmpty(specificClientName))
                        {
                            doc = new CustomerAccountReport(shop,
                                () => Resources.Strings.client_report_statement_client,
                                () => string.Format(Resources.Strings.client_report_account_statement, specificClientName));
                            doc.CustomerName = specificClientName;
                            doc.SummaryItems = items;
                            doc.SpecificCustomerCredit = specificCredit;
                        }
                        else
                        {
                            doc = new CustomerAccountReport(shop,
                                () => Resources.Strings.client_report_debt_table_title,
                                () => Resources.Strings.client_report_statement_full);
                            doc.SummaryItems = items;
                            doc.TotalGlobalCredit = totalGlobalCredit;
                        }

                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate customer statement PDF: {ex.Message}", ex);
                return null;
            }
        }

        public static async Task<byte[]?> GenerateSupplierStatementPdfAsync(int? supplierId = null, InvoicePdfOptions? options = null)
        {
            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                var shop = await DatabaseService.GetShopInfoAsync();
                List<SupplierSummaryItem> items = new();
                decimal totalGlobalCredit = 0;
                string? specificSupplierName = null;
                decimal specificCredit = 0;

                if (supplierId.HasValue && supplierId.Value > 0)
                {
                    DataTable dt = await DatabaseService.QueryAsync(@"
                        SELECT ID_Fournisseurs, Nom, Phone, Credit, Versement, Remise
                        FROM Fournisseurs
                        WHERE ID_Fournisseurs = @id", new[] { new FbParameter("@id", supplierId.Value) });

                    if (dt == null || dt.Rows.Count == 0) return null;
                    var r = dt.Rows[0];
                    specificSupplierName = r["Nom"]?.ToString() ?? "";
                    specificCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;

                    items.Add(new SupplierSummaryItem
                    {
                        ID = Convert.ToInt32(r["ID_Fournisseurs"]),
                        Name = specificSupplierName,
                        Phone = r["Phone"]?.ToString() ?? "",
                        Credit = specificCredit,
                        Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m,
                        Remise = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : 0m
                    });
                }
                else
                {
                    DataTable dt = await DatabaseService.QueryAsync(@"
                        SELECT ID_Fournisseurs, Nom, Phone, Credit, Versement, Remise
                        FROM Fournisseurs
                        WHERE (IsActive IS NULL OR IsActive = 1) AND Credit > 0
                        ORDER BY Credit DESC");

                    if (dt == null || dt.Rows.Count == 0) return null;
                    foreach (DataRow r in dt.Rows)
                    {
                        decimal c = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0m;
                        totalGlobalCredit += c;
                        items.Add(new SupplierSummaryItem
                        {
                            ID = Convert.ToInt32(r["ID_Fournisseurs"]),
                            Name = r["Nom"]?.ToString() ?? "",
                            Phone = r["Phone"]?.ToString() ?? "",
                            Credit = c,
                            Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m,
                            Remise = r["Remise"] != DBNull.Value ? Convert.ToDecimal(r["Remise"]) : 0m
                        });
                    }
                }

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true)
                        {
                            shop.LogoBytes = null;
                            shop.ShowLogo = false;
                        }

                        SupplierAccountReport doc;
                        if (!string.IsNullOrEmpty(specificSupplierName))
                        {
                            doc = new SupplierAccountReport(shop,
                                () => Resources.Strings.supplier_report_supplier_statement,
                                () => string.Format(Resources.Strings.supplier_report_account_statement, specificSupplierName));
                            doc.SupplierName = specificSupplierName;
                            doc.SummaryItems = items;
                            doc.SpecificSupplierCredit = specificCredit;
                        }
                        else
                        {
                            doc = new SupplierAccountReport(shop,
                                () => Resources.Strings.supplier_report_debt_table_title,
                                () => Resources.Strings.supplier_report_full_statement);
                            doc.SummaryItems = items;
                            doc.TotalGlobalCredit = totalGlobalCredit;
                        }

                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate supplier statement PDF: {ex.Message}", ex);
                return null;
            }
        }
    }
}
