using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Nexus.Helpers;
using Nexus.Models;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Reports
{
    public class SupplierOrderReport : IDocument
    {
        public ShopInfo Shop { get; set; }
        public string OrderNo { get; set; } = "";
        public DateTime OrderDate { get; set; } = DateTime.Now;
        public string SupplierName { get; set; } = "";
        public string SupplierPhone { get; set; } = "";
        public string SupplierEmail { get; set; } = "";
        public string SupplierNIF { get; set; } = "";
        public string SupplierICE { get; set; } = "";
        public string SupplierRC { get; set; } = "";
        public string SupplierNIS { get; set; } = "";
        public string SupplierAddress { get; set; } = "";
        public string Notes { get; set; } = "";
        public bool HidePrices { get; set; } = false;
        public string Language { get; set; } = "";
        public List<SupplierOrderItem> Items { get; set; } = new();

        public SupplierOrderReport(ShopInfo shop)
        {
            Shop = shop;
        }

        private bool EffectiveRtl =>
            !string.IsNullOrEmpty(Language)
                ? string.Equals(Language, "ar", StringComparison.OrdinalIgnoreCase)
                : ReportHelper.IsRtl;

        public void Compose(IDocumentContainer container)
        {
            using (ReportHelper.PushInvoiceCulture(Language))
            {
                bool isRtl = EffectiveRtl;
                container.Page(page =>
                {
                    page.MarginLeft(25);
                    page.MarginRight(25);
                    page.MarginTop(30);
                    page.MarginBottom(30);
                    page.Size(PageSizes.A4);
                    page.DefaultTextStyle(x => x.FontSize(9).FontFamily("Tajawal"));

                    if (isRtl)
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

        private void ComposeHeader(IContainer container)
        {
            var ps = PrintSettingsManager.GetSettings();

            container.Column(col =>
            {
                col.Item().AlignCenter().PaddingBottom(4).Text(Strings.supplier_order_title.ToUpper())
                    .FontSize(18).ExtraBold().FontColor("#1E3A8A");

                col.Item().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(8).Row(row =>
                {
                    // Shop details
                    row.RelativeItem(3).Column(c =>
                    {
                        if (!string.IsNullOrWhiteSpace(Shop.Address))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_summary_address).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.Address).FontSize(8);
                            });
                        }
                        if (!string.IsNullOrWhiteSpace(Shop.Phone))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_ticket_tel).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.Phone).FontSize(8);
                            });
                        }
                        if (ps.ShowShopNIF && !string.IsNullOrWhiteSpace(Shop.TaxId))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_nif).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.TaxId).FontSize(8);
                            });
                        }
                        if (ps.ShowShopICE && !string.IsNullOrWhiteSpace(Shop.ICE))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_ice).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.ICE).FontSize(8);
                            });
                        }
                        if (ps.ShowShopRC && !string.IsNullOrWhiteSpace(Shop.RC))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_rc).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.RC).FontSize(8);
                            });
                        }
                        if (ps.ShowShopNIS && !string.IsNullOrWhiteSpace(Shop.NIS))
                        {
                            c.Item().Row(r =>
                            {
                                r.ConstantItem(50).Text(Strings.rpt_nis).Bold().FontSize(8);
                                r.RelativeItem().Text(Shop.NIS).FontSize(8);
                            });
                        }
                    });

                    // Shop Name & Logo
                    var logoContainer = EffectiveRtl ? row.RelativeItem(2).AlignLeft() : row.RelativeItem(2).AlignRight();
                    logoContainer.Column(c =>
                    {
                        if (!ps.DisableLogo && Shop.LogoBytes != null && Shop.LogoBytes.Length > 0)
                        {
                            c.Item().PaddingBottom(4).AlignCenter().Width(45).Height(45)
                             .Image(Shop.LogoBytes);
                        }
                        c.Item().Text(Shop.Name).FontSize(13).ExtraBold().FontColor("#1E3A8A");
                    });
                });

                // Order metadata + Supplier Box
                col.Item().PaddingVertical(8).Row(infoRow =>
                {
                    // Order Info
                    infoRow.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten3).Background(Colors.Grey.Lighten5).Padding(8).Column(c =>
                    {
                        c.Item().Text(x =>
                        {
                            x.Span(Strings.supplier_order_btn + ": ").Bold();
                            x.Span("#" + OrderNo).Bold().FontColor("#2563EB");
                        });
                        c.Item().Text(x =>
                        {
                            x.Span(Strings.rpt_date + ": ");
                            x.Span(OrderDate.ToString("dd/MM/yyyy HH:mm"));
                        });
                    });

                    infoRow.ConstantItem(12);

                    // Supplier Info
                    infoRow.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten3).Background(Colors.Grey.Lighten5).Padding(8).Column(c =>
                    {
                        c.Item().Text(x =>
                        {
                            x.Span(Strings.supplier_report_col_supplier + ": ").Bold();
                            x.Span(SupplierName).Bold().FontColor("#1E3A8A");
                        });
                        if (!string.IsNullOrWhiteSpace(SupplierPhone))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.supplier_dialog_phone + ": ");
                                x.Span(SupplierPhone);
                            });
                        }
                        if (!string.IsNullOrWhiteSpace(SupplierEmail))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.supplier_dialog_email + ": ");
                                x.Span(SupplierEmail);
                            });
                        }
                        if (ps.ShowSuppNIF && !string.IsNullOrWhiteSpace(SupplierNIF))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_nif + ": ");
                                x.Span(SupplierNIF);
                            });
                        }
                        if (ps.ShowSuppICE && !string.IsNullOrWhiteSpace(SupplierICE))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_ice + ": ");
                                x.Span(SupplierICE);
                            });
                        }
                        if (ps.ShowSuppRC && !string.IsNullOrWhiteSpace(SupplierRC))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_rc + ": ");
                                x.Span(SupplierRC);
                            });
                        }
                        if (ps.ShowSuppNIS && !string.IsNullOrWhiteSpace(SupplierNIS))
                        {
                            c.Item().Text(x =>
                            {
                                x.Span(Strings.rpt_nis + ": ");
                                x.Span(SupplierNIS);
                            });
                        }
                    });
                });
            });
        }

        private void ComposeContent(IContainer container)
        {
            var ps = PrintSettingsManager.GetSettings();
            bool useBarcode = ps.StockIdentifierColumn == "Barcode" || ps.StockIdentifierColumn == "CodeBarres";
            bool showMarque = ps.PrintMarque;
            bool showCategory = ps.PrintCategory;
            bool showUnit = ps.PrintUnit;
            bool showPrices = !HidePrices;

            container.Column(col =>
            {
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.ConstantColumn(24);  // N°
                        columns.RelativeColumn(1.8f); // Code / Ref
                        columns.RelativeColumn(3.5f); // Designation
                        if (showMarque) columns.RelativeColumn(1.5f); // Marque
                        if (showCategory) columns.RelativeColumn(1.5f); // Category
                        columns.ConstantColumn(52);  // Stock Actuel
                        columns.ConstantColumn(62);  // Qté Commandée
                        if (showUnit) columns.ConstantColumn(36); // Unit
                        if (showPrices) columns.ConstantColumn(75);  // Prix Estimé
                        if (showPrices) columns.ConstantColumn(80);  // Total
                    });

                    table.Header(header =>
                    {
                        header.Cell().Element(HeaderStyle).Text("N°");
                        header.Cell().Element(HeaderStyle).Text(useBarcode ? Strings.stock_barcode : Strings.rpt_summary_col_ref);
                        header.Cell().Element(HeaderStyle).Text(Strings.rpt_summary_col_designation);
                        if (showMarque) header.Cell().Element(HeaderStyle).Text(Strings.stock_col_brand);
                        if (showCategory) header.Cell().Element(HeaderStyle).Text(Strings.stock_col_category);
                        header.Cell().Element(HeaderStyle).AlignCenter().Text(Strings.supplier_order_col_current_stock);
                        header.Cell().Element(HeaderStyle).AlignCenter().Text(Strings.supplier_order_qty_to_order);
                        if (showUnit) header.Cell().Element(HeaderStyle).AlignCenter().Text(Strings.stock_col_unit);
                        if (showPrices) header.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_purchase_price);
                        if (showPrices) header.Cell().Element(HeaderStyle).AlignRight().Text(Strings.rpt_total);
                    });

                    for (int i = 0; i < Items.Count; i++)
                    {
                        var itm = Items[i];
                        string codeOrRef = useBarcode
                            ? (!string.IsNullOrWhiteSpace(itm.CodeBarres) ? itm.CodeBarres : itm.Reference)
                            : (!string.IsNullOrWhiteSpace(itm.Reference) ? itm.Reference : itm.CodeBarres);

                        table.Cell().Element(RowStyle).Text((i + 1).ToString());
                        table.Cell().Element(RowStyle).Text(codeOrRef);
                        table.Cell().Element(RowStyle).Text(itm.Designation);
                        if (showMarque) table.Cell().Element(RowStyle).Text(itm.Marque ?? "");
                        if (showCategory) table.Cell().Element(RowStyle).Text(itm.Category ?? "");
                        table.Cell().Element(RowStyle).AlignCenter().Text(UnitHelper.FormatQuantity(itm.CurrentStock, itm.Unit));
                        table.Cell().Element(RowStyle).AlignCenter().Text(UnitHelper.DisplayQuantWithUnit(itm.OrderQty, itm.Unit)).Bold();
                        if (showUnit) table.Cell().Element(RowStyle).AlignCenter().Text(itm.UnitDisplay);
                        if (showPrices) table.Cell().Element(RowStyle).AlignRight().Text(itm.UnitPrice > 0 ? itm.UnitPrice.ToString("N2") : "-");
                        if (showPrices) table.Cell().Element(RowStyle).AlignRight().Text(itm.TotalEstimated > 0 ? itm.TotalEstimated.ToString("N2") : "-");
                    }
                });

                // Summary Block
                col.Item().PaddingTop(10).Row(summaryRow =>
                {
                    if (!string.IsNullOrWhiteSpace(Notes))
                    {
                        summaryRow.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten3).Padding(6).Column(nc =>
                        {
                            nc.Item().Text(Strings.rpt_notes).Bold().FontSize(8);
                            nc.Item().Text(Notes).FontSize(8).Italic();
                        });
                    }
                    else
                    {
                        summaryRow.RelativeItem();
                    }

                    var totalContainer = EffectiveRtl ? summaryRow.RelativeItem().AlignLeft() : summaryRow.RelativeItem().AlignRight();
                    totalContainer.Column(tc =>
                    {
                        tc.Item().Text(x =>
                        {
                            x.Span(string.Format(Strings.supplier_order_items_count, Items.Count) + "   |   ").FontSize(9);
                            x.Span(Strings.rpt_total_qty + ": ").FontSize(9);
                            x.Span(Items.Sum(x => x.OrderQty).ToString("N0")).Bold().FontSize(9);
                        });

                        if (showPrices)
                        {
                            decimal totalEstimated = Items.Sum(x => x.TotalEstimated);
                            if (totalEstimated > 0)
                            {
                                tc.Item().PaddingTop(4).BorderTop(1).BorderColor(Colors.Grey.Lighten2).Text(x =>
                                {
                                    x.Span(Strings.supplier_order_total_estimated + ": ").SemiBold().FontSize(11);
                                    x.Span(totalEstimated.ToString("N2") + " DA").ExtraBold().FontSize(12).FontColor("#1E3A8A");
                                });
                            }
                        }
                        else
                        {
                            tc.Item().PaddingTop(4).Text(Strings.supplier_order_qty_only_badge).FontSize(8.5f).FontColor("#64748B").Italic();
                        }
                    });
                });
            });
        }

        private void ComposeFooter(IContainer container)
        {
            container.PaddingTop(10).BorderTop(1).BorderColor(Colors.Grey.Lighten3).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(string.Format(Strings.rpt_printed, DateTime.Now.ToString("dd/MM/yyyy HH:mm"))).FontSize(8).FontColor(Colors.Grey.Medium);
                });

                if (!string.IsNullOrEmpty(Shop.Website))
                {
                    try
                    {
                        var qrBytes = QrCodeService.GenerateQrCodePng(Shop.Website, 10);
                        row.ConstantItem(35).AlignCenter().Image(qrBytes);
                    }
                    catch { }
                }

                var pageContainer = EffectiveRtl ? row.RelativeItem().AlignLeft() : row.RelativeItem().AlignRight();
                pageContainer.Text(x =>
                {
                    x.Span(Strings.rpt_summary_page);
                    x.CurrentPageNumber();
                });
            });
        }

        private static IContainer HeaderStyle(IContainer c) =>
            c.BorderBottom(1).BorderColor(Colors.Grey.Darken1).PaddingVertical(4).DefaultTextStyle(x => x.SemiBold());

        private static IContainer RowStyle(IContainer c) =>
            c.BorderBottom(1).BorderColor(Colors.Grey.Lighten4).PaddingVertical(4);
    }
}
