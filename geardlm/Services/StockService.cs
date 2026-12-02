using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Services
{
    public enum SaveStockOutcome
    {
        Created,
        QuantityIncremented,
        TrialProductLimitExceeded,
        Failed
    }

    public sealed class StockProductInput
    {
        public int IdArticle { get; init; }
        public string Reference { get; init; } = "";
        public string CodeBarres { get; init; } = "";
        public string Designation { get; init; } = "";
        public string Marque { get; init; } = "";
        public string Category { get; init; } = "";
        public string Unit { get; init; } = "Pcs";
        public decimal Quant { get; init; }
        public decimal StockMin { get; init; }
        public decimal PrixAchat { get; init; }
        public decimal PrixGros { get; init; }
        public decimal PrixDetail { get; init; }
        public decimal Prix3 { get; init; }
        public decimal Prix4 { get; init; }
        public decimal Tva { get; init; }
        public decimal SoldePct { get; init; }
        public DateTime? SoldeEnd { get; init; }
        public byte[]? ImageData { get; init; }
    }

    public readonly record struct SaveStockResult(SaveStockOutcome Outcome, int ArticleId);

    /// <summary>
    /// Centralizes Stock product persistence so quick-add (Dashboard) and editing (Inventory)
    /// always write the complete schema and SystemLogs consistently.
    /// </summary>
    public static class StockService
    {
        private static bool? _hasTvaColumn;
        private static bool? _hasSoldeColumns;

        public static async Task<bool> HasTvaColumnAsync()
        {
            _hasTvaColumn ??= await DatabaseService.TableHasColumnAsync("STOCK", "TVA");
            return _hasTvaColumn.Value;
        }

        public static async Task<bool> HasSoldeColumnsAsync()
        {
            _hasSoldeColumns ??= await DatabaseService.TableHasColumnAsync("STOCK", "SOLDE_PCT")
                                 && await DatabaseService.TableHasColumnAsync("STOCK", "SOLDE_END");
            return _hasSoldeColumns.Value;
        }

        public static async Task<SaveStockResult> SaveOrIncrementProductAsync(StockProductInput product, int userId)
        {
            var existing = await DatabaseService.QueryAsync(
                "SELECT ID_Article, Quant FROM Stock WHERE Reference = @ref",
                new[] { new FbParameter("@ref", product.Reference) });

            if (existing.Rows.Count > 0)
            {
                decimal currentQty = existing.Rows[0]["Quant"] == DBNull.Value ? 0m : Convert.ToDecimal(existing.Rows[0]["Quant"]);
                int id = Convert.ToInt32(existing.Rows[0]["ID_Article"]);
                decimal updatedQty = currentQty + product.Quant;

                int updated = await DatabaseService.ExecuteAsync(
                    "UPDATE Stock SET Quant = @q WHERE ID_Article = @id",
                    new[] { new FbParameter("@q", updatedQty), new FbParameter("@id", id) });

                if (updated <= 0)
                    return new(SaveStockOutcome.Failed, 0);

                await DatabaseService.ExecuteAsync(
                    "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, AffectedColumn, NewValue, UserID) VALUES (@table, @op, @affId, @col, @newVal, @userId)",
                    new[]
                    {
                        new FbParameter("@table", "Stock"),
                        new FbParameter("@op", "UPDATE"),
                        new FbParameter("@affId", id),
                        new FbParameter("@col", "Quant"),
                        new FbParameter("@newVal", updatedQty.ToString("F2")),
                        new FbParameter("@userId", userId)
                    });

                return new(SaveStockOutcome.QuantityIncremented, id);
            }

            if (!LicenseService.CheckProductLimit())
                return new(SaveStockOutcome.TrialProductLimitExceeded, 0);

            bool hasTva = await HasTvaColumnAsync();
            bool hasSolde = await HasSoldeColumnsAsync();
            string extraCols = (hasTva ? ", TVA" : "") + (hasSolde ? ", SOLDE_PCT, SOLDE_END" : "");
            string extraParams = (hasTva ? ", @tva" : "") + (hasSolde ? ", @spct, @send" : "");

            var insertParms = new List<FbParameter>
            {
                new("@ref", product.Reference),
                new("@des", product.Designation),
                new("@marque", product.Marque),
                new("@category", product.Category),
                new("@cb", product.CodeBarres),
                new("@unite", string.IsNullOrWhiteSpace(product.Unit) ? "Pcs" : product.Unit),
                new("@quant", product.Quant),
                new("@smin", product.StockMin),
                new("@pa", product.PrixAchat),
                new("@pg", product.PrixGros),
                new("@pd", product.PrixDetail),
                new("@p3", product.Prix3),
                new("@p4", product.Prix4)
            };
            if (hasTva) insertParms.Add(new FbParameter("@tva", product.Tva));
            if (hasSolde)
            {
                decimal safeSolde = Math.Round(Math.Clamp(product.SoldePct, 0m, 100m), 2, MidpointRounding.AwayFromZero);
                insertParms.Add(new FbParameter("@spct", safeSolde));
                insertParms.Add(new FbParameter("@send", FbDbType.Date) { Value = safeSolde > 0m && product.SoldeEnd.HasValue ? product.SoldeEnd.Value.Date : DBNull.Value });
            }
            insertParms.Add(new FbParameter("@img",
                (object?)(product.ImageData != null ? Convert.ToBase64String(product.ImageData) : null) ?? DBNull.Value));

            int newId = await DatabaseService.ExecuteScalarAsync<int>(
                "INSERT INTO Stock (Reference, Designation, Marque, Category, Code_barres, Unit, Quant, Stock_Min, Prix_Achat, Prix_Gros, Prix_Detail, Prix_3, Prix_4" + extraCols + ", Imag) " +
                "VALUES (@ref, @des, @marque, @category, @cb, @unite, @quant, @smin, @pa, @pg, @pd, @p3, @p4" + extraParams + ", @img) RETURNING ID_Article",
                insertParms.ToArray());

            await DatabaseService.ExecuteAsync(
                "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, NewValue, UserID) VALUES (@table, @op, @affId, @newVal, @userId)",
                new[]
                {
                    new FbParameter("@table", "Stock"),
                    new FbParameter("@op", "INSERT"),
                    new FbParameter("@affId", newId),
                    new FbParameter("@newVal", product.Quant.ToString("F2")),
                    new FbParameter("@userId", userId)
                });

            return new(SaveStockOutcome.Created, newId);
        }

        public static async Task<bool> UpdateProductAsync(StockProductInput product, int userId)
        {
            bool hasTva = await HasTvaColumnAsync();
            bool hasSolde = await HasSoldeColumnsAsync();
            string sql = "UPDATE Stock SET Reference=@ref, Designation=@des, Marque=@marque, Category=@category, " +
                         "Code_barres=@cb, Unit=@unite, Quant=@quant, Stock_Min=@smin, " +
                         "Prix_Achat=@pa, Prix_Gros=@pg, Prix_Detail=@pd, Prix_3=@p3, Prix_4=@p4" +
                         (hasTva ? ", TVA=@tva" : "") +
                         (hasSolde ? ", SOLDE_PCT=@spct, SOLDE_END=@send" : "") +
                         " WHERE ID_Article=@id";

            var parms = new List<FbParameter>
            {
                new("@id", product.IdArticle),
                new("@ref", product.Reference),
                new("@des", product.Designation),
                new("@marque", product.Marque),
                new("@category", product.Category),
                new("@cb", product.CodeBarres),
                new("@unite", string.IsNullOrWhiteSpace(product.Unit) ? "Pcs" : product.Unit),
                new("@quant", product.Quant),
                new("@smin", product.StockMin),
                new("@pa", product.PrixAchat),
                new("@pg", product.PrixGros),
                new("@pd", product.PrixDetail),
                new("@p3", product.Prix3),
                new("@p4", product.Prix4)
            };
            if (hasTva) parms.Add(new FbParameter("@tva", product.Tva));
            if (hasSolde)
            {
                decimal safeSolde = Math.Round(Math.Clamp(product.SoldePct, 0m, 100m), 2, MidpointRounding.AwayFromZero);
                parms.Add(new FbParameter("@spct", safeSolde));
                parms.Add(new FbParameter("@send", FbDbType.Date) { Value = safeSolde > 0m && product.SoldeEnd.HasValue ? product.SoldeEnd.Value.Date : DBNull.Value });
            }

            int result = await DatabaseService.ExecuteOrThrowAsync(sql, parms.ToArray());
            if (result <= 0) return false;

            if (product.ImageData != null)
            {
                string imgBase64 = Convert.ToBase64String(product.ImageData);
                int imgResult = await DatabaseService.ExecuteAsync(
                    "UPDATE Stock SET Imag = @img WHERE ID_Article = @id",
                    new FbParameter[]
                    {
                        new("@id", product.IdArticle),
                        new("@img", imgBase64)
                    });
                if (imgResult <= 0) return false;
            }

            await DatabaseService.ExecuteAsync(
                "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, UserID) VALUES (@table, @op, @affId, @userId)",
                new[]
                {
                    new FbParameter("@table", "Stock"),
                    new FbParameter("@op", "UPDATE"),
                    new FbParameter("@affId", product.IdArticle),
                    new FbParameter("@userId", userId)
                });

            return true;
        }
    }
}
