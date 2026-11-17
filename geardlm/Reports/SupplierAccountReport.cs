using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Nexus.Views;
using Nexus.Services;
using Nexus.Resources;
using System.Data;
using ZXing;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Nexus.Reports
{
    public class SupplierAccountReport : IDocument
    {
        public ShopInfo Shop { get; set; }
        public string Title => _titleFactory?.Invoke() ?? "";
        public string SubTitle => _subTitleFactory?.Invoke() ?? "";
        
        public List<SupplierStatementRow>? StatementRows { get; set; }
        public string? SupplierName { get; set; }
        public decimal SpecificSupplierCredit { get; set; }
        public decimal TotalGlobalCredit { get; set; }
        
        public List<SupplierSummaryItem>? SummaryItems { get; set; }

        public bool IsStatementMode => !string.IsNullOrEmpty(SupplierName);

        private readonly Func<string> _titleFactory;
        private readonly Func<string> _subTitleFactory;

        public SupplierAccountReport(ShopInfo shop, Func<string> titleFactory, Func<string> subTitleFactory)
        {
            Shop = shop;
            _titleFactory = titleFactory;
            _subTitleFactory = subTitleFactory;
        }

        public void Compose(IDocumentContainer container)
        {
            using (ReportHelper.PushInvoiceCulture())
            {
                container.Page(page =>
                {
                    page.Margin(40);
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
                col.Item().AlignCenter().PaddingBottom(5).Text(Title.ToUpper())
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
                        
                        if (!IsStatementMode)
                        {
                             // Hide SubTitle for Summary Snapshot if preferred, or keep it as generic info
                             // c.Item().PaddingTop(5).Text(SubTitle).FontSize(8).Italic().FontColor(Colors.Grey.Medium);
                        }
                        else
                        {
                             c.Item().PaddingTop(5).Text(SubTitle).FontSize(8).Italic().FontColor(Colors.Grey.Medium);
                        }
                        
                        if (IsStatementMode && !string.IsNullOrEmpty(SupplierName))
                        {
                            c.Item().PaddingTop(5).Text(x => {
                                x.Span(Strings.rpt_ticket_supplier).Bold();
                                x.Span(SupplierName);
                            });
                        }
                    });

                    var logoContainer = ReportHelper.IsRtl ? row.RelativeItem().AlignLeft() : row.RelativeItem().AlignRight(); logoContainer.Column(c =>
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
            container.PaddingTop(20).Column(column =>
            {
                if (IsStatementMode)
                    ComposePaymentTable(column);
                else
                    ComposeSummaryTable(column);
            });
        }

        private void ComposePaymentTable(ColumnDescriptor column)
        {
            var items = SummaryItems ?? new List<SupplierSummaryItem>();
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.ConstantColumn(100);  // Date
                    cols.ConstantColumn(120);  // Versement
                    cols.RelativeColumn();     // Notes
                });

                table.Header(h =>
                {
                    h.Cell().Element(HeaderStyle).Text(Strings.settings_col_date_time);
                    h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.supplier_col_versement);
                    h.Cell().Element(HeaderStyle).PaddingLeft(10).Text(Strings.supplier_dialog_notes_section);

                    static IContainer HeaderStyle(IContainer c) => 
                        c.BorderBottom(1).PaddingBottom(5).DefaultTextStyle(x => x.SemiBold());
                });

                foreach (var item in items)
                {
                    table.Cell().Element(RowStyle).Text(item.Date.ToString("dd/MM/yyyy HH:mm"));
                    table.Cell().Element(RowStyle).AlignRight().Text(item.Versement.ToString("N2"));
                    table.Cell().Element(RowStyle).PaddingLeft(10).Text(item.Notes);

                    static IContainer RowStyle(IContainer c) => 
                        c.BorderBottom(1).BorderColor(Colors.Grey.Lighten4).PaddingVertical(6);
                }
            });

            var tC = ReportHelper.IsRtl ? column.Item().AlignLeft().PaddingTop(10) : column.Item().AlignRight().PaddingTop(10); tC.Column(c =>
            {
                var totalPaid = items.Sum(i => i.Versement);
                c.Item().Text(x =>
                {
                    x.Span(Strings.supplier_col_credit + ": ").FontSize(10);
                    x.Span(SpecificSupplierCredit.ToString("N2"));
                });
                c.Item().Text(x =>
                {
                    x.Span(Strings.supplier_report_col_total_payments + ": ").FontSize(10);
                    x.Span(totalPaid.ToString("N2"));
                });
                c.Item().PaddingTop(5).BorderTop(1).Text(x =>
                {
                    x.Span(Strings.supplier_col_reste + ": ").SemiBold().FontSize(11);
                    x.Span((SpecificSupplierCredit - totalPaid).ToString("N2")).SemiBold().FontSize(12).FontColor("#EF4444");
                });
            });
        }

        private void ComposeSummaryTable(ColumnDescriptor column)
        {
            var items = SummaryItems ?? new List<SupplierSummaryItem>();
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.RelativeColumn(3f);   // Name
                    cols.ConstantColumn(100);  // Credit
                    cols.ConstantColumn(100);  // Versement
                    cols.ConstantColumn(100);  // Balance (as Le Reste)
                });

                table.Header(h =>
                {
                    h.Cell().Element(HeaderStyle).Text(Strings.supplier_report_col_supplier);
                    h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.supplier_col_credit);
                    h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.supplier_col_versement);
                    h.Cell().Element(HeaderStyle).AlignRight().Text(Strings.supplier_col_reste);

                    static IContainer HeaderStyle(IContainer c) => 
                        c.BorderBottom(1).PaddingBottom(5).DefaultTextStyle(x => x.SemiBold());
                });
                foreach (var item in items)
                {
                    table.Cell().Element(RowStyle).Text(item.Name);
                    table.Cell().Element(RowStyle).AlignRight().Text(item.Credit.ToString("N2"));
                    table.Cell().Element(RowStyle).AlignRight().Text(item.Versement.ToString("N2"));
                    table.Cell().Element(RowStyle).AlignRight().Text((item.Credit - item.Versement).ToString("N2"));

                    static IContainer RowStyle(IContainer c) => 
                        c.BorderBottom(1).BorderColor(Colors.Grey.Lighten4).PaddingVertical(6);
                }
            });

            var tC = ReportHelper.IsRtl ? column.Item().AlignLeft().PaddingTop(10) : column.Item().AlignRight().PaddingTop(10); tC.Column(c =>
            {
                var totalCredit = items.Sum(i => i.Credit);
                var totalPaid = items.Sum(i => i.Versement);
                var totalBalance = totalCredit - totalPaid;

                c.Item().Text(x =>
                {
                    x.Span(Strings.supplier_report_total_debt + ": ").FontSize(10);
                    x.Span(totalCredit.ToString("N2"));
                });
                c.Item().Text(x =>
                {
                    x.Span(Strings.supplier_report_col_total_payments + ": ").FontSize(10);
                    x.Span(totalPaid.ToString("N2"));
                });
                c.Item().PaddingTop(5).BorderTop(1).Text(x =>
                {
                    x.Span(Strings.supplier_col_reste + ": ").SemiBold().FontSize(11);
                    x.Span(totalBalance.ToString("N2")).SemiBold().FontSize(12).FontColor("#EF4444");
                });
            });
        }

        void ComposeFooter(IContainer container)
        {
            container.PaddingTop(10).BorderTop(1).BorderColor(Colors.Grey.Lighten3).Row(row =>
            {
                row.RelativeItem().Column(c => {
                    c.Item().Text(string.Format(Strings.rpt_printed, DateTime.Now.ToString("dd/MM/yyyy HH:mm"))).FontSize(8).FontColor(Colors.Grey.Medium);
                });
                
                if (!string.IsNullOrEmpty(Shop.Website))
                {
                    try {
                        var qrBytes = GenerateQrCode(Shop.Website);
                        row.ConstantItem(40).AlignCenter().Image(qrBytes);
                    } catch { }
                }

                var pC = ReportHelper.IsRtl ? row.RelativeItem().AlignLeft() : row.RelativeItem().AlignRight(); pC.Text(x => {
                    x.Span(Strings.rpt_summary_page);
                    x.CurrentPageNumber();
                });
            });
        }

        private static byte[] GenerateQrCode(string text) => QrCodeService.GenerateQrCodePng(text, 10);
    }
}

