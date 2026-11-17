using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Nexus.Helpers;
using Nexus.Services;
using Nexus.Resources;
using System.IO;
using System.Data;
using ZXing;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Nexus.Reports
{
    public class InventoryReport : IDocument
    {
        public ShopInfo Shop { get; set; }
        public string Title => _titleFactory?.Invoke() ?? "";
        public string SubTitle => _subTitleFactory?.Invoke() ?? "";
        public List<StockReportItem> Items { get; set; }
        private readonly Func<string> _titleFactory;
        private readonly Func<string> _subTitleFactory;

        public InventoryReport(ShopInfo shop, Func<string> titleFactory, Func<string> subTitleFactory, List<StockReportItem> items)
        {
            Shop = shop;
            _titleFactory = titleFactory;
            _subTitleFactory = subTitleFactory;
            Items = items;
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
                    page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Tajawal"));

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
                col.Item().AlignCenter().PaddingBottom(5).Text(Title.ToUpper())
                    .FontSize(18).ExtraBold().FontColor("#1E3A8A");

                col.Item().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(10).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        if (!string.IsNullOrEmpty(Shop.OwnerName))
                        {
                            c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_owner).Bold().FontSize(8); r.RelativeItem().Text(Shop.OwnerName).FontSize(8); });
                        }
                        c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_summary_address).Bold().FontSize(8); r.RelativeItem().Text(Shop.Address).FontSize(8); });
                        c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_summary_phone).Bold().FontSize(8); r.RelativeItem().Text(Shop.Phone).FontSize(8); });
                        if (!string.IsNullOrEmpty(Shop.TaxId))
                            c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_nif).Bold().FontSize(8); r.RelativeItem().Text(Shop.TaxId).FontSize(8); });
                        if (!string.IsNullOrEmpty(Shop.ICE))
                            c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_ice).Bold().FontSize(8); r.RelativeItem().Text(Shop.ICE).FontSize(8); });
                        if (!string.IsNullOrEmpty(Shop.RC))
                            c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_rc).Bold().FontSize(8); r.RelativeItem().Text(Shop.RC).FontSize(8); });
                        if (!string.IsNullOrEmpty(Shop.NIS))
                            c.Item().Row(r => { r.ConstantItem(55).Text(Strings.rpt_nis).Bold().FontSize(8); r.RelativeItem().Text(Shop.NIS).FontSize(8); });
                        c.Item().PaddingTop(5).Text(SubTitle).FontSize(9).Italic().FontColor(Colors.Grey.Medium);
                    });

                    var logoContainer = ReportHelper.IsRtl
                        ? row.RelativeItem().AlignLeft()
                        : row.RelativeItem().AlignRight();
                    logoContainer.Column(c =>
                    {
                        if (Shop.LogoBytes != null)
                        {
                            c.Item().PaddingBottom(5).AlignCenter().Width(40).Height(40).Image(Shop.LogoBytes);
                        }
                        c.Item().Text(Shop.Name).FontSize(14).ExtraBold().FontColor("#1E3A8A");
                    });
                });
            });
        }

        void ComposeContent(IContainer container)
        {
            var print = Nexus.Services.PrintSettingsManager.GetSettings();
            bool useBarcode = print.StockIdentifierColumn == "Barcode";
            bool showMarque = print.PrintMarque;
            bool showCategory = print.PrintCategory;
            bool showUnit = print.PrintUnit;

            container.PaddingTop(15).Column(column =>
            {
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.ConstantColumn(useBarcode ? 70 : 80);
                        cols.RelativeColumn();
                        if (showMarque) cols.RelativeColumn();
                        if (showCategory) cols.ConstantColumn(90);
                        if (showUnit) cols.ConstantColumn(50);
                        cols.ConstantColumn(60);
                        cols.ConstantColumn(70);
                        cols.ConstantColumn(70);
                        cols.ConstantColumn(70);
                    });

                    table.Header(h =>
                    {
                        if (useBarcode)
                            h.Cell().Element(HeaderStyle).Text(Strings.stock_barcode);
                        else
                            h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_ref);
                        h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_designation);
                        if (showMarque) h.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_brand);
                        if (showCategory) h.Cell().Element(HeaderStyle).Text(Strings.stock_col_category);
                        if (showUnit) h.Cell().Element(HeaderStyle).AlignCenter().Text(Strings.stock_col_unit);
                        h.Cell().Element(HeaderStyle).AlignCenter().Text(Strings.rpt_qty);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.stock_col_purchase_price);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.stock_col_wholesale_price);
                        h.Cell().Element(HeaderStyle).AlignRight().Text(ModeStrings.RetailPriceLabel);

                        static IContainer HeaderStyle(IContainer c) =>
                            c.BorderBottom(1).PaddingBottom(5).DefaultTextStyle(x => x.SemiBold());
                    });

                    foreach (var item in Items)
                    {
                        if (useBarcode)
                            table.Cell().Element(RowStyle).Text(item.CodeBarres);
                        else
                            table.Cell().Element(RowStyle).Text(item.Reference);
                        table.Cell().Element(RowStyle).Text(item.Designation);
                        if (showMarque) table.Cell().Element(RowStyle).Text(item.Rayon);
                        if (showCategory) table.Cell().Element(RowStyle).Text(item.Category);
                        if (showUnit) table.Cell().Element(RowStyle).AlignCenter().Text(item.Unit);
                        table.Cell().Element(RowStyle).AlignCenter().Text(x => {
                            x.Span(FormatQty(item.Quant)).SemiBold().FontColor(item.IsLowStock ? Colors.Red.Medium : Colors.Black);
                        });
                        table.Cell().Element(RowStyle).AlignRight().Text(item.PrixAchat.ToString("N2"));
                        table.Cell().Element(RowStyle).AlignRight().Text(item.PrixGros.ToString("N2"));
                        table.Cell().Element(RowStyle).AlignRight().Text(item.PrixVente.ToString("N2"));

                        static IContainer RowStyle(IContainer c) =>
                            c.BorderBottom(1).BorderColor(Colors.Grey.Lighten4).PaddingVertical(4);
                    }
                });

                // Totals block below the table — appears once, not per page.
                column.Item().PaddingTop(8).BorderTop(1).BorderColor(Colors.Grey.Lighten2).Row(row =>
                {
                    if (ReportHelper.IsRtl)
                    {
                        row.RelativeItem().AlignLeft().PaddingTop(6).Text(x => {
                            x.Span(Items.Count.ToString()).SemiBold();
                            x.Span("  ").FontSize(8);
                            x.Span(Strings.rpt_total_products).FontSize(8).FontColor(Colors.Grey.Darken1);
                        });
                        row.ConstantItem(30);
                        row.RelativeItem().AlignRight().PaddingTop(6).Text(x => {
                            x.Span(FormatQty(Items.Sum(i => i.Quant))).SemiBold();
                            x.Span("  ").FontSize(8);
                            x.Span(Strings.rpt_total_label).SemiBold();
                        });
                    }
                    else
                    {
                        row.RelativeItem().AlignRight().PaddingTop(6).Text(x => {
                            x.Span(Strings.rpt_total_label).SemiBold();
                            x.Span("  ").FontSize(8);
                            x.Span(FormatQty(Items.Sum(i => i.Quant))).SemiBold();
                        });
                        row.ConstantItem(30);
                        row.RelativeItem().AlignLeft().PaddingTop(6).Text(x => {
                            x.Span(Strings.rpt_total_products).FontSize(8).FontColor(Colors.Grey.Darken1);
                            x.Span("  ").FontSize(8);
                            x.Span(Items.Count.ToString()).SemiBold();
                        });
                    }
                });
            });
        }

        void ComposeFooter(IContainer container)
        {
            container.PaddingTop(10).BorderTop(1).BorderColor(Colors.Grey.Lighten3).Row(row =>
            {
                row.RelativeItem().Text(string.Format(Strings.rpt_printed, DateTime.Now.ToString("dd/MM/yyyy HH:mm"))).FontSize(8).FontColor(Colors.Grey.Medium);
                
                if (!string.IsNullOrEmpty(Shop.Website))
                {
                    try {
                        var qrBytes = GenerateQrCode(Shop.Website);
                        row.ConstantItem(35).AlignCenter().Image(qrBytes);
                    } catch { }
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
        }

        public void GeneratePdf(string path)
        {
            Document.Create(Compose).GeneratePdf(path);
        }

        public byte[] GeneratePdfBytes()
        {
            return Document.Create(Compose).GeneratePdf();
        }

        private static byte[] GenerateQrCode(string text) => QrCodeService.GenerateQrCodePng(text, 8);

        private static string FormatQty(object? qty)
        {
            if (qty == null) return "0";
            try { return Convert.ToDecimal(qty).ToString("G29"); }
            catch { return qty.ToString() ?? "0"; }
        }
    }
}
