using Nexus.Helpers;
using Nexus.Services;
using Nexus.Resources;
using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Nexus.Views;
using System.Data;
using ZXing;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Nexus.Reports
{
    public class WholesaleSummaryReport : IDocument
    {
        public List<WholesaleSaleItem> Items { get; }
        public ShopInfo Shop { get; set; }
        public string ReportTitle => _titleFactory?.Invoke() ?? "";
        public string SubTitle => _subTitleFactory?.Invoke() ?? "";
        public bool IsInvoiceMode { get; set; }
        public bool ShowClientInfo { get; set; } = true;
        public bool ShowInvoiceSummaryColumns { get; set; } = true;
        public bool ShowDebtSummary { get; set; }
        // TVA display: the two TVA columns are independent. The footer HT/TVA
        // amounts and the TTC total are driven by SaleTotalTtc only (they describe
        // the total, not the columns).
        public bool ShowPriceHtColumn { get; set; }
        public bool ShowTvaRateColumn { get; set; }
        public bool SaleTotalTtc { get; set; }

        private readonly Func<string> _titleFactory;
        private readonly Func<string> _subTitleFactory;

        public WholesaleSummaryReport(List<WholesaleSaleItem> items, ShopInfo shop, Func<string> titleFactory, Func<string> subTitleFactory, bool isInvoiceMode = false)
        {
            Items = items;
            Shop = shop;
            _titleFactory = titleFactory;
            _subTitleFactory = subTitleFactory;
            IsInvoiceMode = isInvoiceMode;
        }

        public void Compose(IDocumentContainer container)
        {
            using (ReportHelper.PushInvoiceCulture())
            {
                container.Page(page =>
                {
                    // Slim the left/right margins so the item table gets more width.
                    page.MarginLeft(20);
                    page.MarginRight(20);
                    page.MarginTop(40);
                    page.MarginBottom(40);
                    page.Size(PageSizes.A4);
                    page.DefaultTextStyle(x => x.FontSize(9).FontFamily("Tajawal"));

                    if (ReportHelper.IsRtl)
                    {
                        page.Header().ContentFromRightToLeft().Element(ComposeHeader);
                        page.Content().ContentFromRightToLeft().Element(ComposeContent);
                        page.Footer().ContentFromRightToLeft().Element(ComposeFooter);
                    }
                    else
                    {
                        page.Header().Element(ComposeHeader);
                        page.Content().Element(ComposeContent);
                        page.Footer().Element(ComposeFooter);
                    }
                });
            }
        }

        void ComposeHeader(IContainer container)
        {
            container.Column(col =>
            {
                col.Item().AlignCenter().PaddingBottom(5).Text(ReportTitle.ToUpper())
                    .FontSize(18).ExtraBold().FontColor("#1E3A8A");

                col.Item().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(10).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        if (!string.IsNullOrEmpty(Shop.OwnerName))
                        {
                            c.Item().Row(r => {
                               r.ConstantItem(50).Text(Strings.rpt_owner).Bold().FontSize(8);
                               r.RelativeItem().Text(Shop.OwnerName).FontSize(8);
                            });
                        }
                        c.Item().Row(r => {
                           r.ConstantItem(50).Text(Strings.rpt_summary_address).Bold().FontSize(8);
                           r.RelativeItem().Text(Shop.Address).FontSize(8);
                        });
                        c.Item().Row(r => {
                           r.ConstantItem(50).Text(Strings.rpt_summary_phone).Bold().FontSize(8);
                           r.RelativeItem().Text(Shop.Phone).FontSize(8);
                        });
                        if (!string.IsNullOrEmpty(Shop.Email))
                        {
                            c.Item().Row(r => {
                                r.ConstantItem(50).Text(Strings.rpt_summary_email).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.Email).FontSize(8);
                            });
                        }
                        {
                            var ps = PrintSettingsManager.GetSettings();
                            if (ps.ShowShopICE && !string.IsNullOrEmpty(Shop.ICE))
                            {
                                c.Item().Row(r => {
                                    r.ConstantItem(50).Text(Strings.rpt_ice).Bold().FontSize(8);
                                    r.RelativeItem().Text(Shop.ICE).FontSize(8);
                                });
                            }
                            if (ps.ShowShopRC && !string.IsNullOrEmpty(Shop.RC))
                            {
                                c.Item().Row(r => {
                                    r.ConstantItem(50).Text(Strings.rpt_rc).Bold().FontSize(8);
                                    r.RelativeItem().Text(Shop.RC).FontSize(8);
                                });
                            }
                            if (ps.ShowShopNIS && !string.IsNullOrEmpty(Shop.NIS))
                            {
                                c.Item().Row(r => {
                                    r.ConstantItem(50).Text(Strings.rpt_nis).Bold().FontSize(8);
                                    r.RelativeItem().Text(Shop.NIS).FontSize(8);
                                });
                            }
                        }
                        if (PrintSettingsManager.GetSettings().ShowShopNIF && !string.IsNullOrEmpty(Shop.TaxId))
                        {
                            c.Item().Row(r => {
                                r.ConstantItem(50).Text(Strings.rpt_nif).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.TaxId).FontSize(8);
                            });
                        }
                        
                        c.Item().PaddingTop(5).Text(SubTitle).FontSize(8).Italic().FontColor(Colors.Grey.Medium);
                    });

                    var logoContainer = ReportHelper.IsRtl
                        ? row.RelativeItem().AlignLeft()
                        : row.RelativeItem().AlignRight();
                    logoContainer.Column(c =>
                    {
                        if (Shop.LogoBytes != null)
                        {
                            c.Item().PaddingBottom(5).AlignCenter().Width(45).Height(45)
                             .Image(Shop.LogoBytes);
                        }
                        c.Item().Text(Shop.Name).FontSize(14).ExtraBold().FontColor("#1E3A8A");
                    });
                });
            });
        }

        void ComposeContent(IContainer container)
        {
            container.PaddingTop(15).Column(column =>
            {
                if (IsInvoiceMode && Items.Any())
                {
                    var first = Items.First();
                    column.Item().PaddingBottom(10).BorderBottom(1).BorderColor(Colors.Grey.Lighten2).Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_summary_invoice_no).Bold();
                                x.Span(first.InvoiceNo).FontColor(Colors.Black);
                            });
                            if (ShowClientInfo)
                            {
                                c.Item().Text(x =>
                                {
                                    x.Span(Strings.rpt_ticket_client).Bold();
                                    x.Span(first.Client);
                                    if (PrintSettingsManager.GetSettings().ShowClientNIF && !string.IsNullOrEmpty(first.NIF))
                                    {
                                        x.Span("  |  ").FontColor(Colors.Grey.Medium);
                                        x.Span(Strings.rpt_nif).Bold();
                                        x.Span(first.NIF);
                                    }
                                });
                                if (PrintSettingsManager.GetSettings().ShowClientICE && !string.IsNullOrEmpty(first.ClientICE))
                                    c.Item().Text(x => { x.Span(Strings.rpt_ice).Bold(); x.Span(first.ClientICE); });
                                if (PrintSettingsManager.GetSettings().ShowClientRC && !string.IsNullOrEmpty(first.ClientRC))
                                    c.Item().Text(x => { x.Span(Strings.rpt_rc).Bold(); x.Span(first.ClientRC); });
                                if (PrintSettingsManager.GetSettings().ShowClientNIS && !string.IsNullOrEmpty(first.ClientNIS))
                                    c.Item().Text(x => { x.Span(Strings.rpt_nis).Bold(); x.Span(first.ClientNIS); });
                            }
                        });
                        var dateContainer = ReportHelper.IsRtl
                            ? row.RelativeItem().AlignLeft()
                            : row.RelativeItem().AlignRight();
                        dateContainer.Column(c =>
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_summary_datetime).Bold();
                                x.Span(first.Date.ToString("dd/MM/yyyy HH:mm"));
                            });
                        });
                    });
                }

                // Legend for client codes (summary mode only)
                Dictionary<string, int>? clientMap = null;
                if (!IsInvoiceMode && ShowInvoiceSummaryColumns && Items.Any())
                {
                    clientMap = Items
                        .Select(i => i.Client)
                        .Distinct()
                        .Select((name, idx) => new { name, idx })
                        .ToDictionary(x => x.name, x => x.idx + 1);

                    column.Item().PaddingBottom(8).Border(1).BorderColor("#E2E8F0").Padding(8).Column(legend =>
                    {
                        foreach (var kv in clientMap)
                        {
                            var idx = kv.Value;
                            var name = kv.Key;
                            legend.Item().Text(x =>
                            {
                                x.Span($"{idx}").SemiBold().FontSize(8).FontColor("#2563EB");
                                x.Span($" = {name}").FontSize(8);
                            });
                        }
                    });
                }

                var print = Nexus.Services.PrintSettingsManager.GetSettings();
                bool useBarcode = print.StockIdentifierColumn == "Barcode";
                bool showMarque = print.PrintMarque;
                bool showCategory = print.PrintCategory;
                bool showUnit = print.PrintUnit;
                bool showDiscountCols = IsInvoiceMode && Items.Any(i => i.DiscountPercent > 0m);
                decimal totalSavings = IsInvoiceMode ? Items.Sum(i => i.Savings) : 0m;

                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.ConstantColumn(15);   // #
                        if (!IsInvoiceMode && ShowInvoiceSummaryColumns)
                        {
                            cols.ConstantColumn(70);   // Inv #
                            cols.ConstantColumn(28);   // Client code
                        }
                        else if (!IsInvoiceMode)
                        {
                            cols.ConstantColumn(80);   // Date
                        }
                        // Identifier: Reference or Barcode (one of the two).
                        cols.RelativeColumn(1f);
                        // Designation: always printed, takes the widest share.
                        cols.RelativeColumn(3f);
                        // Optional columns: Marque / Category (same width).
                        if (showMarque) cols.RelativeColumn(1f);
                        if (showCategory) cols.RelativeColumn(1f);
                        // TVA columns (invoice mode only) - printed just before the unit price.
                        if (IsInvoiceMode && ShowPriceHtColumn) cols.ConstantColumn(75);
                        if (IsInvoiceMode && ShowTvaRateColumn) cols.ConstantColumn(45);
                        if (showDiscountCols)
                        {
                            cols.ConstantColumn(68);
                            cols.ConstantColumn(46);
                        }
                        // Always printed: Price, Qty, Total.
                        cols.ConstantColumn(80);
                        cols.ConstantColumn(60);
                        cols.ConstantColumn(90);
                    });

                    table.Header(h =>
                    {
                        h.Cell().Element(HeaderStyle).Text("#");
                        if (!IsInvoiceMode && ShowInvoiceSummaryColumns) h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_inv_col);
                        if (!IsInvoiceMode && ShowInvoiceSummaryColumns) h.Cell().Element(HeaderStyle).Text(Strings.rpt_ticket_client);
                        if (!IsInvoiceMode && !ShowInvoiceSummaryColumns) h.Cell().Element(HeaderStyle).Text(Strings.purchase_report_col_date);
                        if (useBarcode)
                            h.Cell().Element(HeaderStyle).Text(Strings.stock_barcode);
                        else
                            h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_ref);
                        h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_designation);
                        if (showMarque) h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_brand);
                        if (showCategory) h.Cell().Element(HeaderStyle).Text(Strings.stock_col_category);
                        if (IsInvoiceMode && ShowPriceHtColumn) h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_price_ht);
                        if (IsInvoiceMode && ShowTvaRateColumn) h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_tva_rate);
                        if (showDiscountCols)
                        {
                            h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_orig_price);
                            h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_discount_pct);
                        }
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_unit_price);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_qty);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_total);

                        static IContainer HeaderStyle(IContainer c) => 
                            c.BorderBottom(1).PaddingBottom(5).DefaultTextStyle(x => x.SemiBold());
                    });

                    foreach (var item in Items)
                    {
                        var index = Items.IndexOf(item) + 1;
                        table.Cell().Element(RowStyle).Text(index.ToString());
                        if (!IsInvoiceMode && ShowInvoiceSummaryColumns) table.Cell().Element(RowStyle).Text(item.InvoiceNo);
                        if (!IsInvoiceMode && ShowInvoiceSummaryColumns) table.Cell().Element(RowStyle).Text((clientMap?.GetValueOrDefault(item.Client) ?? 0).ToString());
                        if (!IsInvoiceMode && !ShowInvoiceSummaryColumns) table.Cell().Element(RowStyle).Text(item.Date.ToString("dd/MM/yyyy"));
                        if (useBarcode)
                            table.Cell().Element(RowStyle).Text(item.CodeBarres);
                        else
                            table.Cell().Element(RowStyle).Text(item.Reference);
                        table.Cell().Element(RowStyle).Text(item.Designation);
                        if (showMarque) table.Cell().Element(RowStyle).Text(item.Marque);
                        if (showCategory) table.Cell().Element(RowStyle).Text(item.Category);
                        if (IsInvoiceMode && ShowPriceHtColumn) table.Cell().Element(RowStyle).AlignRight().Text(item.PriceHT.ToString("N2"));
                        if (IsInvoiceMode && ShowTvaRateColumn) table.Cell().Element(RowStyle).AlignRight().Text(item.TvaRate.ToString("0.##"));
                        if (showDiscountCols)
                        {
                            if (item.DiscountPercent > 0m)
                            {
                                decimal orig = item.OriginalPrice > 0m ? item.OriginalPrice : item.Price;
                                table.Cell().Element(RowStyle).AlignRight().Text(orig.ToString("N2")).FontColor("#64748B");
                                table.Cell().Element(RowStyle).AlignRight().Text($"-{item.DiscountPercent:0.##}%").SemiBold().FontColor("#EA580C");
                            }
                            else
                            {
                                table.Cell().Element(RowStyle).AlignRight().Text("-").FontColor("#94A3B8");
                                table.Cell().Element(RowStyle).AlignRight().Text("-").FontColor("#94A3B8");
                            }
                        }
                        table.Cell().Element(RowStyle).AlignRight().Text(item.Price.ToString("N2"));
                        table.Cell().Element(RowStyle).AlignRight().Text(
                            showUnit ? UnitHelper.DisplayQuantWithUnit(item.Qty, item.Unit)
                                     : UnitHelper.FormatQuantity(item.Qty, item.Unit));
                        table.Cell().Element(RowStyle).AlignRight().Text(item.Total.ToString("N2"));

                        static IContainer RowStyle(IContainer c) => 
                            c.BorderBottom(1).BorderColor(Colors.Grey.Lighten4).PaddingVertical(3);
                    }
                });

                var totalBlock = ReportHelper.IsRtl
                    ? column.Item().AlignLeft().PaddingTop(10)
                    : column.Item().AlignRight().PaddingTop(10);
                totalBlock.Column(block =>
                {
                    if (totalSavings > 0m)
                    {
                        block.Item().PaddingBottom(4).Text(string.Format(Strings.solde_savings_fmt, totalSavings))
                            .SemiBold().FontSize(9.5f).FontColor("#059669");
                    }
                    if (SaleTotalTtc)
                    {
                        // The HT / TVA amounts support the TTC total, so they follow
                        // the "show total including tax" setting, not the column toggles.
                        block.Item().PaddingBottom(4).Text(x =>
                        {
                            x.Span(Strings.rpt_montant_ht).SemiBold().FontSize(10);
                            x.Span(Items.Sum(i => i.MontantHT).ToString("N2")).FontSize(10);
                        });
                        block.Item().PaddingBottom(4).Text(x =>
                        {
                            x.Span(Strings.rpt_montant_tva).SemiBold().FontSize(10);
                            x.Span(Items.Sum(i => i.MontantTVA).ToString("N2")).FontSize(10);
                        });
                        block.Item().Text(x =>
                        {
                            x.Span(Strings.rpt_total_ttc).SemiBold();
                            x.Span(Items.Sum(i => i.MontantTTC).ToString("N2")).SemiBold().FontSize(12).FontColor("#1E3A8A");
                        });
                    }
                    else
                    {
                        block.Item().Text(x =>
                        {
                            x.Span(Strings.rpt_summary_total_general).SemiBold();
                            x.Span(Items.Sum(i => i.Total).ToString("N2")).SemiBold().FontSize(12).FontColor("#1E3A8A");
                        });
                    }
                });

                if (IsInvoiceMode && ShowDebtSummary && Items.Any())
                {
                    var first = Items.First();
                    ReportHelper.ComposeDebtBlock(column.Item(), first.AncienCredit, first.CreditApres, first.MontantPaye, first.MontantRestant);
                }
            });
        }

        void ComposeFooter(IContainer container)
        {
            container.PaddingTop(10).BorderTop(1).BorderColor(Colors.Grey.Lighten3).Column(col =>
            {
                if (!string.IsNullOrEmpty(Shop.FooterText))
                {
                    col.Item().PaddingBottom(5).AlignCenter().Text(Shop.FooterText).FontSize(8).Italic().FontColor(Colors.Grey.Medium);
                }

                col.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(string.Format(Strings.rpt_printed, DateTime.Now.ToString("dd/MM/yyyy HH:mm"))).FontSize(8).FontColor(Colors.Grey.Medium);
                    });

                    if (!string.IsNullOrEmpty(Shop.Website))
                    {
                        try
                        {
                            var qrBytes = GenerateQrCode(Shop.Website);
                            row.ConstantItem(40).AlignCenter().Image(qrBytes);
                        }
                        catch { }
                    }

                    var pageContainer = ReportHelper.IsRtl
                        ? row.RelativeItem().AlignLeft()
                        : row.RelativeItem().AlignRight();
                    pageContainer.Text(x =>
                    {
                        x.Span(Strings.rpt_summary_page);
                        x.CurrentPageNumber();
                    });
                });
            });
        }

        private static byte[] GenerateQrCode(string text) => QrCodeService.GenerateQrCodePng(text, 10);

        public void GeneratePdf(string path)
        {
            Document.Create(Compose).GeneratePdf(path);
        }

        public byte[] GeneratePdfBytes()
        {
            return Document.Create(Compose).GeneratePdf();
        }

        static IContainer HeaderStyle(IContainer c) => 
            c.BorderBottom(1).PaddingBottom(5).DefaultTextStyle(x => x.SemiBold());
    }
}
