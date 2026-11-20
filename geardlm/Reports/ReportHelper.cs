using System;
using System.Globalization;
using System.Threading;
using Nexus.Resources;
using Nexus.Services;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using QuestPDF.Helpers;

namespace Nexus.Reports
{
    internal static class ReportHelper
    {
        internal static CultureInfo GetInvoiceCulture(string? langOverride = null)
        {
            var lang = !string.IsNullOrEmpty(langOverride) ? langOverride : PrintSettingsManager.GetSettings().InvoiceLanguage;
            return lang switch
            {
                "ar" => new CultureInfo("ar-DZ"),
                "fr" => new CultureInfo("fr-FR"),
                "en" => new CultureInfo("en-US"),
                _ => Strings.Culture ?? Thread.CurrentThread.CurrentUICulture ?? new CultureInfo("ar-DZ")
            };
        }

        internal static IDisposable PushInvoiceCulture(string? langOverride = null)
        {
            var savedStringsCulture = Strings.Culture;
            var savedThreadCulture = Thread.CurrentThread.CurrentUICulture;
            var invCulture = GetInvoiceCulture(langOverride);
            if (invCulture != null)
            {
                Strings.Culture = invCulture;
                Thread.CurrentThread.CurrentUICulture = invCulture;
            }
            return new CultureScope(savedStringsCulture, savedThreadCulture);
        }

        internal static bool IsRtl
        {
            get
            {
                var lang = PrintSettingsManager.GetSettings().InvoiceLanguage;
                if (lang == "ar") return true;
                if (!string.IsNullOrEmpty(lang)) return false;
                return Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName == "ar";
            }
        }

        /// <summary>
        /// Renders the precomputed debt summary (previous credit, current credit, payments, remaining)
        /// below the invoice grand total.
        /// </summary>
        internal static void ComposeDebtBlock(IContainer parentColumn, decimal ancienCredit, decimal creditApres, decimal montantPaye, decimal montantRestant)
        {
            var balanceContainer = IsRtl
                ? parentColumn.AlignLeft().PaddingTop(8)
                : parentColumn.AlignRight().PaddingTop(8);
            balanceContainer.Column(blk =>
            {
                void Line(string label, decimal value, bool bold = false)
                {
                    blk.Item().Text(x =>
                    {
                        x.Span(label).SemiBold().FontSize(10);
                        x.Span(" ").FontSize(10);
                        x.Span(value.ToString("N2")).FontSize(10).FontColor(bold ? "#DC2626" : Colors.Black)?.SemiBold();
                    });
                }
                Line(Strings.rpt_invoice_ancien_credit, ancienCredit);
                Line(Strings.rpt_invoice_current_credit, creditApres);
                Line(Strings.rpt_invoice_payments, montantPaye);
                Line(Strings.rpt_invoice_remaining, montantRestant, bold: true);
            });
        }

        private sealed class CultureScope : IDisposable
        {
            private readonly CultureInfo _savedStrings;
            private readonly CultureInfo _savedThread;

            public CultureScope(CultureInfo savedStrings, CultureInfo savedThread)
            {
                _savedStrings = savedStrings;
                _savedThread = savedThread;
            }

            public void Dispose()
            {
                Strings.Culture = _savedStrings;
                Thread.CurrentThread.CurrentUICulture = _savedThread;
            }
        }
    }
}