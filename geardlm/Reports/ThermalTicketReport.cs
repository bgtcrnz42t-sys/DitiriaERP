using Nexus.Helpers;
using Nexus.Services;
using Nexus.Resources;
using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.IO;
using ZXing;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Nexus.Reports
{
    public class ThermalTicketReport : IDocument
    {
        private readonly float _pageWidth;
        private readonly float _pageHeight;
        private readonly bool _hasQr;
        private readonly int _itemCount;
        private readonly int _discountedCount;
        private readonly decimal _totalSavings;
        private readonly float _baseFont;
        private readonly float _nameFont;
        private readonly float _titleFont;
        private readonly float _colQty;
        private readonly float _colPrice;
        private readonly float _colTotal;
        private readonly float _totalLabel;
        private readonly float _totalValue;
        private readonly float _qrSize;
        private readonly float _margin;

        public List<WholesaleSaleItem> Items { get; }
        public ShopInfo Shop { get; set; }
        public string Title => _titleFactory?.Invoke() ?? "";
        public string SubTitle => _subTitleFactory?.Invoke() ?? "";
        public string PaymentType => _paymentTypeFactory?.Invoke() ?? "";
        public bool ShowDebtSummary { get; set; }
        public bool ShowPriceHtColumn { get; set; }
        public bool ShowTvaRateColumn { get; set; }
        public bool SaleTotalTtc { get; set; }

        private readonly Func<string> _titleFactory;
        private readonly Func<string> _subTitleFactory;
        private readonly Func<string> _paymentTypeFactory;

        public ThermalTicketReport(List<WholesaleSaleItem> items, ShopInfo shop, Func<string> titleFactory, Func<string> subTitleFactory, Func<string>? paymentTypeFactory = null, float pageWidth = 227, float qrSize = 0)
        {
            Items = items;
            Shop = shop;
            _titleFactory = titleFactory;
            _subTitleFactory = subTitleFactory;
            _paymentTypeFactory = paymentTypeFactory ?? (() => Strings.purchase_entry_payment_cash);
            _pageWidth = pageWidth;
            _itemCount = items.Count;
            _discountedCount = items.Count(i => i.DiscountPercent > 0m);
            _totalSavings = items.Sum(i => i.Savings);
            _hasQr = !string.IsNullOrEmpty(shop?.Website);

            float scale = Math.Clamp(pageWidth / 227f, 0.45f, 1.2f);
            _baseFont = Math.Max(5f, 8f * scale);
            _nameFont = Math.Max(7f, Math.Min(11f, 11f * scale));
            _titleFont = Math.Max(7f, Math.Min(9f, 9f * scale));
            _colQty = Math.Max(14f, 20f * scale);
            _colPrice = Math.Max(34f, 48f * scale);
            _colTotal = Math.Max(35f, 50f * scale);
            _totalLabel = Math.Max(56f, 80f * scale);
            _totalValue = Math.Max(49f, 70f * scale);
            _qrSize = qrSize > 0 ? qrSize : Math.Min(30f, 30f * scale);
            _margin = Math.Max(4f, 10f * scale);

            _pageHeight = CalculateHeight();
        }

        private float CalculateHeight()
        {
            float lineH = _baseFont + 3f;
            float headerH = _nameFont + 6f + 3 * (lineH + 1f);
            float infoH = 8f * lineH;
            float footH = 8f * lineH + (_hasQr ? _qrSize + 20f : 0f) + _baseFont + 24f;
            float itemsH = _itemCount * (lineH + 4f) + _discountedCount * (lineH * 0.5f) + (_totalSavings > 0m ? lineH + 4f : 0f);
            float totalH = headerH + infoH + itemsH + footH + _margin * 3f + 40f;
            return Math.Max(totalH, 240f);
        }

        public void Compose(IDocumentContainer container)
        {
            using (ReportHelper.PushInvoiceCulture())
            {
                container.Page(page =>
                {
                    page.Size(new PageSize(_pageWidth, _pageHeight));
                    page.Margin(_margin);
                    page.DefaultTextStyle(x => x.FontSize(_baseFont).FontFamily("Tajawal"));

                    if (ReportHelper.IsRtl)
                        page.Content().ContentFromRightToLeft().Column(col => BuildContent(col));
                    else
                        page.Content().Column(col => BuildContent(col));
                });
            }
        }

        private void BuildContent(ColumnDescriptor col)
        {
            col.Item().AlignCenter().Column(header =>
            {
                if (!string.IsNullOrEmpty(Shop.Name))
                    header.Item().PaddingBottom(2).Text(Shop.Name.ToUpper())
                        .FontSize(_nameFont).ExtraBold();

                if (!string.IsNullOrEmpty(Shop.OwnerName))
                    header.Item().PaddingBottom(1).Text(Strings.rpt_owner + " " + Shop.OwnerName)
                        .FontSize(_baseFont);

                if (!string.IsNullOrEmpty(Shop.Address))
                    header.Item().PaddingBottom(1).Text(Shop.Address)
                        .FontSize(_baseFont);

                if (!string.IsNullOrEmpty(Shop.Phone))
                    header.Item().PaddingBottom(1).Text(Strings.rpt_ticket_tel + Shop.Phone)
                        .FontSize(_baseFont);

                if (!string.IsNullOrEmpty(Shop.Email))
                    header.Item().PaddingBottom(1).Text(Shop.Email)
                        .FontSize(_baseFont);
            });

            col.Item().PaddingVertical(4).LineHorizontal(0.5f);

            col.Item().AlignCenter().Text(Title.ToUpper())
                .FontSize(_titleFont).ExtraBold();
            col.Item().AlignCenter().PaddingBottom(3).Text(SubTitle)
                .FontSize(_baseFont).FontColor(Colors.Grey.Medium);

            col.Item().PaddingVertical(2).LineHorizontal(0.5f);

            if (Items.Any())
            {
                var first = Items.First();
                col.Item().PaddingBottom(3).Column(info =>
                {
                    info.Item().Text(x =>
                    {
                        x.Span(Strings.rpt_ticket_facture).SemiBold();
                        x.Span(first.InvoiceNo);
                    });
                    info.Item().Text(x =>
                    {
                        x.Span(Strings.rpt_ticket_date).SemiBold();
                        x.Span(first.Date.ToString("dd/MM/yyyy HH:mm"));
                    });
                    if (!string.IsNullOrEmpty(first.Client))
                        info.Item().Text(x =>
                        {
                            x.Span(Strings.rpt_ticket_client).SemiBold();
                            x.Span(first.Client);
                        });
                    if (PrintSettingsManager.GetSettings().ShowClientNIF && !string.IsNullOrEmpty(first.NIF))
                        info.Item().Text(x =>
                        {
                            x.Span(Strings.rpt_nif).SemiBold();
                            x.Span(first.NIF);
                        });
                    if (PrintSettingsManager.GetSettings().ShowClientICE && !string.IsNullOrEmpty(first.ClientICE))
                        info.Item().Text(x => { x.Span(Strings.rpt_ice).SemiBold(); x.Span(first.ClientICE); });
                    if (PrintSettingsManager.GetSettings().ShowClientNIS && !string.IsNullOrEmpty(first.ClientNIS))
                        info.Item().Text(x => { x.Span(Strings.rpt_nis).SemiBold(); x.Span(first.ClientNIS); });
                });
            }

            col.Item().PaddingVertical(2).Column(header =>
            {
                header.Item().Row(r =>
                {
                    r.ConstantItem(_colQty).Text(Strings.rpt_qty).SemiBold().FontSize(_baseFont);
                    r.RelativeItem().Text(Strings.rpt_designation).SemiBold().FontSize(_baseFont);
                    r.ConstantItem(_colPrice).AlignRight().Text(ShowPriceHtColumn ? Strings.rpt_price_ht : Strings.rpt_unit_price).SemiBold().FontSize(_baseFont);
                    if (ShowTvaRateColumn)
                        r.ConstantItem(_colQty).AlignRight().Text("TVA").SemiBold().FontSize(_baseFont);
                    r.ConstantItem(_colTotal).AlignRight().Text(Strings.rpt_total).SemiBold().FontSize(_baseFont);
                });
                header.Item().LineHorizontal(0.5f);
            });

            foreach (var item in Items)
            {
                col.Item().PaddingVertical(1).Row(r =>
                {
                    r.ConstantItem(_colQty).Text(UnitHelper.FormatQuantity(item.Qty, item.Unit)).FontSize(_baseFont);
                    r.RelativeItem().Text(item.Designation).FontSize(_baseFont);
                    var priceBox = r.ConstantItem(_colPrice).AlignRight();
                    if (ShowPriceHtColumn)
                    {
                        priceBox.Text(item.PriceHT.ToString("N2")).FontSize(_baseFont);
                    }
                    else if (item.DiscountPercent > 0m)
                    {
                        priceBox.Text(x =>
                        {
                            x.Span(item.Price.ToString("N2")).FontSize(_baseFont);
                            x.Span($" ({item.DiscountPercent:0.##}%)")
                                .FontSize(Math.Max(4f, _baseFont - 2f))
                                .FontColor(Colors.Grey.Darken1);
                        });
                    }
                    else
                    {
                        priceBox.Text(item.Price.ToString("N2")).FontSize(_baseFont);
                    }
                    if (ShowTvaRateColumn && item.TvaRate > 0m)
                    {
                        r.ConstantItem(_colQty).AlignRight().Text($"{item.TvaRate:0}%").FontSize(Math.Max(4f, _baseFont - 1f));
                    }
                    r.ConstantItem(_colTotal).AlignRight().Text((SaleTotalTtc ? item.MontantTTC : item.Total).ToString("N2")).FontSize(_baseFont);
                });
            }

            col.Item().PaddingVertical(2).LineHorizontal(0.5f);

            if (_totalSavings > 0m)
            {
                col.Item().PaddingBottom(2).AlignRight()
                    .Text(string.Format(Strings.solde_savings_fmt, _totalSavings))
                    .SemiBold().FontSize(_baseFont).FontColor("#059669");
            }

            if (SaleTotalTtc)
            {
                col.Item().PaddingBottom(1).Row(r =>
                {
                    r.RelativeItem();
                    r.ConstantItem(_totalLabel).Text(Strings.rpt_montant_ht).FontSize(_baseFont);
                    r.ConstantItem(_totalValue).AlignRight().Text(Items.Sum(i => i.MontantHT).ToString("N2")).FontSize(_baseFont);
                });
                col.Item().PaddingBottom(1).Row(r =>
                {
                    r.RelativeItem();
                    r.ConstantItem(_totalLabel).Text(Strings.rpt_montant_tva).FontSize(_baseFont);
                    r.ConstantItem(_totalValue).AlignRight().Text(Items.Sum(i => i.MontantTVA).ToString("N2")).FontSize(_baseFont);
                });
                col.Item().PaddingBottom(2).Row(r =>
                {
                    r.RelativeItem();
                    r.ConstantItem(_totalLabel).Text(Strings.rpt_total_ttc).SemiBold().FontSize(_titleFont);
                    r.ConstantItem(_totalValue).AlignRight().Text(Items.Sum(i => i.MontantTTC).ToString("N2"))
                        .SemiBold().FontSize(_titleFont);
                });
            }
            else
            {
                col.Item().PaddingBottom(2).Row(r =>
                {
                    r.RelativeItem();
                    r.ConstantItem(_totalLabel).Text(Strings.rpt_total_label).SemiBold().FontSize(_titleFont);
                    r.ConstantItem(_totalValue).AlignRight().Text(Items.Sum(i => i.Total).ToString("N2"))
                        .SemiBold().FontSize(_titleFont);
                });
            }

            if (ShowDebtSummary && Items.Any())
            {
                var first = Items.First();
                ReportHelper.ComposeDebtBlock(col.Item(), first.AncienCredit, first.CreditApres, first.MontantPaye, first.MontantRestant);
            }

            col.Item().PaddingBottom(2).Text(x =>
            {
                x.Span(Strings.rpt_ticket_payment).SemiBold().FontSize(_baseFont);
                x.Span(PaymentType).FontSize(_baseFont);
            });

            col.Item().Column(footer =>
            {
                footer.Item().PaddingVertical(4).LineHorizontal(0.5f);

                if (!string.IsNullOrEmpty(Shop.FooterText))
                    footer.Item().AlignCenter().PaddingBottom(2).Text(Shop.FooterText)
                        .FontSize(_baseFont).Italic();

                if (!string.IsNullOrEmpty(Shop.Website))
                {
                    try
                    {
                        var qrBytes = GenerateQrCode(Shop.Website);
                        footer.Item().AlignCenter().Width(_qrSize).Height(_qrSize).Image(qrBytes);
                    }
                    catch { }
                }

                footer.Item().AlignCenter().PaddingTop(2).Text(string.Format(Strings.rpt_printed, DateTime.Now.ToString("dd/MM/yyyy HH:mm")))
                    .FontSize(Math.Max(4f, _baseFont - 1f)).FontColor(Colors.Grey.Medium);
            });
        }

        private static byte[] GenerateQrCode(string text) => QrCodeService.GenerateQrCodePng(text, 12);

        public void GeneratePdf(string path)
        {
            Document.Create(Compose).GeneratePdf(path);
        }

        public byte[] GeneratePdfBytes()
        {
            return Document.Create(Compose).GeneratePdf();
        }
    }
}
