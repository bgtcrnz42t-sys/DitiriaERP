using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Services
{
    public enum SoldeScope
    {
        All,
        Category,
        Brand,
        SelectedIds
    }

    public readonly record struct SaleLineInput(
        int ArticleId,
        decimal Quant,
        string Unit,
        decimal UnitPrice,
        decimal CatalogUnitPrice = 0m,
        decimal DiscountPercent = 0m);

    public readonly record struct CreditPolicyInfo(decimal CreditCeiling, bool AlertEnabled, short BlockPolicy);

    /// <summary>
    /// Handles wholesale/retail sales validation queries, product Solde/% discounts, and atomic persistence into <c>VentesG</c>.
    /// </summary>
    public static class SalesService
    {
        private static bool? _hasVentesGDiscountColumns;

        public static async Task<bool> HasVentesGDiscountColumnsAsync()
        {
            _hasVentesGDiscountColumns ??= await DatabaseService.TableHasColumnAsync("VENTESG", "REMISE_PCT")
                                           && await DatabaseService.TableHasColumnAsync("VENTESG", "PRIX_CATALOGUE");
            return _hasVentesGDiscountColumns.Value;
        }

        /// <summary>Returns true when a product's Solde % is positive and not past its optional end date.</summary>
        public static bool IsSoldeActive(decimal soldePct, DateTime? soldeEnd, DateTime? asOfDate = null)
        {
            if (soldePct <= 0m) return false;
            if (!soldeEnd.HasValue) return true;
            var today = (asOfDate ?? DateTime.Today).Date;
            return soldeEnd.Value.Date >= today;
        }

        /// <summary>Computes the net unit price after applying a percentage discount (clamped cleanly to [0, 100]).</summary>
        public static decimal ComputeDiscountedUnitPrice(decimal basePrice, decimal discountPercent)
        {
            if (basePrice <= 0m) return 0m;
            decimal pct = Math.Clamp(discountPercent, 0m, 100m);
            if (pct <= 0m) return Math.Round(basePrice, 2, MidpointRounding.AwayFromZero);
            return Math.Max(0m, Math.Round(basePrice * (1m - pct / 100m), 2, MidpointRounding.AwayFromZero));
        }

        public static async Task<int> SetProductSoldeAsync(int articleId, decimal soldePct, DateTime? soldeEnd = null)
        {
            if (articleId <= 0) return 0;
            return await ApplyBulkSoldeAsync(SoldeScope.SelectedIds, null, new[] { articleId }, soldePct, soldeEnd);
        }

        /// <summary>Builds the parameterized UPDATE Stock SQL and parameters for applying or clearing Solde %.</summary>
        public static (string Sql, FbParameter[] Params) BuildBulkSoldeSql(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            decimal soldePct,
            DateTime? soldeEnd = null)
        {
            decimal safePct = Math.Round(Math.Clamp(soldePct, 0m, 100m), 2, MidpointRounding.AwayFromZero);
            object endVal = safePct > 0m && soldeEnd.HasValue ? soldeEnd.Value.Date : DBNull.Value;

            var parms = new List<FbParameter>
            {
                new("@pct", FbDbType.Decimal) { Value = safePct },
                new("@end", FbDbType.Date) { Value = endVal }
            };

            string whereClause;
            switch (scope)
            {
                case SoldeScope.Category:
                    if (string.IsNullOrWhiteSpace(filterValue)) return ("", Array.Empty<FbParameter>());
                    whereClause = "WHERE Category = @val";
                    parms.Add(new FbParameter("@val", filterValue.Trim()));
                    break;
                case SoldeScope.Brand:
                    if (string.IsNullOrWhiteSpace(filterValue)) return ("", Array.Empty<FbParameter>());
                    whereClause = "WHERE Marque = @val";
                    parms.Add(new FbParameter("@val", filterValue.Trim()));
                    break;
                case SoldeScope.SelectedIds:
                    if (articleIds == null || articleIds.Count == 0) return ("", Array.Empty<FbParameter>());
                    var idParams = new string[articleIds.Count];
                    for (int i = 0; i < articleIds.Count; i++)
                    {
                        idParams[i] = $"@id{i}";
                        parms.Add(new FbParameter($"@id{i}", articleIds[i]));
                    }
                    whereClause = $"WHERE ID_Article IN ({string.Join(",", idParams)})";
                    break;
                default:
                    whereClause = "";
                    break;
            }

            string sql = $"UPDATE Stock SET SOLDE_PCT = @pct, SOLDE_END = @end {whereClause}".Trim();
            return (sql, parms.ToArray());
        }

        /// <summary>Applies or clears Solde % and optional end date across All Stock, a Category, a Brand, or selected IDs.</summary>
        public static async Task<int> ApplyBulkSoldeAsync(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            decimal soldePct,
            DateTime? soldeEnd = null)
        {
            var (sql, parms) = BuildBulkSoldeSql(scope, filterValue, articleIds, soldePct, soldeEnd);
            if (string.IsNullOrEmpty(sql)) return 0;
            return await DatabaseService.ExecuteAsync(sql, parms);
        }
        public static async Task<DateTime?> GetProductExpiryDateAsync(int productId)
        {
            DataTable dtExp = await DatabaseService.QueryAsync(@"
                SELECT FIRST 1 COALESCE(
                    (SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = @id AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL),
                    (SELECT FIRST 1 s.DATE_PEREMPTION FROM STOCK s WHERE s.ID_ARTICLE = @id)
                ) AS ExpDate FROM RDB$DATABASE",
                new[] { new FbParameter("@id", productId) });

            if (dtExp.Rows.Count > 0 && dtExp.Rows[0]["ExpDate"] != DBNull.Value)
                return Convert.ToDateTime(dtExp.Rows[0]["ExpDate"]);

            return null;
        }

        public static async Task<CreditPolicyInfo?> GetCreditPolicyAsync()
        {
            try
            {
                DataTable appDt = await DatabaseService.QueryAsync(
                    "SELECT FIRST 1 CreditCeiling, CustomerCreditAlert, CreditBlockPolicy FROM AppSettings");
                if (appDt.Rows.Count == 0) return null;

                var row = appDt.Rows[0];
                decimal ceiling = appDt.Columns.Contains("CreditCeiling") && row["CreditCeiling"] != DBNull.Value
                    ? Convert.ToDecimal(row["CreditCeiling"]) : 0m;
                bool alertEnabled = appDt.Columns.Contains("CustomerCreditAlert") && row["CustomerCreditAlert"] != DBNull.Value
                    && Convert.ToBoolean(row["CustomerCreditAlert"]);
                short blockPolicy = appDt.Columns.Contains("CreditBlockPolicy") && row["CreditBlockPolicy"] != DBNull.Value
                    ? Convert.ToInt16(row["CreditBlockPolicy"]) : (short)0;

                return new CreditPolicyInfo(ceiling, alertEnabled, blockPolicy);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Scales unit prices proportionally when a positive invoice discount is applied so
        /// Firebird's computed <c>VentesG.Montant</c> (<c>Quant * Prix_Gros</c>) sums cleanly to the net invoice total.
        /// </summary>
        public static List<SaleLineInput> ApplyDiscountToLines(IReadOnlyList<SaleLineInput> lines, decimal discount)
        {
            if (lines == null || lines.Count == 0) return new List<SaleLineInput>();
            if (discount <= 0m) return lines.ToList();

            decimal subTotal = lines.Sum(l => Math.Round(l.Quant * l.UnitPrice, 2, MidpointRounding.AwayFromZero));
            if (subTotal <= 0m) return lines.ToList();

            decimal targetNet = Math.Max(0m, subTotal - discount);
            if (targetNet == 0m)
                return lines.Select(l => l with { UnitPrice = 0m }).ToList();

            decimal ratio = targetNet / subTotal;
            var scaled = lines.Select(l => l with
            {
                UnitPrice = Math.Max(0m, Math.Round(l.UnitPrice * ratio, 2, MidpointRounding.AwayFromZero))
            }).ToList();

            decimal scaledNet = scaled.Sum(l => Math.Round(l.Quant * l.UnitPrice, 2, MidpointRounding.AwayFromZero));
            decimal diff = Math.Round(targetNet - scaledNet, 2, MidpointRounding.AwayFromZero);

            if (diff != 0m)
            {
                int unitIdx = scaled.FindIndex(l => l.Quant == 1m && l.UnitPrice + diff >= 0m);
                if (unitIdx >= 0)
                {
                    scaled[unitIdx] = scaled[unitIdx] with { UnitPrice = scaled[unitIdx].UnitPrice + diff };
                }
                else
                {
                    for (int i = 0; i < scaled.Count; i++)
                    {
                        var line = scaled[i];
                        if (line.Quant <= 0m) continue;
                        decimal deltaUnit = Math.Round(diff / line.Quant, 2, MidpointRounding.AwayFromZero);
                        if (deltaUnit != 0m && line.UnitPrice + deltaUnit >= 0m)
                        {
                            decimal candidateTotal = scaledNet + Math.Round(deltaUnit * line.Quant, 2, MidpointRounding.AwayFromZero);
                            if (Math.Abs(targetNet - candidateTotal) < Math.Abs(diff))
                            {
                                scaled[i] = line with { UnitPrice = line.UnitPrice + deltaUnit };
                                break;
                            }
                        }
                    }
                }
            }

            return scaled;
        }

        /// <summary>
        /// Builds the ordered SQL statements and parameters for an atomic POS sale.
        /// Any <c>CustomerPayments</c> row is inserted BEFORE <c>VentesG</c> so <c>TRG_VENTEDETAILS_SNAPSHOT_INS</c>
        /// captures the post-payment <c>Clients.Versement</c> accurately, without redundant <c>UPDATE Clients</c> writes.
        /// </summary>
        public static (string[] Commands, FbParameter[][] Params) BuildSaleTransaction(
            string invoiceNumber,
            int clientId,
            int userId,
            IReadOnlyList<SaleLineInput> lines,
            decimal discount = 0m,
            decimal paidAmount = 0m,
            string? paymentNotes = null,
            bool includeDiscountColumns = true)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber))
                throw new ArgumentException("Invoice number is required.", nameof(invoiceNumber));
            if (lines == null || lines.Count == 0)
                throw new ArgumentException("At least one sale line is required.", nameof(lines));

            List<SaleLineInput> effectiveLines;
            if (discount > 0m)
            {
                // Backward-compatible scaling only when legacy API callers pass an invoice-level Discount amount.
                var scaled = ApplyDiscountToLines(lines, discount);
                effectiveLines = new List<SaleLineInput>(scaled.Count);
                for (int i = 0; i < scaled.Count; i++)
                {
                    decimal catalogPrice = lines[i].CatalogUnitPrice > 0m ? lines[i].CatalogUnitPrice : lines[i].UnitPrice;
                    decimal netPrice = scaled[i].UnitPrice;
                    decimal pct = catalogPrice > 0m && netPrice < catalogPrice
                        ? Math.Round((catalogPrice - netPrice) * 100m / catalogPrice, 2, MidpointRounding.AwayFromZero)
                        : lines[i].DiscountPercent;
                    effectiveLines.Add(scaled[i] with { CatalogUnitPrice = catalogPrice, DiscountPercent = Math.Clamp(pct, 0m, 100m) });
                }
            }
            else
            {
                effectiveLines = lines.Select(l =>
                {
                    decimal catalogPrice = l.CatalogUnitPrice > 0m ? l.CatalogUnitPrice : l.UnitPrice;
                    decimal pct = Math.Clamp(l.DiscountPercent, 0m, 100m);
                    return l with { CatalogUnitPrice = catalogPrice, DiscountPercent = pct };
                }).ToList();
            }

            var commands = new List<string>();
            var paramsList = new List<FbParameter[]>();

            if (clientId > 0 && paidAmount > 0m)
            {
                string safeNotes = (paymentNotes ?? $"Facture #{invoiceNumber}").Trim();
                if (safeNotes.Length > 50) safeNotes = safeNotes.Substring(0, 50);

                commands.Add(
                    "INSERT INTO CustomerPayments (ID_Client, Versement, Notes, Date_Versement, UserID) " +
                    "VALUES (@cid, @amount, @notes, CURRENT_TIMESTAMP, @uid)");
                paramsList.Add(new FbParameter[]
                {
                    new("@cid", FbDbType.Integer) { Value = clientId },
                    new("@amount", FbDbType.Decimal) { Value = paidAmount },
                    new("@notes", FbDbType.VarChar, 50) { Value = safeNotes },
                    new("@uid", FbDbType.Integer) { Value = userId }
                });
            }

            string insertSql = includeDiscountColumns
                ? "INSERT INTO VentesG (UserID, N_Facture, ID_Client, ID_Article, Quant, Unit, Prix_Gros, Prix_Catalogue, Remise_Pct) " +
                  "VALUES (@userId, @nFacture, @idClient, @artic, @quant, @unit, @prix, @prixCat, @remPct)"
                : "INSERT INTO VentesG (UserID, N_Facture, ID_Client, ID_Article, Quant, Unit, Prix_Gros) " +
                  "VALUES (@userId, @nFacture, @idClient, @artic, @quant, @unit, @prix)";

            foreach (var line in effectiveLines)
            {
                commands.Add(insertSql);
                var p = new List<FbParameter>
                {
                    new("@userId", FbDbType.Integer) { Value = userId },
                    new("@nFacture", FbDbType.VarChar, 50) { Value = invoiceNumber },
                    new("@idClient", FbDbType.Integer) { Value = clientId > 0 ? (object)clientId : DBNull.Value },
                    new("@artic", FbDbType.Integer) { Value = line.ArticleId },
                    new("@quant", FbDbType.Decimal) { Value = line.Quant },
                    new("@unit", FbDbType.VarChar, 20) { Value = (object?)line.Unit ?? DBNull.Value },
                    new("@prix", FbDbType.Decimal) { Value = Math.Round(line.UnitPrice, 2, MidpointRounding.AwayFromZero) }
                };
                if (includeDiscountColumns)
                {
                    p.Add(new("@prixCat", FbDbType.Decimal) { Value = Math.Round(line.CatalogUnitPrice, 2, MidpointRounding.AwayFromZero) });
                    p.Add(new("@remPct", FbDbType.Decimal) { Value = Math.Clamp(line.DiscountPercent, 0m, 100m) });
                }
                paramsList.Add(p.ToArray());
            }

            commands.Add(
                "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, AffectedColumn, UserID, NewValue, IsRead) " +
                "SELECT 'VenteDetails', 'INSERT', COALESCE((SELECT FIRST 1 ID_Detail FROM VenteDetails WHERE N_Facture = @lf ORDER BY ID_Detail DESC), 0), " +
                "'Montant', CAST(@lu AS INTEGER), CAST(COALESCE((SELECT SUM(COALESCE(vg.Montant,0)) FROM VentesG vg WHERE vg.N_Facture = @lf), 0) AS VARCHAR(50)), 0 FROM RDB$DATABASE");
            paramsList.Add(new FbParameter[]
            {
                new("@lf", FbDbType.VarChar, 50) { Value = invoiceNumber },
                new("@lu", FbDbType.Integer) { Value = userId }
            });

            return (commands.ToArray(), paramsList.ToArray());
        }

        public static async Task RecordSaleAsync(string invoiceNumber, int clientId, int userId, IReadOnlyList<SaleLineInput> lines)
        {
            if (lines == null || lines.Count == 0)
                return;

            await RecordSaleWithPaymentAsync(invoiceNumber, clientId, userId, lines);
        }

        public static async Task RecordSaleWithPaymentAsync(
            string invoiceNumber,
            int clientId,
            int userId,
            IReadOnlyList<SaleLineInput> lines,
            decimal discount = 0m,
            decimal paidAmount = 0m,
            string? paymentNotes = null)
        {
            if (lines == null || lines.Count == 0)
                return;

            bool hasDiscCols = await HasVentesGDiscountColumnsAsync();
            var (commands, paramsArray) = BuildSaleTransaction(invoiceNumber, clientId, userId, lines, discount, paidAmount, paymentNotes, hasDiscCols);
            await DatabaseService.ExecuteTransactionAsync(commands, paramsArray);
        }
    }
}
