using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;

namespace Nexus.Services
{
    public readonly record struct SaleLineInput(int ArticleId, decimal Quant, string Unit, decimal UnitPrice);
    public readonly record struct CreditPolicyInfo(decimal CreditCeiling, bool AlertEnabled, short BlockPolicy);

    /// <summary>
    /// Handles wholesale/retail sales validation queries and atomic persistence into <c>VentesG</c>.
    /// </summary>
    public static class SalesService
    {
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

        public static async Task RecordSaleAsync(string invoiceNumber, int clientId, int userId, IReadOnlyList<SaleLineInput> lines)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber))
                throw new ArgumentException("Invoice number is required.", nameof(invoiceNumber));
            if (lines == null || lines.Count == 0)
                return;

            var commands = new List<string>();
            var paramsList = new List<FbParameter[]>();

            const string insertSql =
                "INSERT INTO VentesG (UserID, N_Facture, ID_Client, ID_Article, Quant, Unit, Prix_Gros) " +
                "VALUES (@userId, @nFacture, @idClient, @artic, @quant, @unit, @prix)";

            foreach (var line in lines)
            {
                commands.Add(insertSql);
                paramsList.Add(new FbParameter[]
                {
                    new("@userId", FbDbType.Integer) { Value = userId },
                    new("@nFacture", FbDbType.VarChar, 50) { Value = invoiceNumber },
                    new("@idClient", FbDbType.Integer) { Value = clientId > 0 ? (object)clientId : DBNull.Value },
                    new("@artic", FbDbType.Integer) { Value = line.ArticleId },
                    new("@quant", FbDbType.Decimal) { Value = line.Quant },
                    new("@unit", FbDbType.VarChar, 20) { Value = (object?)line.Unit ?? DBNull.Value },
                    new("@prix", FbDbType.Decimal) { Value = line.UnitPrice }
                });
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

            await DatabaseService.ExecuteTransactionAsync(commands.ToArray(), paramsList.ToArray());
        }
    }
}
