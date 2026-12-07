using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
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

    public enum SoldePriceColumnPreference
    {
        Auto,
        DetailFirst,
        WholesaleFirst
    }

    public enum SoldeStatus
    {
        None,
        Expired,
        EndingSoon,
        Active,
        Permanent
    }

    public readonly record struct StagedSoldeCommitLine(
        int IdArticle,
        decimal SoldePct,
        DateTime? SoldeEnd);

    public sealed record StagedSoldeCommitBatch(
        decimal SoldePct,
        DateTime? SoldeEnd,
        IReadOnlyList<int> ArticleIds);

    public readonly record struct SoldePriceSample(string Name, decimal Price, decimal CostPrice);

    public readonly record struct ExpiringStockCandidate(int IdArticle, decimal Quant, DateTime? EffectiveExpiryDate);

    public sealed record SoldeImpactPreview(
        int TotalCount,
        int BelowCostCount,
        string? SampleName,
        decimal SamplePrice,
        decimal SampleSoldePrice,
        decimal SampleCost);

    public sealed record ActiveSoldeItem(
        int IdArticle,
        string Reference,
        string CodeBarres,
        string Designation,
        string Category,
        string Marque,
        decimal SalePrice,
        decimal SoldePct,
        DateTime? SoldeEnd,
        decimal NetPrice,
        bool IsExpired,
        decimal CostPrice = 0m,
        DateTime? EffectiveExpiryDate = null);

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

        /// <summary>Classifies a product's Solde state for status pills and KPI filter chips.</summary>
        public static SoldeStatus ClassifySoldeStatus(
            decimal soldePct,
            DateTime? soldeEnd,
            DateTime? asOfDate = null,
            int endingSoonDays = 3)
        {
            if (soldePct <= 0m) return SoldeStatus.None;
            if (!soldeEnd.HasValue) return SoldeStatus.Permanent;
            var today = (asOfDate ?? DateTime.Today).Date;
            var end = soldeEnd.Value.Date;
            if (end < today) return SoldeStatus.Expired;
            if (end <= today.AddDays(Math.Max(0, endingSoonDays))) return SoldeStatus.EndingSoon;
            return SoldeStatus.Active;
        }

        /// <summary>Groups staged Solde commit lines into minimal identical (Pct, EndDate) batches for fast bulk SQL updates.</summary>
        public static List<StagedSoldeCommitBatch> BuildStagedSoldeCommitBatches(IEnumerable<StagedSoldeCommitLine> lines)
        {
            if (lines == null) return new List<StagedSoldeCommitBatch>();

            var normalizedByArticle = new Dictionary<int, (decimal Pct, DateTime? EndDate)>();
            var orderedIds = new List<int>();
            foreach (var line in lines)
            {
                if (line.IdArticle <= 0) continue;
                decimal safePct = Math.Round(Math.Clamp(line.SoldePct, 0m, 100m), 2, MidpointRounding.AwayFromZero);
                DateTime? safeEnd = safePct > 0m && line.SoldeEnd.HasValue ? line.SoldeEnd.Value.Date : null;
                if (!normalizedByArticle.ContainsKey(line.IdArticle))
                    orderedIds.Add(line.IdArticle);
                normalizedByArticle[line.IdArticle] = (safePct, safeEnd);
            }

            var grouped = new Dictionary<(decimal Pct, DateTime? EndDate), List<int>>();
            var keyOrder = new List<(decimal Pct, DateTime? EndDate)>();
            foreach (int id in orderedIds)
            {
                var key = normalizedByArticle[id];
                if (!grouped.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    grouped[key] = list;
                    keyOrder.Add(key);
                }
                list.Add(id);
            }

            return keyOrder
                .Select(k => new StagedSoldeCommitBatch(k.Pct, k.EndDate, grouped[k]))
                .ToList();
        }

        /// <summary>Builds parameterized SQL to reset only expired product Soldes back to 0.</summary>
        public static (string Sql, FbParameter[] Params) BuildClearExpiredSoldeSql(DateTime? asOfDate = null)
        {
            DateTime today = (asOfDate ?? DateTime.Today).Date;
            const string sql = "UPDATE Stock SET SOLDE_PCT = 0, SOLDE_END = NULL WHERE COALESCE(SOLDE_PCT, 0) > 0 AND SOLDE_END IS NOT NULL AND SOLDE_END < @today";
            return (sql, new[] { new FbParameter("@today", FbDbType.Date) { Value = today } });
        }

        /// <summary>Executes pre-reviewed staged Solde updates batched cleanly by (SoldePct, SoldeEnd).</summary>
        public static async Task<int> ApplyStagedSoldeAsync(IEnumerable<StagedSoldeCommitLine> lines)
        {
            var batches = BuildStagedSoldeCommitBatches(lines);
            int totalUpdated = 0;
            foreach (var batch in batches)
            {
                totalUpdated += await ApplyBulkSoldeAsync(
                    SoldeScope.SelectedIds,
                    null,
                    batch.ArticleIds,
                    batch.SoldePct,
                    batch.SoldeEnd);
            }
            return totalUpdated;
        }

        /// <summary>Clears only expired product Soldes (SOLDE_END &lt; asOfDate) and returns updated row count.</summary>
        public static async Task<int> ClearExpiredSoldesAsync(DateTime? asOfDate = null)
        {
            if (!await StockService.HasSoldeColumnsAsync()) return 0;
            var (sql, parms) = BuildClearExpiredSoldeSql(asOfDate);
            return await DatabaseService.ExecuteAsync(sql, parms);
        }

        /// <summary>Clears all currently-configured product Soldes (COALESCE(SOLDE_PCT, 0) &gt; 0) and returns cleared count.</summary>
        public static async Task<int> ClearAllActiveSoldesAsync()
        {
            if (!await StockService.HasSoldeColumnsAsync()) return 0;
            return await DatabaseService.ExecuteAsync("UPDATE Stock SET SOLDE_PCT = 0, SOLDE_END = NULL WHERE COALESCE(SOLDE_PCT, 0) > 0");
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

        private static string BuildSoldeWhereClause(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            List<FbParameter> parms,
            out bool valid)
        {
            valid = true;
            switch (scope)
            {
                case SoldeScope.Category:
                    if (string.IsNullOrWhiteSpace(filterValue)) { valid = false; return ""; }
                    parms.Add(new FbParameter("@val", filterValue.Trim()));
                    return "WHERE Category = @val";
                case SoldeScope.Brand:
                    if (string.IsNullOrWhiteSpace(filterValue)) { valid = false; return ""; }
                    parms.Add(new FbParameter("@val", filterValue.Trim()));
                    return "WHERE Marque = @val";
                case SoldeScope.SelectedIds:
                    if (articleIds == null || articleIds.Count == 0) { valid = false; return ""; }
                    var idParams = new string[articleIds.Count];
                    for (int i = 0; i < articleIds.Count; i++)
                    {
                        idParams[i] = $"@id{i}";
                        parms.Add(new FbParameter($"@id{i}", articleIds[i]));
                    }
                    return $"WHERE ID_Article IN ({string.Join(",", idParams)})";
                default:
                    return "";
            }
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

            string whereClause = BuildSoldeWhereClause(scope, filterValue, articleIds, parms, out bool valid);
            if (!valid) return ("", Array.Empty<FbParameter>());

            string sql = $"UPDATE Stock SET SOLDE_PCT = @pct, SOLDE_END = @end {whereClause}".Trim();
            return (sql, parms.ToArray());
        }

        /// <summary>Applies or clears Solde % and optional end date across All Stock, a Category, a Brand, or selected IDs (batching safely for Firebird IN limits).</summary>
        public static async Task<int> ApplyBulkSoldeAsync(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            decimal soldePct,
            DateTime? soldeEnd = null)
        {
            if (scope == SoldeScope.SelectedIds && articleIds != null && articleIds.Count > 500)
            {
                int totalUpdated = 0;
                for (int offset = 0; offset < articleIds.Count; offset += 500)
                {
                    var chunk = articleIds.Skip(offset).Take(500).ToList();
                    var (chunkSql, chunkParms) = BuildBulkSoldeSql(SoldeScope.SelectedIds, null, chunk, soldePct, soldeEnd);
                    if (!string.IsNullOrEmpty(chunkSql))
                        totalUpdated += await DatabaseService.ExecuteAsync(chunkSql, chunkParms);
                }
                return totalUpdated;
            }

            var (sql, parms) = BuildBulkSoldeSql(scope, filterValue, articleIds, soldePct, soldeEnd);
            if (string.IsNullOrEmpty(sql)) return 0;
            return await DatabaseService.ExecuteAsync(sql, parms);
        }

        /// <summary>Computes product impact count, sample discounted price, and below-cost warning count cleanly.</summary>
        public static SoldeImpactPreview ComputeSoldeImpactPreview(IEnumerable<SoldePriceSample> rows, decimal soldePct)
        {
            int count = 0;
            int belowCost = 0;
            string? sampleName = null;
            decimal samplePrice = 0m;
            decimal sampleDiscounted = 0m;
            decimal sampleCost = 0m;

            foreach (var r in rows)
            {
                count++;
                decimal discounted = ComputeDiscountedUnitPrice(r.Price, soldePct);
                if (soldePct > 0m && r.CostPrice > 0m && r.Price > 0m && discounted < r.CostPrice)
                    belowCost++;

                if (sampleName == null || (samplePrice <= 0m && r.Price > 0m))
                {
                    sampleName = r.Name;
                    samplePrice = r.Price;
                    sampleDiscounted = discounted;
                    sampleCost = r.CostPrice;
                }
            }

            return new SoldeImpactPreview(count, belowCost, sampleName, samplePrice, sampleDiscounted, sampleCost);
        }

        /// <summary>Resolves the display/preview sale price honoring hidden price column preferences.</summary>
        public static SoldePriceColumnPreference ResolvePricePreference(IReadOnlyDictionary<string, bool>? hiddenColumns)
        {
            if (hiddenColumns == null) return SoldePriceColumnPreference.Auto;
            bool hideDetail = hiddenColumns.ContainsKey("Stock_PrixDetail");
            bool hideGros = hiddenColumns.ContainsKey("Stock_PrixGros");
            if (hideDetail && !hideGros) return SoldePriceColumnPreference.WholesaleFirst;
            if (hideGros && !hideDetail) return SoldePriceColumnPreference.DetailFirst;
            return SoldePriceColumnPreference.Auto;
        }

        public static string GetSalePriceSqlExpression(SoldePriceColumnPreference pref) => pref switch
        {
            SoldePriceColumnPreference.WholesaleFirst => "COALESCE(NULLIF(Prix_Gros, 0), Prix_Detail, 0)",
            _ => "COALESCE(NULLIF(Prix_Detail, 0), Prix_Gros, 0)"
        };

        /// <summary>Filters stocked candidates (Quant &gt; 0) whose effective expiry falls on or before asOfDate + withinDays.</summary>
        public static List<int> FilterExpiringArticleIds(
            IEnumerable<ExpiringStockCandidate> candidates,
            int withinDays,
            bool includeExpired = false,
            DateTime? asOfDate = null)
        {
            var today = (asOfDate ?? DateTime.Today).Date;
            var cutoff = today.AddDays(Math.Max(0, withinDays));
            var ids = new List<int>();
            foreach (var c in candidates)
            {
                if (c.IdArticle <= 0 || c.Quant <= 0m || !c.EffectiveExpiryDate.HasValue)
                    continue;
                var exp = c.EffectiveExpiryDate.Value.Date;
                if (exp <= cutoff && (includeExpired || exp >= today))
                    ids.Add(c.IdArticle);
            }
            return ids;
        }

        /// <summary>Queries stocked products expiring within the user-specified day window (honoring LOTS first).</summary>
        public static async Task<List<int>> GetExpiringArticleIdsAsync(int withinDays, bool includeExpired = false)
        {
            const string sql = @"
                SELECT ID_Article, Quant,
                       COALESCE(
                           (SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = Stock.ID_Article AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL),
                           Stock.DATE_PEREMPTION
                       ) AS EffectiveExpiryDate
                FROM Stock
                WHERE Quant > 0";

            DataTable dt = await DatabaseService.QueryAsync(sql);
            var candidates = new List<ExpiringStockCandidate>(dt.Rows.Count);
            foreach (DataRow r in dt.Rows)
            {
                int id = r["ID_Article"] != DBNull.Value ? Convert.ToInt32(r["ID_Article"]) : 0;
                decimal qty = r["Quant"] != DBNull.Value ? Convert.ToDecimal(r["Quant"]) : 0m;
                DateTime? exp = r["EffectiveExpiryDate"] != DBNull.Value ? Convert.ToDateTime(r["EffectiveExpiryDate"]) : null;
                candidates.Add(new ExpiringStockCandidate(id, qty, exp));
            }
            return FilterExpiringArticleIds(candidates, withinDays, includeExpired);
        }

        /// <summary>Queries matching Stock rows cleanly for the Solde live preview banner.</summary>
        public static async Task<SoldeImpactPreview> GetSoldeImpactPreviewAsync(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            decimal soldePct,
            SoldePriceColumnPreference pricePref = SoldePriceColumnPreference.Auto)
        {
            var allSamples = new List<SoldePriceSample>();

            if (scope == SoldeScope.SelectedIds && articleIds != null && articleIds.Count > 500)
            {
                for (int offset = 0; offset < articleIds.Count; offset += 500)
                {
                    var chunk = articleIds.Skip(offset).Take(500).ToList();
                    var p = new List<FbParameter>();
                    string w = BuildSoldeWhereClause(SoldeScope.SelectedIds, null, chunk, p, out bool ok);
                    if (!ok) continue;
                    await AppendPreviewChunkAsync(allSamples, w, p.ToArray(), pricePref);
                }
            }
            else
            {
                var p = new List<FbParameter>();
                string w = BuildSoldeWhereClause(scope, filterValue, articleIds, p, out bool ok);
                if (!ok) return new SoldeImpactPreview(0, 0, null, 0m, 0m, 0m);
                await AppendPreviewChunkAsync(allSamples, w, p.ToArray(), pricePref);
            }

            return ComputeSoldeImpactPreview(allSamples, soldePct);
        }

        private static async Task AppendPreviewChunkAsync(
            List<SoldePriceSample> target,
            string whereClause,
            FbParameter[] parms,
            SoldePriceColumnPreference pricePref)
        {
            string priceExpr = GetSalePriceSqlExpression(pricePref);
            string sql = $"SELECT Designation, {priceExpr} AS SalePrice, COALESCE(Prix_Achat, 0) AS CostPrice FROM Stock {whereClause}".Trim();
            DataTable dt = await DatabaseService.QueryAsync(sql, parms);
            foreach (DataRow row in dt.Rows)
            {
                string name = row["Designation"]?.ToString()?.Trim() ?? "";
                decimal price = row["SalePrice"] != DBNull.Value ? Convert.ToDecimal(row["SalePrice"]) : 0m;
                decimal cost = row["CostPrice"] != DBNull.Value ? Convert.ToDecimal(row["CostPrice"]) : 0m;
                target.Add(new SoldePriceSample(name, price, cost));
            }
        }

        /// <summary>Returns all Stock products currently configured with SOLDE_PCT &gt; 0 (active and expired).</summary>
        public static async Task<List<ActiveSoldeItem>> GetActiveSoldeItemsAsync(
            string? searchFilter = null,
            DateTime? asOfDate = null,
            SoldePriceColumnPreference pricePref = SoldePriceColumnPreference.Auto)
        {
            if (!await StockService.HasSoldeColumnsAsync())
                return new List<ActiveSoldeItem>();

            var parms = new List<FbParameter>();
            string extraWhere = "";
            if (!string.IsNullOrWhiteSpace(searchFilter))
            {
                extraWhere = " AND (Reference STARTING WITH @q OR Code_barres = @q OR Designation CONTAINING @q OR Marque CONTAINING @q OR Category CONTAINING @q)";
                parms.Add(new FbParameter("@q", searchFilter.Trim()));
            }

            string priceExpr = GetSalePriceSqlExpression(pricePref);
            string sql = $@"
                SELECT ID_Article, Reference, Code_barres, Designation, Category, Marque,
                       {priceExpr} AS SalePrice,
                       COALESCE(Prix_Achat, 0) AS CostPrice,
                       COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END
                FROM Stock
                WHERE COALESCE(SOLDE_PCT, 0) > 0{extraWhere}
                ORDER BY SOLDE_PCT DESC, Designation ASC";

            DataTable dt = await DatabaseService.QueryAsync(sql, parms.ToArray());
            return MapSoldeItems(dt, hasSoldeCols: true, asOfDate);
        }

        /// <summary>Resolves all candidate products matching a SoldeScope with price, cost, current Solde, and optional expiry for pre-confirm staging.</summary>
        public static async Task<List<ActiveSoldeItem>> ResolveStagedProductsForSoldeAsync(
            SoldeScope scope,
            string? filterValue,
            IReadOnlyList<int>? articleIds,
            SoldePriceColumnPreference pricePref = SoldePriceColumnPreference.Auto,
            bool includeProductExpiry = false,
            CancellationToken ct = default)
        {
            var result = new List<ActiveSoldeItem>();
            bool hasSolde = await StockService.HasSoldeColumnsAsync();
            if (ct.IsCancellationRequested) return result;

            if (scope == SoldeScope.SelectedIds && articleIds != null && articleIds.Count > 500)
            {
                for (int offset = 0; offset < articleIds.Count; offset += 500)
                {
                    if (ct.IsCancellationRequested) return result;
                    var chunk = articleIds.Skip(offset).Take(500).ToList();
                    var p = new List<FbParameter>();
                    string w = BuildSoldeWhereClause(SoldeScope.SelectedIds, null, chunk, p, out bool ok);
                    if (!ok) continue;
                    await AppendSoldeItemsChunkAsync(result, w, p.ToArray(), pricePref, hasSolde, includeProductExpiry);
                }
            }
            else
            {
                var p = new List<FbParameter>();
                string w = BuildSoldeWhereClause(scope, filterValue, articleIds, p, out bool ok);
                if (!ok) return result;
                await AppendSoldeItemsChunkAsync(result, w, p.ToArray(), pricePref, hasSolde, includeProductExpiry);
            }

            result.Sort((a, b) => string.Compare(a.Designation, b.Designation, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static async Task AppendSoldeItemsChunkAsync(
            List<ActiveSoldeItem> target,
            string whereClause,
            FbParameter[] parms,
            SoldePriceColumnPreference pricePref,
            bool hasSolde,
            bool includeProductExpiry)
        {
            string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
            string expiryCol = includeProductExpiry
                ? @", COALESCE(
                       (SELECT MIN(l.DATE_PEREMPTION) FROM LOTS l WHERE l.ID_ARTICLE = Stock.ID_Article AND l.QUANT_RESTANTE > 0 AND l.DATE_PEREMPTION IS NOT NULL),
                       Stock.DATE_PEREMPTION
                   ) AS EffectiveExpiryDate"
                : "";
            string priceExpr = GetSalePriceSqlExpression(pricePref);
            string sql = $@"
                SELECT ID_Article, Reference, Code_barres, Designation, Category, Marque,
                       {priceExpr} AS SalePrice,
                       COALESCE(Prix_Achat, 0) AS CostPrice{soldeCols}{expiryCol}
                FROM Stock {whereClause}
                ORDER BY Designation ASC".Trim();

            DataTable dt = await DatabaseService.QueryAsync(sql, parms);
            target.AddRange(MapSoldeItems(dt, hasSolde, null));
        }

        /// <summary>Searches products directly inside BulkSoldeDialog by name, reference, barcode, or brand.</summary>
        public static async Task<List<ActiveSoldeItem>> SearchProductsForSoldeAsync(
            string query,
            SoldePriceColumnPreference pricePref = SoldePriceColumnPreference.Auto,
            int limit = 15)
        {
            if (string.IsNullOrWhiteSpace(query))
                return new List<ActiveSoldeItem>();

            bool hasSolde = await StockService.HasSoldeColumnsAsync();
            string soldeCols = hasSolde ? ", COALESCE(SOLDE_PCT, 0) AS SOLDE_PCT, SOLDE_END" : "";
            string priceExpr = GetSalePriceSqlExpression(pricePref);
            string q = query.Trim();
            int safeLimit = Math.Clamp(limit, 1, 50);

            string sql = $@"
                SELECT FIRST {safeLimit} ID_Article, Reference, Code_barres, Designation, Category, Marque,
                       {priceExpr} AS SalePrice,
                       COALESCE(Prix_Achat, 0) AS CostPrice{soldeCols}
                FROM Stock
                WHERE Code_barres = @q OR Reference STARTING WITH @q OR Designation CONTAINING @q OR Marque CONTAINING @q
                ORDER BY CASE WHEN Code_barres = @q THEN 0 WHEN Reference STARTING WITH @q THEN 1 ELSE 2 END, Designation ASC";

            DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@q", q) });
            return MapSoldeItems(dt, hasSolde, null);
        }

        /// <summary>Loads full Solde metadata for an explicit list of selected product IDs.</summary>
        public static async Task<List<ActiveSoldeItem>> GetProductsByIdsForSoldeAsync(
            IReadOnlyList<int> articleIds,
            SoldePriceColumnPreference pricePref = SoldePriceColumnPreference.Auto)
        {
            var result = new List<ActiveSoldeItem>();
            if (articleIds == null || articleIds.Count == 0)
                return result;

            bool hasSolde = await StockService.HasSoldeColumnsAsync();
            for (int offset = 0; offset < articleIds.Count; offset += 500)
            {
                var chunk = articleIds.Skip(offset).Take(500).ToList();
                var parms = new List<FbParameter>();
                string whereClause = BuildSoldeWhereClause(SoldeScope.SelectedIds, null, chunk, parms, out bool ok);
                if (!ok) continue;

                await AppendSoldeItemsChunkAsync(result, whereClause, parms.ToArray(), pricePref, hasSolde, includeProductExpiry: false);
            }
            return result;
        }

        private static List<ActiveSoldeItem> MapSoldeItems(DataTable dt, bool hasSoldeCols, DateTime? asOfDate)
        {
            var list = new List<ActiveSoldeItem>(dt.Rows.Count);
            DateTime today = (asOfDate ?? DateTime.Today).Date;
            bool hasCost = dt.Columns.Contains("CostPrice");
            bool hasExp = dt.Columns.Contains("EffectiveExpiryDate");
            foreach (DataRow r in dt.Rows)
            {
                decimal pct = hasSoldeCols && dt.Columns.Contains("SOLDE_PCT") && r["SOLDE_PCT"] != DBNull.Value
                    ? Convert.ToDecimal(r["SOLDE_PCT"]) : 0m;
                decimal price = r["SalePrice"] != DBNull.Value ? Convert.ToDecimal(r["SalePrice"]) : 0m;
                decimal cost = hasCost && r["CostPrice"] != DBNull.Value ? Convert.ToDecimal(r["CostPrice"]) : 0m;
                DateTime? end = hasSoldeCols && dt.Columns.Contains("SOLDE_END") && r["SOLDE_END"] != DBNull.Value
                    ? Convert.ToDateTime(r["SOLDE_END"]).Date : null;
                DateTime? prodExp = hasExp && r["EffectiveExpiryDate"] != DBNull.Value
                    ? Convert.ToDateTime(r["EffectiveExpiryDate"]).Date : null;
                bool expired = end.HasValue && end.Value < today;

                list.Add(new ActiveSoldeItem(
                    IdArticle: r["ID_Article"] != DBNull.Value ? Convert.ToInt32(r["ID_Article"]) : 0,
                    Reference: r["Reference"]?.ToString()?.Trim() ?? "",
                    CodeBarres: r["Code_barres"]?.ToString()?.Trim() ?? "",
                    Designation: r["Designation"]?.ToString()?.Trim() ?? "",
                    Category: r["Category"]?.ToString()?.Trim() ?? "",
                    Marque: r["Marque"]?.ToString()?.Trim() ?? "",
                    SalePrice: price,
                    SoldePct: pct,
                    SoldeEnd: end,
                    NetPrice: ComputeDiscountedUnitPrice(price, pct),
                    IsExpired: expired,
                    CostPrice: cost,
                    EffectiveExpiryDate: prodExp));
            }
            return list;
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
