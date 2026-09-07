using Nexus.Helpers;
using Nexus.Resources;
using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Nexus.Views;

namespace Nexus.Reports
{
    public class PurchaseReportDocument : IDocument
    {
        public List<PurchaseRow> Items { get; }
        public ShopInfo Shop { get; }

        public PurchaseReportDocument(List<PurchaseRow> items, ShopInfo shop)
        {
            Items = items;
            Shop = shop;
        }

        public void Compose(IDocumentContainer container)
        {
            using (ReportHelper.PushInvoiceCulture())
            {
                container.Page(page =>
                {
                    page.MarginLeft(20);
                    page.MarginRight(20);
                    page.MarginTop(40);
                    page.MarginBottom(40);
                    page.Size(PageSizes.A4);
                    page.DefaultTextStyle(x => x.FontSize(10).FontFamily(Fonts.Verdana));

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
            container.Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(Shop.Name.ToUpper()).FontSize(26).ExtraBold().FontColor("#2563EB");
                    c.Item().PaddingTop(5).Text(Shop.Address).FontSize(9).FontColor(Colors.Grey.Medium);
                    c.Item().Text(string.Format(Strings.report_phone_label, Shop.Phone)).FontSize(9).FontColor(Colors.Grey.Medium);
                });

                row.RelativeItem().AlignRight().Column(c =>
                {
                    c.Item().Text(Strings.report_purchase_title).FontSize(20).SemiBold().FontColor("#1E293B");
                    c.Item().PaddingTop(5).Row(r => {
                        r.RelativeItem().Text(Strings.report_invoice_ref).FontSize(9).SemiBold();
                        r.RelativeItem().AlignRight().Text(Items.FirstOrDefault()?.N_Facture ?? Strings.report_na).FontSize(9);
                    });
                    c.Item().Row(r => {
                        r.RelativeItem().Text(Strings.report_issue_date).FontSize(9).SemiBold();
                        r.RelativeItem().AlignRight().Text(DateTime.Now.ToString(Strings.report_date_format)).FontSize(9);
                    });
                });
            });
        }

        void ComposeContent(IContainer container)
        {
            container.PaddingVertical(30).Column(column =>
            {
                // Table
                var print = Nexus.Services.PrintSettingsManager.GetSettings();
                bool useBarcode = print.StockIdentifierColumn == "Barcode";
                bool showMarque = print.PrintMarque;
                bool showCategory = print.PrintCategory;
                bool showUnit = print.PrintUnit;

                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.ConstantColumn(15);   // #
                        cols.RelativeColumn(1.5f); // Identifier (Reference or Barcode)
                        cols.RelativeColumn(3f);   // Designation
                        if (showMarque) cols.RelativeColumn(1.5f); // Marque
                        if (showCategory) cols.RelativeColumn(1.5f); // Category (same width as Marque)
                        cols.ConstantColumn(80);   // Price
                        cols.ConstantColumn(60);   // Qty
                        cols.RelativeColumn(1.5f); // Total
                    });

                    table.Header(h =>
                    {
                        h.Cell().Element(HeaderStyle).Text("#");
                        if (useBarcode)
                            h.Cell().Element(HeaderStyle).Text(Strings.stock_barcode);
                        else
                            h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_ref);
                        h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_designation);
                        if (showMarque) h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_brand);
                        if (showCategory) h.Cell().Element(HeaderStyle).Text(Strings.stock_col_category);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_purchase_price);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_qty);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_total);

                        static IContainer HeaderStyle(IContainer c) => 
                            c.Background("#F8FAFC").BorderBottom(1).BorderColor("#CBD5E1").Padding(8).DefaultTextStyle(x => x.SemiBold().FontColor("#475569"));
                    });

                    foreach (var item in Items)
                    {
                        var index = Items.IndexOf(item) + 1;
                        table.Cell().Element(RowStyle).Text(index.ToString());
                        if (useBarcode)
                            table.Cell().Element(RowStyle).Text(item.Code_barres);
                        else
                            table.Cell().Element(RowStyle).Text(item.Reference);
                        table.Cell().Element(RowStyle).Column(c => {
                            c.Item().Text(item.Designation).SemiBold();
                        });
                        if (showMarque) table.Cell().Element(RowStyle).Text(item.Marque);
                        if (showCategory) table.Cell().Element(RowStyle).Text(item.Category);
                        table.Cell().Element(RowStyle).AlignRight().Text(item.Prix_Achat.ToString("N2"));
                        table.Cell().Element(RowStyle).AlignRight().Text(
                            showUnit ? UnitHelper.DisplayQuantWithUnit(item.Quant, item.Unit)
                                     : UnitHelper.FormatQuantity(item.Quant, item.Unit));
                        table.Cell().Element(RowStyle).AlignRight().Text((item.Quant * item.Prix_Achat).ToString("N2"));

                        static IContainer RowStyle(IContainer c) => 
                            c.BorderBottom(1).BorderColor("#E2E8F0").Padding(8).AlignMiddle();
                    }
                });

                // Totals
                column.Item().PaddingTop(20).Row(row =>
                {
                    row.RelativeItem().Column(c => {
                        c.Item().PaddingTop(10).Padding(10).Background("#F1F5F9").Column(col => {
                            col.Item().Text(Strings.report_terms_title).FontSize(8).SemiBold();
                            col.Item().Text(Strings.report_verify_msg).FontSize(7);
                        });
                    });

                    row.ConstantItem(200).Column(c =>
                    {
                        var grandTotal = Items.Sum(i => i.Quant * i.Prix_Achat);
                        
                        c.Item().Row(r => {
                            r.RelativeItem().Text(Strings.report_subtotal).FontSize(10);
                            r.RelativeItem().AlignRight().Text(grandTotal.ToString("N2"));
                        });
                        
                        c.Item().PaddingTop(5).BorderTop(1).BorderColor("#E2E8F0").Row(r => {
                            r.RelativeItem().Text(Strings.report_grand_total).FontSize(12).ExtraBold().FontColor("#2563EB");
                            r.RelativeItem().AlignRight().Text(grandTotal.ToString("N2")).FontSize(12).ExtraBold().FontColor("#2563EB");
                        });
                    });
                });
            });
        }

        void ComposeFooter(IContainer container)
        {
            container.PaddingTop(40).AlignCenter().Column(c => {
                c.Item().Text(x => {
                    x.Span(Strings.report_page_prefix);
                    x.CurrentPageNumber();
                    x.Span(Strings.report_page_separator);
                    x.TotalPages();
                });
                c.Item().Text(Strings.report_generated_by).FontSize(8).FontColor(Colors.Grey.Lighten1);
            });
        }
    }
}
