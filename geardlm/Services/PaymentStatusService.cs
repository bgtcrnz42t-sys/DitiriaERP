using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Resources;

namespace Nexus.Services
{
    public enum InvoicePaymentState
    {
        Paid,
        Partial,
        Unpaid
    }

    public enum PartyAccountState
    {
        Unpaid,
        Partial,
        Settled,
        Advance,
        NoActivity
    }

    public readonly record struct InvoicePaymentInfo(
        decimal Total,
        decimal Paid,
        decimal Remaining,
        int StatutDette,
        int? CycleId,
        InvoicePaymentState State)
    {
        public string StatusLabel => State switch
        {
            InvoicePaymentState.Paid => CycleId.HasValue && CycleId.Value > 0
                ? $"{Strings.pay_status_paid} (#{CycleId.Value})"
                : Strings.pay_status_paid,
            InvoicePaymentState.Partial => Strings.pay_status_partial,
            _ => Strings.pay_status_unpaid
        };

        public string StatusHex => State switch
        {
            InvoicePaymentState.Paid => "#047857",
            InvoicePaymentState.Partial => "#B45309",
            _ => "#DC2626"
        };

        public string StatusBgHex => State switch
        {
            InvoicePaymentState.Paid => "#DCFCE7",
            InvoicePaymentState.Partial => "#FEF3C7",
            _ => "#FEE2E2"
        };
    }

    public sealed class PartyPaymentReportRow
    {
        public int ID { get; set; }
        public string Name { get; set; } = "";
        public string Phone { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public PartyAccountState State { get; set; }
        public DateTime? LastPaymentDate { get; set; }
        public decimal LastPaymentAmount { get; set; }
        public DateTime? LastInvoiceDate { get; set; }
        public decimal TotalHistoricalPaid { get; set; }
        public int ClosedCycleCount { get; set; }

        public string StatusLabel => State switch
        {
            PartyAccountState.Unpaid => Strings.pay_status_unpaid,
            PartyAccountState.Partial => Strings.pay_status_partial,
            PartyAccountState.Settled => Strings.pay_status_settled,
            PartyAccountState.Advance => Strings.pay_status_advance,
            _ => Strings.pay_status_no_activity
        };

        public string StatusHex => State switch
        {
            PartyAccountState.Unpaid => "#DC2626",
            PartyAccountState.Partial => "#B45309",
            PartyAccountState.Settled => "#047857",
            PartyAccountState.Advance => "#2563EB",
            _ => "#64748B"
        };

        public string StatusBgHex => State switch
        {
            PartyAccountState.Unpaid => "#FEE2E2",
            PartyAccountState.Partial => "#FEF3C7",
            PartyAccountState.Settled => "#DCFCE7",
            PartyAccountState.Advance => "#DBEAFE",
            _ => "#F1F5F9"
        };

        public string LastPaymentDisplay => LastPaymentDate.HasValue
            ? $"{LastPaymentAmount:N2} DA ({LastPaymentDate.Value:dd/MM/yyyy})"
            : "-";

        public string LastActivityDisplay => LastInvoiceDate.HasValue
            ? LastInvoiceDate.Value.ToString("dd/MM/yyyy")
            : "-";
    }

    public sealed class PaymentJournalEntry
    {
        public int PaymentId { get; set; }
        public int PartyId { get; set; }
        public string PartyName { get; set; } = "";
        public string Phone { get; set; } = "";
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }
        public string Notes { get; set; } = "";
        public int Statut { get; set; } = 1;
        public int? CycleId { get; set; }
        public string CycleBadge => Statut == 0
            ? string.Format(Strings.cycle_status_settled_fmt, CycleId ?? 0)
            : Strings.cycle_status_active;
        public string CycleHex => Statut == 0 ? "#64748B" : "#047857";
    }

    /// <summary>
    /// Shared payment status &amp; FIFO allocation engine for Sales, Purchases, Customer, and Supplier reports.
    /// Uses batch queries indexed on <c>(ID_Client/ID_Fournisseurs, Statut_Dette)</c> to answer
    /// "who paid and who has not" with O(1) page round-trips.
    /// </summary>
    public static class PaymentStatusService
    {
        private readonly record struct OpenInvoiceHeader(string InvoiceNo, int PartyId, decimal Montant, int StatutDette, int? CycleId);

        /// <summary>
        /// Computes Paid/Remaining/State per invoice number for all parties present on the current page.
        /// Closed (<c>Statut_Dette = 0</c>) and walk-in invoices resolve directly to Paid without FIFO.
        /// </summary>
        public static async Task<Dictionary<string, InvoicePaymentInfo>> ComputeInvoicePaymentMapAsync(
            bool isPurchase,
            IReadOnlyList<int> partyIds,
            Func<string, FbParameter[]?, Task<DataTable>>? queryExecutor = null)
        {
            var runQuery = queryExecutor ?? ((sql, p) => DatabaseService.QueryAsync(sql, p));
            var result = new Dictionary<string, InvoicePaymentInfo>(StringComparer.OrdinalIgnoreCase);
            var distinctIds = partyIds.Where(id => id > 0).Distinct().ToList();
            if (distinctIds.Count == 0) return result;

            string detailTable = isPurchase ? "AchatDetails" : "VenteDetails";
            string detailIdCol = isPurchase ? "IDDETAIL" : "ID_Detail";
            string partyTable = isPurchase ? "Fournisseurs" : "Clients";
            string fkCol = isPurchase ? "ID_Fournisseurs" : "ID_Client";
            string dateCol = isPurchase ? "Date_Achat" : "Date_Vente";

            var idParams = new string[distinctIds.Count];
            var pars = new FbParameter[distinctIds.Count];
            for (int i = 0; i < distinctIds.Count; i++)
            {
                idParams[i] = $"@pid{i}";
                pars[i] = new FbParameter($"@pid{i}", distinctIds[i]);
            }
            string inList = string.Join(",", idParams);

            try
            {
                // Fetch current active Versement pool per party
                DataTable dtParty = await runQuery(
                    $"SELECT {fkCol}, COALESCE(Versement, 0) AS Versement FROM {partyTable} WHERE {fkCol} IN ({inList})",
                    pars);

                var versementByParty = new Dictionary<int, decimal>(dtParty.Rows.Count);
                foreach (DataRow r in dtParty.Rows)
                    versementByParty[Convert.ToInt32(r[fkCol])] = Math.Max(0m, ToDec(r["Versement"]));

                // Fetch only active open-cycle invoices chronologically (fast via composite index)
                string invSql;
                DataTable dtInv;
                try
                {
                    invSql = $@"SELECT N_Facture, {fkCol}, COALESCE(Montant, 0) AS Montant,
                                       COALESCE(Statut_Dette, 1) AS StatutDette, CYCLE_ID
                                FROM {detailTable}
                                WHERE {fkCol} IN ({inList}) AND COALESCE(Statut_Dette, 1) = 1
                                ORDER BY {dateCol} ASC, {detailIdCol} ASC";
                    dtInv = await runQuery(invSql, pars.Select(p => new FbParameter(p.ParameterName, p.Value)).ToArray());
                }
                catch
                {
                    invSql = $@"SELECT N_Facture, {fkCol}, COALESCE(Montant, 0) AS Montant,
                                       COALESCE(Statut_Dette, 1) AS StatutDette
                                FROM {detailTable}
                                WHERE {fkCol} IN ({inList}) AND COALESCE(Statut_Dette, 1) = 1
                                ORDER BY {dateCol} ASC, {detailIdCol} ASC";
                    dtInv = await runQuery(invSql, pars.Select(p => new FbParameter(p.ParameterName, p.Value)).ToArray());
                }

                var byParty = new Dictionary<int, List<OpenInvoiceHeader>>();
                foreach (DataRow r in dtInv.Rows)
                {
                    string invNo = r["N_Facture"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(invNo)) continue;
                    int pid = Convert.ToInt32(r[fkCol]);
                    int statut = ToInt(r["StatutDette"], 1);
                    int? cid = dtInv.Columns.Contains("CYCLE_ID") && r["CYCLE_ID"] != DBNull.Value
                        ? Convert.ToInt32(r["CYCLE_ID"]) : null;
                    decimal montant = Math.Max(0m, ToDec(r["Montant"]));

                    if (!byParty.TryGetValue(pid, out var list))
                    {
                        list = new List<OpenInvoiceHeader>();
                        byParty[pid] = list;
                    }
                    list.Add(new OpenInvoiceHeader(invNo, pid, montant, statut, cid));
                }

                foreach (var (pid, invoices) in byParty)
                {
                    decimal pool = versementByParty.TryGetValue(pid, out var v) ? v : 0m;
                    foreach (var inv in invoices)
                    {
                        decimal total = inv.Montant;
                        decimal allocated = Math.Min(pool, total);
                        pool -= allocated;
                        decimal remaining = Math.Max(0m, total - allocated);

                        var state = ClassifyInvoiceState(total, allocated, remaining, inv.StatutDette);
                        result[inv.InvoiceNo] = new InvoicePaymentInfo(total, allocated, remaining, inv.StatutDette, inv.CycleId, state);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("PaymentStatusService", $"FIFO map computation warning: {ex.Message}", ex);
            }

            return result;
        }

        public static InvoicePaymentInfo ResolveInvoicePaymentInfo(
            string invoiceNo,
            int partyId,
            decimal total,
            int statutDette,
            int? cycleId,
            IReadOnlyDictionary<string, InvoicePaymentInfo> openCycleMap)
        {
            decimal safeTotal = Math.Max(0m, total);
            if (partyId <= 0 || statutDette == 0)
                return new InvoicePaymentInfo(safeTotal, safeTotal, 0m, statutDette, cycleId, InvoicePaymentState.Paid);

            if (openCycleMap.TryGetValue(invoiceNo, out var mapped))
                return mapped;

            // Open invoice not in map -> unpaid fallback
            return new InvoicePaymentInfo(safeTotal, 0m, safeTotal, statutDette, cycleId,
                safeTotal <= 0.005m ? InvoicePaymentState.Paid : InvoicePaymentState.Unpaid);
        }

        public static InvoicePaymentState ClassifyInvoiceState(decimal total, decimal paid, decimal remaining, int statutDette)
        {
            if (statutDette == 0 || remaining <= 0.005m) return InvoicePaymentState.Paid;
            if (paid > 0.005m) return InvoicePaymentState.Partial;
            return total <= 0.005m ? InvoicePaymentState.Paid : InvoicePaymentState.Unpaid;
        }

        /// <summary>
        /// Loads customer or supplier account snapshot enriched with payment status, last payment,
        /// last invoice date, and closed cycle count so settled accounts are clearly distinguished from inactive ones.
        /// </summary>
        public static async Task<List<PartyPaymentReportRow>> LoadPartyPaymentStatusesAsync(
            bool isSupplier,
            string search = "",
            int? partyId = null,
            Func<string, FbParameter[]?, Task<DataTable>>? queryExecutor = null)
        {
            var runQuery = queryExecutor ?? ((s, p) => DatabaseService.QueryAsync(s, p));
            string partyTable = isSupplier ? "Fournisseurs" : "Clients";
            string fkCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";
            string nameCol = isSupplier ? "Nom" : "Nom_Client";
            string phoneCol = isSupplier ? "Phone" : "Telephone";
            string payTable = isSupplier ? "FournisseurPayments" : "CustomerPayments";
            string detailTable = isSupplier ? "AchatDetails" : "VenteDetails";
            string dateCol = isSupplier ? "Date_Achat" : "Date_Vente";

            var parms = new List<FbParameter>();
            var conds = new List<string> { "(IsActive IS NULL OR IsActive = 1)" };
            if (partyId.HasValue && partyId.Value > 0)
            {
                conds.Add($"{fkCol} = @pid");
                parms.Add(new FbParameter("@pid", partyId.Value));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                conds.Add($"(LOWER({nameCol}) LIKE @sp OR LOWER({phoneCol}) LIKE @sp)");
                parms.Add(new FbParameter("@sp", $"%{search.Trim().ToLowerInvariant()}%"));
            }

            string sql = $@"SELECT {fkCol}, {nameCol}, {phoneCol},
                                   COALESCE(Credit, 0) AS Credit,
                                   COALESCE(Versement, 0) AS Versement,
                                   COALESCE(Remise, 0) AS Remise
                            FROM {partyTable}
                            WHERE {string.Join(" AND ", conds)}
                            ORDER BY {nameCol}";
            DataTable dt = await runQuery(sql, parms.ToArray());

            var rows = new List<PartyPaymentReportRow>(dt.Rows.Count);
            if (dt.Rows.Count == 0) return rows;

            // Aggregate payments history once across all active parties
            var payAgg = new Dictionary<int, (DateTime? LastDate, decimal LastAmt, decimal TotalPaid, int ClosedCycles)>();
            try
            {
                string payAggSql = $@"
                    SELECT p.{fkCol},
                           MAX(p.Date_Versement) AS LastPayDate,
                           SUM(COALESCE(p.Versement, 0)) AS TotalPaid,
                           COUNT(DISTINCT CASE WHEN COALESCE(p.Statut, 1) = 0 THEN p.CYCLE_ID END) AS ClosedCycles,
                           (SELECT FIRST 1 p2.Versement FROM {payTable} p2
                            WHERE p2.{fkCol} = p.{fkCol}
                            ORDER BY p2.Date_Versement DESC, p2.PaymentID DESC) AS LastAmt
                    FROM {payTable} p
                    WHERE p.{fkCol} IS NOT NULL
                    GROUP BY p.{fkCol}";
                DataTable dtPay = await runQuery(payAggSql, null);
                foreach (DataRow pr in dtPay.Rows)
                {
                    int pid = Convert.ToInt32(pr[fkCol]);
                    DateTime? ld = pr["LastPayDate"] != DBNull.Value ? ParseDt(pr["LastPayDate"]) : null;
                    payAgg[pid] = (ld, ToDec(pr["LastAmt"]), ToDec(pr["TotalPaid"]), ToInt(pr["ClosedCycles"]));
                }
            }
            catch
            {
                // Older schema fallback without Statut/CYCLE_ID
                try
                {
                    DataTable dtPay = await runQuery($@"
                        SELECT p.{fkCol},
                               MAX(p.Date_Versement) AS LastPayDate,
                               SUM(COALESCE(p.Versement, 0)) AS TotalPaid,
                               (SELECT FIRST 1 p2.Versement FROM {payTable} p2
                                WHERE p2.{fkCol} = p.{fkCol}
                                ORDER BY p2.Date_Versement DESC, p2.PaymentID DESC) AS LastAmt
                        FROM {payTable} p
                        WHERE p.{fkCol} IS NOT NULL
                        GROUP BY p.{fkCol}", null);
                    foreach (DataRow pr in dtPay.Rows)
                    {
                        int pid = Convert.ToInt32(pr[fkCol]);
                        DateTime? ld = pr["LastPayDate"] != DBNull.Value ? ParseDt(pr["LastPayDate"]) : null;
                        payAgg[pid] = (ld, ToDec(pr["LastAmt"]), ToDec(pr["TotalPaid"]), 0);
                    }
                }
                catch { }
            }

            // Aggregate last invoice date per party once
            var invAgg = new Dictionary<int, (DateTime? LastDate, int Count)>();
            try
            {
                DataTable dtInv = await runQuery($@"
                    SELECT {fkCol}, MAX({dateCol}) AS LastInvDate, COUNT(*) AS Cnt
                    FROM {detailTable}
                    WHERE {fkCol} IS NOT NULL
                    GROUP BY {fkCol}", null);
                foreach (DataRow ir in dtInv.Rows)
                {
                    int pid = Convert.ToInt32(ir[fkCol]);
                    DateTime? ld = ir["LastInvDate"] != DBNull.Value ? ParseDt(ir["LastInvDate"]) : null;
                    invAgg[pid] = (ld, ToInt(ir["Cnt"]));
                }
            }
            catch { }

            foreach (DataRow r in dt.Rows)
            {
                int id = Convert.ToInt32(r[fkCol]);
                decimal credit = ToDec(r["Credit"]);
                decimal versement = ToDec(r["Versement"]);
                decimal remise = ToDec(r["Remise"]);

                payAgg.TryGetValue(id, out var pa);
                invAgg.TryGetValue(id, out var ia);

                bool hasHistory = pa.TotalPaid > 0.005m || ia.Count > 0 || pa.ClosedCycles > 0;
                PartyAccountState state = ClassifyPartyAccount(credit, versement, remise, hasHistory);

                rows.Add(new PartyPaymentReportRow
                {
                    ID = id,
                    Name = r[nameCol]?.ToString()?.Trim() ?? "",
                    Phone = r[phoneCol]?.ToString()?.Trim() ?? "",
                    Credit = credit,
                    Versement = versement,
                    Remise = remise,
                    State = state,
                    LastPaymentDate = pa.LastDate,
                    LastPaymentAmount = pa.LastAmt,
                    LastInvoiceDate = ia.LastDate,
                    TotalHistoricalPaid = pa.TotalPaid,
                    ClosedCycleCount = pa.ClosedCycles
                });
            }

            return rows;
        }

        public static PartyAccountState ClassifyPartyAccount(decimal credit, decimal versement, decimal remise, bool hasHistory)
        {
            if (remise > 0.005m)
                return versement > 0.005m ? PartyAccountState.Partial : PartyAccountState.Unpaid;
            if (remise < -0.005m)
                return PartyAccountState.Advance;
            return hasHistory || credit > 0.005m || versement > 0.005m
                ? PartyAccountState.Settled
                : PartyAccountState.NoActivity;
        }

        /// <summary>
        /// Loads chronological payments collected (or made to suppliers) within a date range.
        /// </summary>
        public static async Task<List<PaymentJournalEntry>> LoadPaymentsJournalAsync(
            bool isSupplier,
            DateTime fromDate,
            DateTime toExclusive,
            int? partyId = null,
            string search = "",
            Func<string, FbParameter[]?, Task<DataTable>>? queryExecutor = null)
        {
            var runQuery = queryExecutor ?? ((s, p) => DatabaseService.QueryAsync(s, p));
            string partyTable = isSupplier ? "Fournisseurs" : "Clients";
            string payTable = isSupplier ? "FournisseurPayments" : "CustomerPayments";
            string fkCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";
            string nameCol = isSupplier ? "Nom" : "Nom_Client";
            string phoneCol = isSupplier ? "Phone" : "Telephone";

            var conds = new List<string> { "p.Date_Versement >= @from", "p.Date_Versement < @to" };
            var parms = new List<FbParameter>
            {
                new("@from", fromDate.Date),
                new("@to", toExclusive.Date)
            };

            if (partyId.HasValue && partyId.Value > 0)
            {
                conds.Add($"p.{fkCol} = @pid");
                parms.Add(new FbParameter("@pid", partyId.Value));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                conds.Add($"(LOWER(c.{nameCol}) LIKE @sp OR LOWER(p.Notes) LIKE @sp)");
                parms.Add(new FbParameter("@sp", $"%{search.Trim().ToLowerInvariant()}%"));
            }

            string where = string.Join(" AND ", conds);
            DataTable dt;
            try
            {
                dt = await runQuery($@"
                    SELECT p.PaymentID, COALESCE(p.{fkCol}, 0) AS PartyId,
                           COALESCE(c.{nameCol}, '') AS PartyName,
                           COALESCE(c.{phoneCol}, '') AS Phone,
                           p.Date_Versement, COALESCE(p.Versement, 0) AS Versement,
                           COALESCE(p.Notes, '') AS Notes,
                           COALESCE(p.Statut, 1) AS Statut, p.CYCLE_ID
                    FROM {payTable} p
                    LEFT JOIN {partyTable} c ON c.{fkCol} = p.{fkCol}
                    WHERE {where}
                    ORDER BY p.Date_Versement DESC, p.PaymentID DESC",
                    parms.ToArray());
            }
            catch
            {
                dt = await runQuery($@"
                    SELECT p.PaymentID, COALESCE(p.{fkCol}, 0) AS PartyId,
                           COALESCE(c.{nameCol}, '') AS PartyName,
                           COALESCE(c.{phoneCol}, '') AS Phone,
                           p.Date_Versement, COALESCE(p.Versement, 0) AS Versement,
                           COALESCE(p.Notes, '') AS Notes
                    FROM {payTable} p
                    LEFT JOIN {partyTable} c ON c.{fkCol} = p.{fkCol}
                    WHERE {where}
                    ORDER BY p.Date_Versement DESC, p.PaymentID DESC",
                    parms.ToArray());
            }

            var list = new List<PaymentJournalEntry>(dt.Rows.Count);
            foreach (DataRow r in dt.Rows)
            {
                int statut = dt.Columns.Contains("Statut") && r["Statut"] != DBNull.Value ? ToInt(r["Statut"], 1) : 1;
                int? cycleId = dt.Columns.Contains("CYCLE_ID") && r["CYCLE_ID"] != DBNull.Value
                    ? Convert.ToInt32(r["CYCLE_ID"]) : null;
                list.Add(new PaymentJournalEntry
                {
                    PaymentId = ToInt(r["PaymentID"]),
                    PartyId = ToInt(r["PartyId"]),
                    PartyName = r["PartyName"]?.ToString()?.Trim() ?? "",
                    Phone = r["Phone"]?.ToString()?.Trim() ?? "",
                    Date = ParseDt(r["Date_Versement"]),
                    Amount = ToDec(r["Versement"]),
                    Notes = r["Notes"]?.ToString()?.Trim() ?? "",
                    Statut = statut,
                    CycleId = cycleId
                });
            }
            return list;
        }

        public static async Task<List<Nexus.Reports.SupplierSummaryItem>> LoadPartySummaryItemsAsync(
            bool isSupplier,
            string search = "",
            int? partyId = null,
            string statusFilter = "All")
        {
            var rows = await LoadPartyPaymentStatusesAsync(isSupplier, search, partyId);
            return rows
                .Where(r => statusFilter switch
                {
                    "HasDebt" => r.State == PartyAccountState.Unpaid || r.State == PartyAccountState.Partial,
                    "Unpaid" => r.State == PartyAccountState.Unpaid,
                    "Partial" => r.State == PartyAccountState.Partial,
                    "Settled" => r.State == PartyAccountState.Settled,
                    "Advance" => r.State == PartyAccountState.Advance,
                    _ => true
                })
                .Select(r => new Nexus.Reports.SupplierSummaryItem
                {
                    ID = r.ID,
                    Name = r.Name,
                    Phone = r.Phone,
                    Credit = r.Credit,
                    Versement = r.Versement,
                    Remise = r.Remise,
                    AccountState = r.State,
                    StatusLabel = r.StatusLabel,
                    LastPaymentDisplay = r.LastPaymentDisplay,
                    LastActivityDisplay = r.LastActivityDisplay
                })
                .ToList();
        }

        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static int ToInt(object? v, int fallback = 0) => v is null || v == DBNull.Value ? fallback : Convert.ToInt32(v);
        private static DateTime ParseDt(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.MinValue;
            if (v is DateTime dt) return dt;
            string s = v.ToString()?.Trim() ?? "";
            int si = s.LastIndexOf(' ');
            if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.MinValue;
        }
    }
}
