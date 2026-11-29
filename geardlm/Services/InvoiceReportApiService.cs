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
                    DataTable dtClient = await DatabaseService.QueryAsync(@"
                        SELECT Nom_Client, COALESCE(Credit, 0) AS Credit
                        FROM Clients
                        WHERE ID_Client = @id", new[] { new FbParameter("@id", clientId.Value) });

                    if (dtClient == null || dtClient.Rows.Count == 0) return null;
                    specificClientName = dtClient.Rows[0]["Nom_Client"]?.ToString() ?? "";
                    specificCredit = dtClient.Rows[0]["Credit"] != DBNull.Value ? Convert.ToDecimal(dtClient.Rows[0]["Credit"]) : 0m;

                    DataTable dtPayments = await DatabaseService.QueryAsync(@"
                        SELECT cp.Date_Versement, c.Nom_Client, cp.Notes, c.Credit, cp.Versement
                        FROM CustomerPayments cp
                        LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client
                        WHERE cp.ID_Client = @id
                        ORDER BY cp.Date_Versement DESC", new[] { new FbParameter("@id", clientId.Value) });

                    if (dtPayments != null)
                    {
                        foreach (DataRow r in dtPayments.Rows)
                        {
                            items.Add(new SupplierSummaryItem
                            {
                                Date = r["Date_Versement"] != DBNull.Value ? Convert.ToDateTime(r["Date_Versement"]) : DateTime.MinValue,
                                Name = r["Nom_Client"]?.ToString() ?? specificClientName,
                                Notes = r["Notes"]?.ToString() ?? "",
                                GlobalCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : specificCredit,
                                Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m
                            });
                        }
                    }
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
                    DataTable dtSupplier = await DatabaseService.QueryAsync(@"
                        SELECT Nom, COALESCE(Credit, 0) AS Credit
                        FROM Fournisseurs
                        WHERE ID_Fournisseurs = @id", new[] { new FbParameter("@id", supplierId.Value) });

                    if (dtSupplier == null || dtSupplier.Rows.Count == 0) return null;
                    specificSupplierName = dtSupplier.Rows[0]["Nom"]?.ToString() ?? "";
                    specificCredit = dtSupplier.Rows[0]["Credit"] != DBNull.Value ? Convert.ToDecimal(dtSupplier.Rows[0]["Credit"]) : 0m;

                    DataTable dtPayments = await DatabaseService.QueryAsync(@"
                        SELECT fp.Date_Versement, f.Nom, fp.Notes, f.Credit, fp.Versement
                        FROM FournisseurPayments fp
                        LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs
                        WHERE fp.ID_Fournisseurs = @id
                        ORDER BY fp.Date_Versement DESC", new[] { new FbParameter("@id", supplierId.Value) });

                    if (dtPayments != null)
                    {
                        foreach (DataRow r in dtPayments.Rows)
                        {
                            items.Add(new SupplierSummaryItem
                            {
                                Date = r["Date_Versement"] != DBNull.Value ? Convert.ToDateTime(r["Date_Versement"]) : DateTime.MinValue,
                                Name = r["Nom"]?.ToString() ?? specificSupplierName,
                                Notes = r["Notes"]?.ToString() ?? "",
                                GlobalCredit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : specificCredit,
                                Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0m
                            });
                        }
                    }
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

        public sealed class AnalyticsDailyPoint
        {
            public string IsoDate { get; set; } = "";
            public string Label { get; set; } = "";
            public decimal Amount { get; set; }
        }

        public sealed class AnalyticsTopProduct
        {
            public string Label { get; set; } = "";
            public string Reference { get; set; } = "";
            public decimal Value { get; set; }
        }

        public sealed class AnalyticsTransactionItem
        {
            public string InvoiceNo { get; set; } = "";
            public string Kind { get; set; } = "Sale";
            public string TypeLabel { get; set; } = "";
            public string Description { get; set; } = "";
            public string DateStr { get; set; } = "";
            public decimal Amount { get; set; }
        }

        public sealed class AnalyticsReportDto
        {
            public string Mode { get; set; } = "sales";
            public decimal TotalSales { get; set; }
            public decimal TotalPurchases { get; set; }
            public decimal CustomerReceivables { get; set; }
            public decimal TotalProfit { get; set; }
            public decimal TotalTva { get; set; }
            public decimal TotalNetProfit { get; set; }
            public List<AnalyticsDailyPoint> DailySeries { get; set; } = new();
            public List<AnalyticsTopProduct> TopProducts { get; set; } = new();
            public List<AnalyticsTransactionItem> RecentTransactions { get; set; } = new();
        }

        public static async Task<AnalyticsReportDto> GetAnalyticsReportAsync(string mode, DateTime fromDate, DateTime toDate)
        {
            bool isPurchaseView = string.Equals(mode, "purchases", StringComparison.OrdinalIgnoreCase);
            DateTime from = fromDate.Date;
            DateTime toEnd = toDate.Date.AddDays(1);
            if (toEnd <= from) toEnd = from.AddDays(1);

            var dto = new AnalyticsReportDto { Mode = isPurchaseView ? "purchases" : "sales" };
            var rangeParams = () => new[] { new FbParameter("@p_from", from), new FbParameter("@p_to", toEnd) };

            static decimal ToDec(object? v) => v == null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
            static string ToStr(object? v) => v?.ToString()?.Trim() ?? "";

            // 1. Sales + Profit + TVA + Net Profit
            try
            {
                DataTable dtS = await DatabaseService.QueryAsync(@"
                    SELECT COALESCE(SUM(Montant), 0) as TotalSales,
                           COALESCE(SUM(PROFIT), 0) as TotalProfit,
                           COALESCE(SUM(MONTANT_TVA), 0) as TotalTva,
                           COALESCE(SUM(PROFIT_NET), 0) as TotalNetProfit
                    FROM VentesG
                    WHERE Date_Vente >= @p_from AND Date_Vente < @p_to", rangeParams());
                if (dtS.Rows.Count > 0)
                {
                    dto.TotalSales = ToDec(dtS.Rows[0]["TotalSales"]);
                    dto.TotalProfit = ToDec(dtS.Rows[0]["TotalProfit"]);
                    dto.TotalTva = ToDec(dtS.Rows[0]["TotalTva"]);
                    dto.TotalNetProfit = ToDec(dtS.Rows[0]["TotalNetProfit"]);
                }
            }
            catch
            {
                try
                {
                    DataTable dtS = await DatabaseService.QueryAsync(@"
                        SELECT COALESCE(SUM(Montant), 0) as TotalSales,
                               COALESCE(SUM(PROFIT), 0) as TotalProfit
                        FROM VentesG
                        WHERE Date_Vente >= @p_from AND Date_Vente < @p_to", rangeParams());
                    if (dtS.Rows.Count > 0)
                    {
                        dto.TotalSales = ToDec(dtS.Rows[0]["TotalSales"]);
                        dto.TotalProfit = ToDec(dtS.Rows[0]["TotalProfit"]);
                    }
                }
                catch { }
            }

            // 2. Total Purchases & Customer Receivables
            try
            {
                dto.TotalPurchases = await DatabaseService.ExecuteScalarAsync<decimal>(
                    "SELECT COALESCE(SUM(Montant), 0) FROM AchatDetails WHERE Date_Achat >= @p_from AND Date_Achat < @p_to",
                    rangeParams());
            }
            catch { }

            try
            {
                dto.CustomerReceivables = await DatabaseService.ExecuteScalarAsync<decimal>(
                    "SELECT COALESCE(SUM(COALESCE(Remise, 0)), 0) FROM Clients WHERE (IsActive IS NULL OR IsActive = 1)");
            }
            catch { }

            // 3. Daily Series
            var daily = new Dictionary<DateTime, decimal>();
            for (DateTime d = from; d < toEnd; d = d.AddDays(1))
                daily[d] = 0m;

            try
            {
                string tbl = isPurchaseView ? "AchatDetails" : "VentesG";
                string col = isPurchaseView ? "Date_Achat" : "Date_Vente";
                DataTable dtDaily = await DatabaseService.QueryAsync(
                    $"SELECT {col} as d, COALESCE(Montant, 0) as Montant FROM {tbl} WHERE {col} >= @p_from AND {col} < @p_to",
                    rangeParams());
                foreach (DataRow r in dtDaily.Rows)
                {
                    if (r["d"] == DBNull.Value) continue;
                    DateTime day = Convert.ToDateTime(r["d"]).Date;
                    if (daily.ContainsKey(day))
                        daily[day] += ToDec(r["Montant"]);
                }
            }
            catch { }

            dto.DailySeries = daily
                .OrderBy(k => k.Key)
                .Select(k => new AnalyticsDailyPoint
                {
                    IsoDate = k.Key.ToString("yyyy-MM-dd"),
                    Label = k.Key.ToString("dd/MM"),
                    Amount = k.Value
                }).ToList();

            // 4. Top 10 Products (Profit for Sales, Amount for Purchases)
            try
            {
                string topSql = isPurchaseView
                    ? @"SELECT Designation, Reference, SUM(Prix_Achat * COALESCE(Quant, 0)) as Val
                        FROM Achats WHERE Date_Achat >= @p_from AND Date_Achat < @p_to
                        GROUP BY Designation, Reference"
                    : @"SELECT Designation, Reference, SUM(COALESCE(PROFIT, 0)) as Val
                        FROM VentesG WHERE Date_Vente >= @p_from AND Date_Vente < @p_to
                        GROUP BY Designation, Reference";
                DataTable dtTop = await DatabaseService.QueryAsync(topSql, rangeParams());
                var topMap = new Dictionary<string, AnalyticsTopProduct>(StringComparer.OrdinalIgnoreCase);
                foreach (DataRow r in dtTop.Rows)
                {
                    string des = ToStr(r["Designation"]);
                    string rf = ToStr(r["Reference"]);
                    string key = $"{des} ({rf})";
                    if (string.IsNullOrWhiteSpace(des) && string.IsNullOrWhiteSpace(rf)) continue;
                    if (!topMap.TryGetValue(key, out var cur))
                    {
                        cur = new AnalyticsTopProduct { Label = des, Reference = rf, Value = 0m };
                        topMap[key] = cur;
                    }
                    cur.Value += ToDec(r["Val"]);
                }
                dto.TopProducts = topMap.Values.OrderByDescending(x => x.Value).Take(10).ToList();
            }
            catch { }

            // 5. Recent 20 Transactions
            try
            {
                string txSql = isPurchaseView
                    ? @"SELECT FIRST 20 ad.N_Facture as Id, COALESCE(f.Nom, '') as Des, ad.Date_Achat as DateStr, COALESCE(ad.Montant, 0) as Montant
                        FROM AchatDetails ad
                        LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                        WHERE ad.Date_Achat >= @p_from AND ad.Date_Achat < @p_to
                        ORDER BY ad.Date_Achat DESC, ad.N_Facture DESC"
                    : @"SELECT FIRST 20 vd.N_Facture as Id, COALESCE(c.Nom_Client, '') as Des, vd.Date_Vente as DateStr, COALESCE(vd.Montant, 0) as Montant
                        FROM VenteDetails vd
                        LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                        WHERE vd.Date_Vente >= @p_from AND vd.Date_Vente < @p_to
                        ORDER BY vd.Date_Vente DESC, vd.N_Facture DESC";

                DataTable dtTx = await DatabaseService.QueryAsync(txSql, rangeParams());
                foreach (DataRow r in dtTx.Rows)
                {
                    DateTime dtVal = r["DateStr"] != DBNull.Value ? Convert.ToDateTime(r["DateStr"]) : DateTime.Now;
                    string des = ToStr(r["Des"]);
                    if (string.IsNullOrWhiteSpace(des))
                        des = isPurchaseView ? Resources.Strings.report_purchase : Resources.Strings.report_sale_no_customer;
                    dto.RecentTransactions.Add(new AnalyticsTransactionItem
                    {
                        InvoiceNo = ToStr(r["Id"]),
                        Kind = isPurchaseView ? "Purchase" : "Sale",
                        TypeLabel = isPurchaseView ? Resources.Strings.report_purchase : Resources.Strings.report_type_wholesale,
                        Description = des,
                        DateStr = dtVal.ToString("dd/MM/yyyy HH:mm"),
                        Amount = ToDec(r["Montant"])
                    });
                }
            }
            catch { }

            return dto;
        }

        public static async Task<byte[]?> GenerateSalesSummaryPdfAsync(
            DateTime fromDate, DateTime toDate, int? clientId = null, string? search = null, InvoicePdfOptions? options = null)
        {
            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                DateTime from = fromDate.Date;
                DateTime toEnd = toDate.Date.AddDays(1);
                var pars = new List<FbParameter> { new("@p_from", from), new("@p_to", toEnd) };
                string where = "WHERE vg.Date_Vente >= @p_from AND vg.Date_Vente < @p_to";

                if (clientId.HasValue)
                {
                    if (clientId.Value <= 0)
                        where += " AND vg.ID_Client IS NULL";
                    else
                    {
                        where += " AND vg.ID_Client = @cid";
                        pars.Add(new FbParameter("@cid", clientId.Value));
                    }
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    where += " AND (LOWER(vg.N_Facture) LIKE @s OR LOWER(COALESCE(c.Nom_Client, '')) LIKE @s)";
                    pars.Add(new FbParameter("@s", $"%{search.Trim().ToLowerInvariant()}%"));
                }

                string sql = $@"
                    SELECT vg.N_Facture, vg.Designation, vg.Reference, vg.Marque, vg.Unit,
                           c.Nom_Client as ClientName, vg.Quant, vg.Prix_Gros, vg.Date_Vente,
                           s.Code_barres, s.Category
                    FROM VentesG vg
                    LEFT JOIN Clients c ON vg.ID_Client = c.ID_Client
                    LEFT JOIN Stock s ON s.ID_Article = COALESCE(vg.ID_Article, 0) OR s.Reference = vg.Reference
                    {where}
                    ORDER BY vg.Date_Vente DESC, vg.N_Facture DESC";

                DataTable dt = await DatabaseService.QueryAsync(sql, pars.ToArray());
                if (dt == null || dt.Rows.Count == 0) return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                var items = new List<WholesaleSaleItem>(dt.Rows.Count);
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
                        Qty = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m,
                        Price = r["Prix_Gros"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Gros"]) : 0m,
                        Unit = r["Unit"]?.ToString()?.Trim() ?? "",
                        Date = r["Date_Vente"] != DBNull.Value ? Convert.ToDateTime(r["Date_Vente"]) : DateTime.Now
                    });
                }

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true) { shop.LogoBytes = null; shop.ShowLogo = false; }
                        var doc = new WholesaleSummaryReport(items, shop,
                            () => Resources.Strings.sales_report_title,
                            () => $"{from:dd/MM/yyyy} - {toDate:dd/MM/yyyy}",
                            isInvoiceMode: false);
                        doc.ShowInvoiceSummaryColumns = false;
                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate sales summary PDF: {ex.Message}", ex);
                return null;
            }
        }

        public static async Task<byte[]?> GeneratePurchaseSummaryPdfAsync(
            DateTime fromDate, DateTime toDate, int? supplierId = null, string? search = null, InvoicePdfOptions? options = null)
        {
            try
            {
                try { QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; } catch { }

                DateTime from = fromDate.Date;
                DateTime toEnd = toDate.Date.AddDays(1);
                var pars = new List<FbParameter> { new("@p_from", from), new("@p_to", toEnd) };
                string where = "WHERE a.Date_Achat >= @p_from AND a.Date_Achat < @p_to";

                if (supplierId.HasValue)
                {
                    if (supplierId.Value <= 0)
                        where += " AND a.ID_Fournisseurs IS NULL";
                    else
                    {
                        where += " AND a.ID_Fournisseurs = @sid";
                        pars.Add(new FbParameter("@sid", supplierId.Value));
                    }
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    where += " AND (LOWER(a.N_Facture) LIKE @s OR LOWER(COALESCE(f.Nom, '')) LIKE @s)";
                    pars.Add(new FbParameter("@s", $"%{search.Trim().ToLowerInvariant()}%"));
                }

                string sql = $@"
                    SELECT a.N_Facture, a.Designation, a.Reference, a.Marque, a.Unit,
                           f.Nom as SupplierName, a.Quant, a.Prix_Achat, a.Date_Achat,
                           s.Code_barres, s.Category
                    FROM Achats a
                    LEFT JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs
                    LEFT JOIN Stock s ON a.Reference = s.Reference
                    {where}
                    ORDER BY a.Date_Achat DESC, a.N_Facture DESC";

                DataTable dt = await DatabaseService.QueryAsync(sql, pars.ToArray());
                if (dt == null || dt.Rows.Count == 0) return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                var items = new List<ProductPurchaseItem>(dt.Rows.Count);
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
                        Qty = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m,
                        Price = r["Prix_Achat"] != DBNull.Value ? Convert.ToDecimal(r["Prix_Achat"]) : 0m,
                        Unit = r["Unit"]?.ToString()?.Trim() ?? "",
                        Date = r["Date_Achat"] != DBNull.Value ? Convert.ToDateTime(r["Date_Achat"]) : DateTime.Now
                    });
                }

                return await Task.Run(() =>
                {
                    using (ReportHelper.PushInvoiceCulture(options?.Language))
                    {
                        if (options?.DisableLogo == true) { shop.LogoBytes = null; shop.ShowLogo = false; }
                        var doc = new PurchaseSummaryReport(items, shop,
                            () => Resources.Strings.purchase_report_title,
                            () => $"{from:dd/MM/yyyy} - {toDate:dd/MM/yyyy}",
                            isInvoiceMode: false);
                        doc.ShowInvoiceSummaryColumns = false;
                        return doc.GeneratePdf();
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("InvoiceReportApiService", $"Failed to generate purchase summary PDF: {ex.Message}", ex);
                return null;
            }
        }
    }
}
