using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Models;

namespace Nexus.Services
{
    public sealed record PurchaseInvoiceDiff(
        IReadOnlyList<PurchaseItem> Added,
        IReadOnlyList<PurchaseItem> Removed,
        IReadOnlyList<PurchaseItem> Changed);

    public sealed record LoadedPurchaseInvoice(List<PurchaseItem> Items, int? FournisseurId);

    /// <summary>
    /// Encapsulates purchase invoice loading, edit diffing, and transactional Firebird persistence into <c>Achats</c>.
    /// </summary>
    public static class PurchaseService
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static List<PurchaseItem> CloneItems(IEnumerable<PurchaseItem> items) =>
            items.Select(i => new PurchaseItem
            {
                Reference = i.Reference,
                CodeBarres = i.CodeBarres,
                Designation = i.Designation,
                Marque = i.Marque,
                Category = i.Category,
                Unit = i.Unit,
                Qty = i.Qty,
                Price = i.Price,
                PrixGros = i.PrixGros,
                PrixDetail = i.PrixDetail,
                StockMin = i.StockMin,
                Tva = i.Tva,
                DatePeremption = i.DatePeremption
            }).ToList();

        public static PurchaseInvoiceDiff ComputeInvoiceDiff(
            IReadOnlyList<PurchaseItem> originalItems,
            IReadOnlyList<PurchaseItem> currentItems)
        {
            var added = currentItems.Where(p => !originalItems.Any(o => o.Reference == p.Reference)).ToList();
            var removed = originalItems.Where(o => !currentItems.Any(p => p.Reference == o.Reference)).ToList();
            var kept = currentItems.Where(p => originalItems.Any(o => o.Reference == p.Reference)).ToList();
            var changed = kept.Where(p =>
            {
                var o = originalItems.First(x => x.Reference == p.Reference);
                return o.Qty != p.Qty
                    || o.Price != p.Price
                    || o.Unit != p.Unit
                    || o.Designation != p.Designation
                    || o.Marque != p.Marque
                    || o.CodeBarres != p.CodeBarres
                    || o.Category != p.Category
                    || o.StockMin != p.StockMin
                    || o.Tva != p.Tva
                    || o.DatePeremption != p.DatePeremption
                    || o.PrixGros != p.PrixGros
                    || o.PrixDetail != p.PrixDetail;
            }).ToList();

            return new PurchaseInvoiceDiff(added, removed, changed);
        }

        public static async Task<LoadedPurchaseInvoice> LoadInvoiceAsync(string invoiceNo)
        {
            const string sql = @"
                SELECT a.Reference, a.Code_barres, a.Designation, a.Marque, a.Category, a.Unit, a.Quant, a.Prix_Achat, a.ID_Fournisseurs,
                       a.STOCK_MIN, a.TVA, a.DATE_PEREMPTION, a.Prix_Gros, a.Prix_Detail
                FROM Achats a
                WHERE a.N_Facture = @facture";

            DataTable dt = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@facture", invoiceNo) });
            var items = new List<PurchaseItem>(dt.Rows.Count);
            foreach (DataRow row in dt.Rows)
            {
                items.Add(new PurchaseItem
                {
                    Reference = row["Reference"] == DBNull.Value ? "" : row["Reference"].ToString() ?? "",
                    CodeBarres = row["Code_barres"] == DBNull.Value ? "" : row["Code_barres"].ToString() ?? "",
                    Designation = row["Designation"] == DBNull.Value ? "" : row["Designation"].ToString() ?? "",
                    Marque = row["Marque"] == DBNull.Value ? "" : row["Marque"].ToString() ?? "",
                    Category = dt.Columns.Contains("Category") && row["Category"] != DBNull.Value ? row["Category"].ToString() ?? "" : "",
                    Unit = row["Unit"] == DBNull.Value ? "Pcs" : row["Unit"].ToString() ?? "",
                    Qty = row["Quant"] == DBNull.Value ? 0m : Convert.ToDecimal(row["Quant"], Inv),
                    Price = row["Prix_Achat"] == DBNull.Value ? 0m : Convert.ToDecimal(row["Prix_Achat"], Inv),
                    PrixGros = dt.Columns.Contains("Prix_Gros") && row["Prix_Gros"] != DBNull.Value ? Convert.ToDecimal(row["Prix_Gros"], Inv) : 0m,
                    PrixDetail = dt.Columns.Contains("Prix_Detail") && row["Prix_Detail"] != DBNull.Value ? Convert.ToDecimal(row["Prix_Detail"], Inv) : 0m,
                    StockMin = dt.Columns.Contains("STOCK_MIN") && row["STOCK_MIN"] != DBNull.Value ? Convert.ToDecimal(row["STOCK_MIN"], Inv) : null,
                    Tva = dt.Columns.Contains("TVA") && row["TVA"] != DBNull.Value ? Convert.ToDecimal(row["TVA"], Inv) : null,
                    DatePeremption = dt.Columns.Contains("DATE_PEREMPTION") && row["DATE_PEREMPTION"] != DBNull.Value ? Convert.ToDateTime(row["DATE_PEREMPTION"]) : null
                });
            }

            int? fournisseurId = dt.Rows.Count > 0 && dt.Rows[0]["ID_Fournisseurs"] != DBNull.Value
                ? Convert.ToInt32(dt.Rows[0]["ID_Fournisseurs"])
                : null;

            return new LoadedPurchaseInvoice(items, fournisseurId);
        }

        public static (string[] Commands, FbParameter[][] Params) BuildPurchaseTransaction(
            string invoiceNo,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> items,
            decimal paidAmount = 0m,
            string? paymentNotes = null)
        {
            if (string.IsNullOrWhiteSpace(invoiceNo))
                throw new ArgumentException("Invoice number is required.", nameof(invoiceNo));
            if (items == null || items.Count == 0)
                throw new ArgumentException("At least one purchase line is required.", nameof(items));

            var commands = new List<string>();
            var paramsList = new List<FbParameter[]>();

            // Insert supplier payment BEFORE Achats so TRG_ACHATDETAILS_SNAPSHOT_INS captures post-payment Versement.
            if (fournisseurId.GetValueOrDefault() > 0 && paidAmount > 0m)
            {
                string safeNotes = (paymentNotes ?? $"Achat #{invoiceNo}").Trim();
                if (safeNotes.Length > 50) safeNotes = safeNotes.Substring(0, 50);

                commands.Add(
                    "INSERT INTO FournisseurPayments (ID_Fournisseurs, Versement, Notes, Date_Versement, UserID) " +
                    "VALUES (@fid, @amount, @notes, CURRENT_TIMESTAMP, @uid)");
                paramsList.Add(new FbParameter[]
                {
                    new("@fid", FbDbType.Integer) { Value = fournisseurId!.Value },
                    new("@amount", FbDbType.Decimal) { Value = paidAmount },
                    new("@notes", FbDbType.VarChar, 50) { Value = safeNotes },
                    new("@uid", FbDbType.Integer) { Value = userId }
                });
            }

            AddItemInsertCommands(invoiceNo, fournisseurId, userId, items, commands, paramsList);
            AddAchatLogCommand("INSERT", invoiceNo, userId, commands, paramsList);

            return (commands.ToArray(), paramsList.ToArray());
        }

        public static Task SaveNewInvoiceAsync(
            string invoiceNo,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> items)
            => RecordPurchaseWithPaymentAsync(invoiceNo, fournisseurId, userId, items);

        public static async Task RecordPurchaseWithPaymentAsync(
            string invoiceNo,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> items,
            decimal paidAmount = 0m,
            string? paymentNotes = null)
        {
            if (items == null || items.Count == 0) return;
            var (commands, paramsArray) = BuildPurchaseTransaction(invoiceNo, fournisseurId, userId, items, paidAmount, paymentNotes);
            await DatabaseService.ExecuteTransactionAsync(commands, paramsArray);
        }

        public static async Task SaveEditedInvoiceAsync(
            string invoiceNo,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> originalItems,
            IReadOnlyList<PurchaseItem> currentItems)
        {
            var diff = ComputeInvoiceDiff(originalItems, currentItems);
            var commands = new List<string>();
            var paramsList = new List<FbParameter[]>();

            if (diff.Removed.Count > 0)
            {
                var dr = diff.Removed.Select((_, i) => $"@dr{i}").ToList();
                commands.Add($"DELETE FROM Achats WHERE N_Facture = @facture AND Reference IN ({string.Join(",", dr)})");
                var dp = new List<FbParameter> { new("@facture", invoiceNo) };
                dp.AddRange(diff.Removed.Select((r, i) =>
                    new FbParameter($"@dr{i}", string.IsNullOrWhiteSpace(r.Reference) ? (object)DBNull.Value : r.Reference)));
                paramsList.Add(dp.ToArray());
            }

            if (diff.Changed.Count > 0)
            {
                var (sql, up) = BuildBulkUpdateCommand(invoiceNo, diff.Changed);
                commands.Add(sql);
                paramsList.Add(up);
            }

            if (diff.Added.Count > 0)
                AddItemInsertCommands(invoiceNo, fournisseurId, userId, diff.Added, commands, paramsList);

            if (diff.Removed.Count > 0 || diff.Changed.Count > 0 || diff.Added.Count > 0)
                AddAchatLogCommand("UPDATE", invoiceNo, userId, commands, paramsList);

            if (commands.Count > 0)
                await DatabaseService.ExecuteTransactionAsync(commands.ToArray(), paramsList.ToArray());
        }

        private static (string Sql, FbParameter[] Parameters) BuildBulkUpdateCommand(string invoiceNo, IReadOnlyList<PurchaseItem> changed)
        {
            var sb = new StringBuilder(@"
UPDATE Achats SET
    Code_barres = CASE Reference");
            var up = new List<FbParameter> { new("@facture", invoiceNo) };

            for (int i = 0; i < changed.Count; i++)
            {
                sb.Append($" WHEN @cr{i} THEN @cb{i}");
                up.Add(new FbParameter($"@cr{i}", changed[i].Reference));
                up.Add(new FbParameter($"@cb{i}", string.IsNullOrWhiteSpace(changed[i].CodeBarres) ? (object)DBNull.Value : changed[i].CodeBarres));
            }

            void AppendCaseColumn(string colName, string paramPrefix, Func<PurchaseItem, object> selector)
            {
                sb.Append($" END, {colName} = CASE Reference");
                for (int i = 0; i < changed.Count; i++)
                {
                    sb.Append($" WHEN @cr{i} THEN @{paramPrefix}{i}");
                    up.Add(new FbParameter($"@{paramPrefix}{i}", selector(changed[i])));
                }
            }

            AppendCaseColumn("Designation", "des", x => x.Designation ?? "");
            AppendCaseColumn("Marque", "ma", x => string.IsNullOrWhiteSpace(x.Marque) ? (object)DBNull.Value : x.Marque);
            AppendCaseColumn("Category", "cat", x => string.IsNullOrWhiteSpace(x.Category) ? (object)DBNull.Value : x.Category);
            AppendCaseColumn("Unit", "un", x => x.Unit ?? "Pcs");
            AppendCaseColumn("Prix_Achat", "pr", x => x.Price);
            AppendCaseColumn("Quant", "qt", x => x.Qty);
            AppendCaseColumn("Prix_Gros", "pg", x => x.PrixGros);
            AppendCaseColumn("Prix_Detail", "pd", x => x.PrixDetail);
            AppendCaseColumn("STOCK_MIN", "min", x => x.StockMin ?? (object)DBNull.Value);
            AppendCaseColumn("TVA", "tva", x => x.Tva ?? (object)DBNull.Value);
            AppendCaseColumn("DATE_PEREMPTION", "exp", x => x.DatePeremption ?? (object)DBNull.Value);

            sb.Append(" END WHERE N_Facture = @facture AND Reference IN (");
            sb.Append(string.Join(",", changed.Select((_, i) => $"@cr{i}")));
            sb.Append(")");

            return (sb.ToString(), up.ToArray());
        }

        private static void AddItemInsertCommands(
            string invoiceNo,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> items,
            List<string> commands,
            List<FbParameter[]> paramsList)
        {
            const string insertSql =
                "INSERT INTO Achats (UserID, N_Facture, ID_Fournisseurs, Code_barres, Reference, Designation, Marque, Category, Unit, Prix_Achat, Quant, STOCK_MIN, TVA, DATE_PEREMPTION, Prix_Gros, Prix_Detail) " +
                "VALUES (@userId, @facture, @fournisseurId, @codeBarres, @ref, @des, @marque, @category, @unit, @prix, @qty, @min, @tva, @exp, @pg, @pd)";

            foreach (var item in items)
            {
                commands.Add(insertSql);
                paramsList.Add(new FbParameter[]
                {
                    new("@userId", userId),
                    new("@facture", invoiceNo),
                    new("@fournisseurId", fournisseurId ?? (object)DBNull.Value),
                    new("@codeBarres", string.IsNullOrWhiteSpace(item.CodeBarres) ? (object)DBNull.Value : item.CodeBarres),
                    new("@ref", string.IsNullOrWhiteSpace(item.Reference) ? (object)DBNull.Value : item.Reference),
                    new("@des", item.Designation ?? ""),
                    new("@marque", string.IsNullOrWhiteSpace(item.Marque) ? (object)DBNull.Value : item.Marque),
                    new("@category", string.IsNullOrWhiteSpace(item.Category) ? (object)DBNull.Value : item.Category),
                    new("@unit", item.Unit ?? "Pcs"),
                    new("@prix", item.Price),
                    new("@qty", item.Qty),
                    new("@min", item.StockMin ?? (object)DBNull.Value),
                    new("@tva", item.Tva ?? (object)DBNull.Value),
                    new("@exp", item.DatePeremption ?? (object)DBNull.Value),
                    new("@pg", item.PrixGros),
                    new("@pd", item.PrixDetail)
                });
            }
        }

        private static void AddAchatLogCommand(
            string operationType,
            string invoiceNo,
            int userId,
            List<string> commands,
            List<FbParameter[]> paramsList)
        {
            commands.Add(
                $"INSERT INTO SystemLogs (TableName, OperationType, AffectedID, AffectedColumn, UserID, NewValue, IsRead) " +
                $"SELECT 'AchatDetails', '{operationType}', COALESCE((SELECT FIRST 1 IDDetail FROM AchatDetails WHERE N_Facture = @lf ORDER BY IDDetail DESC), 0), " +
                $"'Montant', CAST(@lu AS INTEGER), CAST(COALESCE((SELECT SUM(COALESCE(a.Montant,0)) FROM Achats a WHERE a.N_Facture = @lf), 0) AS VARCHAR(50)), 0 FROM RDB$DATABASE");
            paramsList.Add(new FbParameter[] { new("@lf", invoiceNo), new("@lu", userId) });
        }
    }
}
