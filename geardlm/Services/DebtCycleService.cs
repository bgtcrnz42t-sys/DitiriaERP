using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Reports;

namespace Nexus.Services
{
    /// <summary>
    /// Payment ledger row model carrying active/settled cycle metadata.
    /// </summary>
    public sealed class PaymentCycleEntry
    {
        public int Id { get; set; }
        public DateTime RawDate { get; set; }
        public decimal Amount { get; set; }
        public string Notes { get; set; } = "";
        public int Statut { get; set; } = 1;
        public int? CycleId { get; set; }
        public bool IsSettled => Statut == 0;
    }

    /// <summary>
    /// Manages Firebird 5.0 auto-settling debt cycles (<c>Statut = 0</c> on invoices &amp; payments
    /// without deleting payment history) and shared statement/ledger queries across Desktop.
    /// </summary>
    public static class DebtCycleService
    {
        private static readonly object _syncLock = new();
        private static string _ensuredConnStr = "";

        /// <summary>
        /// Ensures debt-cycle columns, composite indexes, and commit/reopen triggers exist.
        /// Creates an automatic pre-migration backup when upgrading a local database file.
        /// Idempotent and fast (&lt;2 ms after first migration).
        /// </summary>
        public static void EnsureSchemaAndTriggers(string connectionString, bool createBackupIfLocal = true)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return;

            lock (_syncLock)
            {
                if (string.Equals(_ensuredConnStr, connectionString, StringComparison.Ordinal))
                    return;

                try
                {
                    // Quick check first; avoid creating backup when already migrated.
                    using (var probeConn = new FbConnection(connectionString))
                    {
                        probeConn.Open();
                        if (IsFullyMigrated(probeConn))
                        {
                            _ensuredConnStr = connectionString;
                            return;
                        }
                    }

                    if (createBackupIfLocal)
                        TryBackupLocalDatabase(connectionString);

                    using (var conn = new FbConnection(connectionString))
                    {
                        conn.Open();
                        ApplySchemaAndTriggers(conn);
                    }

                    _ensuredConnStr = connectionString;
                }
                catch (Exception ex)
                {
                    AppLogger.Error("DebtCycleService", $"Debt cycle schema migration warning: {ex.Message}", ex);
                }
            }
        }

        /// <summary>
        /// Applies the debt-cycle schema, POS Solde/discount columns, composite indexes,
        /// triggers, and initial settled-cycle archival on an open Firebird connection.
        /// </summary>
        public static void ApplySchemaAndTriggers(FbConnection conn)
        {
            if (conn == null) throw new ArgumentNullException(nameof(conn));
            if (conn.State != ConnectionState.Open) conn.Open();

            bool cycleDone = IsCycleMigrated(conn);
            bool soldeDone = IsPosSoldeMigrated(conn);
            if (cycleDone && soldeDone) return;

            if (!cycleDone)
            {
                // 1. Sequence & debt-cycle columns (idempotent)
                ExecIgnore(conn, "CREATE SEQUENCE SEQ_DEBT_CYCLE_ID");
                ExecIgnore(conn, "ALTER TABLE CUSTOMERPAYMENTS ADD STATUT SMALLINT DEFAULT 1");
                ExecIgnore(conn, "ALTER TABLE CUSTOMERPAYMENTS ADD CYCLE_ID INTEGER");
                ExecIgnore(conn, "ALTER TABLE FOURNISSEURPAYMENTS ADD STATUT SMALLINT DEFAULT 1");
                ExecIgnore(conn, "ALTER TABLE FOURNISSEURPAYMENTS ADD CYCLE_ID INTEGER");
                ExecIgnore(conn, "ALTER TABLE VENTEDETAILS ADD CYCLE_ID INTEGER");
                ExecIgnore(conn, "ALTER TABLE ACHATDETAILS ADD CYCLE_ID INTEGER");

                ExecNonQuery(conn, "UPDATE CUSTOMERPAYMENTS SET STATUT = 1 WHERE STATUT IS NULL");
                ExecNonQuery(conn, "UPDATE FOURNISSEURPAYMENTS SET STATUT = 1 WHERE STATUT IS NULL");

                // 2. Composite performance indexes so sum triggers & FIFO inspect active rows only
                ExecIgnore(conn, "CREATE INDEX IX_VD_CLIENT_STATUT ON VENTEDETAILS (ID_CLIENT, STATUT_DETTE)");
                ExecIgnore(conn, "CREATE INDEX IX_VD_CYCLE ON VENTEDETAILS (CYCLE_ID)");
                ExecIgnore(conn, "CREATE INDEX IX_CP_CLIENT_STATUT ON CUSTOMERPAYMENTS (ID_CLIENT, STATUT)");
                ExecIgnore(conn, "CREATE INDEX IX_CP_CYCLE ON CUSTOMERPAYMENTS (CYCLE_ID)");
                ExecIgnore(conn, "CREATE INDEX IX_AD_SUPP_STATUT ON ACHATDETAILS (ID_FOURNISSEURS, STATUT_DETTE)");
                ExecIgnore(conn, "CREATE INDEX IX_AD_CYCLE ON ACHATDETAILS (CYCLE_ID)");
                ExecIgnore(conn, "CREATE INDEX IX_FP_SUPP_STATUT ON FOURNISSEURPAYMENTS (ID_FOURNISSEURS, STATUT)");
                ExecIgnore(conn, "CREATE INDEX IX_FP_CYCLE ON FOURNISSEURPAYMENTS (CYCLE_ID)");

                // 3. Reopen-before-update & sync triggers for Customers and Suppliers
                foreach (string ddl in BuildAllTriggerStatements())
                    ExecNonQuery(conn, ddl);

                // 4. One-time archival of pre-existing already-settled cycles (Credit > 0 AND Credit == Versement)
                ArchiveExistingSettledParties(conn);
            }

            if (!soldeDone)
            {
                ExecIgnore(conn, "ALTER TABLE STOCK ADD SOLDE_PCT DECIMAL(5, 2) DEFAULT 0");
                ExecIgnore(conn, "ALTER TABLE STOCK ADD SOLDE_END DATE");
                ExecIgnore(conn, "UPDATE STOCK SET SOLDE_PCT = 0 WHERE SOLDE_PCT IS NULL");
                ExecIgnore(conn, "CREATE INDEX IX_STOCK_SOLDE ON STOCK (SOLDE_PCT)");

                ExecIgnore(conn, "ALTER TABLE VENTESG ADD PRIX_CATALOGUE DECIMAL(18, 2)");
                ExecIgnore(conn, "ALTER TABLE VENTESG ADD REMISE_PCT DECIMAL(5, 2) DEFAULT 0");
                ExecIgnore(conn, "UPDATE VENTESG SET REMISE_PCT = 0 WHERE REMISE_PCT IS NULL");
            }
        }

        private static bool IsFullyMigrated(FbConnection conn)
            => IsCycleMigrated(conn) && IsPosSoldeMigrated(conn);

        private static bool IsCycleMigrated(FbConnection conn)
        {
            return HasColumn(conn, "CUSTOMERPAYMENTS", "STATUT")
                && HasColumn(conn, "CUSTOMERPAYMENTS", "CYCLE_ID")
                && HasColumn(conn, "FOURNISSEURPAYMENTS", "STATUT")
                && HasColumn(conn, "FOURNISSEURPAYMENTS", "CYCLE_ID")
                && HasColumn(conn, "VENTEDETAILS", "CYCLE_ID")
                && HasColumn(conn, "ACHATDETAILS", "CYCLE_ID")
                && HasTrigger(conn, "TR_TX_AUTO_CYCLE_SETTLE")
                && HasTrigger(conn, "TR_CP_REOPEN_CYCLE_BU")
                && HasTrigger(conn, "TR_FP_REOPEN_CYCLE_BU")
                && HasTrigger(conn, "TR_VD_REOPEN_CYCLE_BU")
                && HasTrigger(conn, "TR_AD_REOPEN_CYCLE_BU")
                && HasIndex(conn, "IX_VD_CLIENT_STATUT");
        }

        private static bool IsPosSoldeMigrated(FbConnection conn)
        {
            return HasColumn(conn, "STOCK", "SOLDE_PCT")
                && HasColumn(conn, "STOCK", "SOLDE_END")
                && HasColumn(conn, "VENTESG", "PRIX_CATALOGUE")
                && HasColumn(conn, "VENTESG", "REMISE_PCT");
        }

        private static void ArchiveExistingSettledParties(FbConnection conn)
        {
            using var tx = conn.BeginTransaction();
            try
            {
                ExecNonQuery(conn, tx, "EXECUTE BLOCK AS DECLARE VARIABLE v_d INTEGER; BEGIN v_d = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '1'); END");

                ArchiveSettledEntityKind(conn, tx, isSupplier: false);
                ArchiveSettledEntityKind(conn, tx, isSupplier: true);

                ExecNonQuery(conn, tx, "EXECUTE BLOCK AS DECLARE VARIABLE v_d INTEGER; BEGIN v_d = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '0'); END");
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        private static void ArchiveSettledEntityKind(FbConnection conn, FbTransaction tx, bool isSupplier)
        {
            string partyTable = isSupplier ? "Fournisseurs" : "Clients";
            string idCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";
            string detailTable = isSupplier ? "AchatDetails" : "VenteDetails";
            string payTable = isSupplier ? "FournisseurPayments" : "CustomerPayments";

            var ids = new List<int>();
            using (var cmd = new FbCommand(
                $"SELECT {idCol} FROM {partyTable} WHERE COALESCE(Credit, 0) > 0 AND ABS(COALESCE(Credit, 0) - COALESCE(Versement, 0)) <= 0.005",
                conn, tx))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                    ids.Add(r.GetInt32(0));
            }

            foreach (int pid in ids)
            {
                int cycleId = NextCycleId(conn, tx);
                using (var cmdD = new FbCommand(
                    $"UPDATE {detailTable} SET Statut_Dette = 0, CYCLE_ID = @cid WHERE {idCol} = @pid AND COALESCE(Statut_Dette, 1) = 1",
                    conn, tx))
                {
                    cmdD.Parameters.AddWithValue("@cid", cycleId);
                    cmdD.Parameters.AddWithValue("@pid", pid);
                    cmdD.ExecuteNonQuery();
                }

                using (var cmdP = new FbCommand(
                    $"UPDATE {payTable} SET Statut = 0, CYCLE_ID = @cid WHERE {idCol} = @pid AND COALESCE(Statut, 1) = 1",
                    conn, tx))
                {
                    cmdP.Parameters.AddWithValue("@cid", cycleId);
                    cmdP.Parameters.AddWithValue("@pid", pid);
                    cmdP.ExecuteNonQuery();
                }
            }
        }

        private static int NextCycleId(FbConnection conn, FbTransaction tx)
        {
            using var cmd = new FbCommand("SELECT NEXT VALUE FOR SEQ_DEBT_CYCLE_ID FROM RDB$DATABASE", conn, tx);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static IEnumerable<string> BuildAllTriggerStatements()
        {
            // CustomerPayments & VenteDetails triggers
            yield return BuildReopenBeforeUpdateTrigger("TR_CP_REOPEN_CYCLE_BU", "CUSTOMERPAYMENTS", "STATUT", "REOPEN_CUST_CYCLES", "VENTEDETAILS", "CUSTOMERPAYMENTS", "ID_CLIENT", "NEW.VERSEMENT IS DISTINCT FROM OLD.VERSEMENT OR NEW.ID_CLIENT IS DISTINCT FROM OLD.ID_CLIENT OR COALESCE(NEW.STATUT, 1) = 1");
            yield return BuildReopenBeforeUpdateTrigger("TR_VD_REOPEN_CYCLE_BU", "VENTEDETAILS", "STATUT_DETTE", "REOPEN_CUST_CYCLES", "VENTEDETAILS", "CUSTOMERPAYMENTS", "ID_CLIENT", "NEW.MONTANT IS DISTINCT FROM OLD.MONTANT OR NEW.ID_CLIENT IS DISTINCT FROM OLD.ID_CLIENT OR COALESCE(NEW.STATUT_DETTE, 1) = 1");
            yield return BuildReopenBeforeUpdateTrigger("TR_FP_REOPEN_CYCLE_BU", "FOURNISSEURPAYMENTS", "STATUT", "REOPEN_SUPP_CYCLES", "ACHATDETAILS", "FOURNISSEURPAYMENTS", "ID_FOURNISSEURS", "NEW.VERSEMENT IS DISTINCT FROM OLD.VERSEMENT OR NEW.ID_FOURNISSEURS IS DISTINCT FROM OLD.ID_FOURNISSEURS OR COALESCE(NEW.STATUT, 1) = 1");
            yield return BuildReopenBeforeUpdateTrigger("TR_AD_REOPEN_CYCLE_BU", "ACHATDETAILS", "STATUT_DETTE", "REOPEN_SUPP_CYCLES", "ACHATDETAILS", "FOURNISSEURPAYMENTS", "ID_FOURNISSEURS", "NEW.MONTANT IS DISTINCT FROM OLD.MONTANT OR NEW.ID_FOURNISSEURS IS DISTINCT FROM OLD.ID_FOURNISSEURS OR COALESCE(NEW.STATUT_DETTE, 1) = 1");

            // Payment sum + tracking triggers (Ins/Upd/Del)
            yield return BuildPaymentInsertTrigger("TR_UPDATECLIENTTOTALPAYMENT_INS", "CUSTOMERPAYMENTS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID");
            yield return BuildPaymentUpdateTrigger("TR_UPDATECLIENTTOTALPAYMENT_UPD", "CUSTOMERPAYMENTS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID");
            yield return BuildPaymentDeleteTrigger("TR_UPDATECLIENTTOTALPAYMENT_DEL", "CUSTOMERPAYMENTS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID", "REOPEN_CUST_CYCLES", "VENTEDETAILS");

            yield return BuildPaymentInsertTrigger("TR_UPDATESUPPLIERTOTALPAYMENT_INS", "FOURNISSEURPAYMENTS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID");
            yield return BuildPaymentUpdateTrigger("TR_UPDATESUPPLIERTOTALPAYMENT_UPD", "FOURNISSEURPAYMENTS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID");
            yield return BuildPaymentDeleteTrigger("TR_UPDATESUPPLIERTOTALPAYMENT_DEL", "FOURNISSEURPAYMENTS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID", "REOPEN_SUPP_CYCLES", "ACHATDETAILS");

            // Invoice Detail sum + tracking triggers (Ins/Upd/Del) - preserved POSITION 10
            yield return BuildDetailInsertTrigger("TR_SYNCCLIENTDEBT_FROM_DETAILS_INS", "VENTEDETAILS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID");
            yield return BuildDetailUpdateTrigger("TR_SYNCCLIENTDEBT_FROM_DETAILS_UPD", "VENTEDETAILS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID");
            yield return BuildDetailDeleteTrigger("TR_SYNCCLIENTDEBT_FROM_DETAILS_DEL", "VENTEDETAILS", "CLIENTS", "ID_CLIENT", "SINGLE_CLIENT_ID", "REOPEN_CUST_CYCLES", "CUSTOMERPAYMENTS");

            yield return BuildDetailInsertTrigger("TR_SYNCPROVIDERDEBT_FROM_ACHATDETAILS_INS", "ACHATDETAILS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID");
            yield return BuildDetailUpdateTrigger("TR_SYNCPROVIDERDEBT_FROM_ACHATDETAILS_UPD", "ACHATDETAILS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID");
            yield return BuildDetailDeleteTrigger("TR_SYNCPROVIDERDEBT_FROM_ACHATDETAILS_DEL", "ACHATDETAILS", "FOURNISSEURS", "ID_FOURNISSEURS", "SINGLE_SUPP_ID", "REOPEN_SUPP_CYCLES", "FOURNISSEURPAYMENTS");

            // Transaction commit trigger for zero mid-invoice errors + O(1) settlement
            yield return BuildCommitTrigger();
        }

        private static string BuildReopenBeforeUpdateTrigger(
            string name,
            string table,
            string statusCol,
            string reopenKey,
            string detailTable,
            string payTable,
            string fkCol,
            string changeCond)
        {
            return $@"
CREATE OR ALTER TRIGGER {name} FOR {table}
ACTIVE BEFORE UPDATE POSITION 5
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_tag VARCHAR(25);
DECLARE VARIABLE v_list VARCHAR(255);
BEGIN
    IF (COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT'), '0') = '1') THEN
        EXIT;

    IF (OLD.CYCLE_ID IS NOT NULL AND ({changeCond})) THEN
    BEGIN
        v_tag = ',' || CAST(OLD.CYCLE_ID AS VARCHAR(20)) || ',';
        v_list = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', '{reopenKey}'), '');
        IF (POSITION(:v_tag, :v_list) = 0) THEN
        BEGIN
            IF (CHAR_LENGTH(:v_list) + CHAR_LENGTH(:v_tag) <= 240) THEN
            BEGIN
                IF (:v_list = '') THEN v_list = :v_tag;
                ELSE v_list = :v_list || SUBSTRING(:v_tag FROM 2);
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', '{reopenKey}', :v_list);
            END
            ELSE
            BEGIN
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '1');
                UPDATE {detailTable} SET Statut_Dette = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                UPDATE {payTable} SET Statut = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '0');
            END
        END
        NEW.{statusCol} = 1;
        NEW.CYCLE_ID = NULL;
    END
END";
        }

        private static string ContextTrackBlock(string contextKey, string fkExpr) => $@"
        IF (COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT'), '0') <> '1') THEN
        BEGIN
            v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'TOUCHED_DEBT', '1');
            v_prev = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', '{contextKey}'), '');
            v_curr = CAST({fkExpr} AS VARCHAR(20));
            IF (:v_prev = '') THEN
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', '{contextKey}', :v_curr);
            ELSE IF (:v_prev <> :v_curr AND :v_prev <> '*') THEN
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', '{contextKey}', '*');
        END";

        private static string BuildPaymentInsertTrigger(string name, string payTable, string partyTable, string fkCol, string ctxKey) => $@"
CREATE OR ALTER TRIGGER {name} FOR {payTable}
ACTIVE AFTER INSERT POSITION 0
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
BEGIN
    IF (NEW.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Versement = COALESCE(
            (SELECT SUM(COALESCE(x.Versement, 0))
             FROM {payTable} x
             WHERE x.{fkCol} = NEW.{fkCol}
               AND COALESCE(x.Statut, 1) = 1), 0)
        WHERE p.{fkCol} = NEW.{fkCol};
        {ContextTrackBlock(ctxKey, $"NEW.{fkCol}")}
    END
END";

        private static string BuildPaymentUpdateTrigger(string name, string payTable, string partyTable, string fkCol, string ctxKey) => $@"
CREATE OR ALTER TRIGGER {name} FOR {payTable}
ACTIVE AFTER UPDATE POSITION 0
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
BEGIN
    IF (NEW.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Versement = COALESCE(
            (SELECT SUM(COALESCE(x.Versement, 0))
             FROM {payTable} x
             WHERE x.{fkCol} = NEW.{fkCol}
               AND COALESCE(x.Statut, 1) = 1), 0)
        WHERE p.{fkCol} = NEW.{fkCol};
        {ContextTrackBlock(ctxKey, $"NEW.{fkCol}")}
    END

    IF (OLD.{fkCol} IS NOT NULL AND (NEW.{fkCol} IS NULL OR OLD.{fkCol} <> NEW.{fkCol})) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Versement = COALESCE(
            (SELECT SUM(COALESCE(x.Versement, 0))
             FROM {payTable} x
             WHERE x.{fkCol} = OLD.{fkCol}
               AND COALESCE(x.Statut, 1) = 1), 0)
        WHERE p.{fkCol} = OLD.{fkCol};
        {ContextTrackBlock(ctxKey, $"OLD.{fkCol}")}
    END
END";

        private static string BuildPaymentDeleteTrigger(
            string name, string payTable, string partyTable, string fkCol, string ctxKey, string reopenKey, string detailTable) => $@"
CREATE OR ALTER TRIGGER {name} FOR {payTable}
ACTIVE AFTER DELETE POSITION 0
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
DECLARE VARIABLE v_tag VARCHAR(25);
DECLARE VARIABLE v_list VARCHAR(255);
BEGIN
    IF (OLD.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Versement = COALESCE(
            (SELECT SUM(COALESCE(x.Versement, 0))
             FROM {payTable} x
             WHERE x.{fkCol} = OLD.{fkCol}
               AND COALESCE(x.Statut, 1) = 1), 0)
        WHERE p.{fkCol} = OLD.{fkCol};
        {ContextTrackBlock(ctxKey, $"OLD.{fkCol}")}
    END

    IF (OLD.CYCLE_ID IS NOT NULL AND COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT'), '0') <> '1') THEN
    BEGIN
        v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'TOUCHED_DEBT', '1');
        v_tag = ',' || CAST(OLD.CYCLE_ID AS VARCHAR(20)) || ',';
        v_list = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', '{reopenKey}'), '');
        IF (POSITION(:v_tag, :v_list) = 0) THEN
        BEGIN
            IF (CHAR_LENGTH(:v_list) + CHAR_LENGTH(:v_tag) <= 240) THEN
            BEGIN
                IF (:v_list = '') THEN v_list = :v_tag;
                ELSE v_list = :v_list || SUBSTRING(:v_tag FROM 2);
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', '{reopenKey}', :v_list);
            END
            ELSE
            BEGIN
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '1');
                UPDATE {detailTable} SET Statut_Dette = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                UPDATE {payTable} SET Statut = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '0');
            END
        END
    END
END";

        private static string BuildDetailInsertTrigger(string name, string detailTable, string partyTable, string fkCol, string ctxKey) => $@"
CREATE OR ALTER TRIGGER {name} FOR {detailTable}
ACTIVE AFTER INSERT POSITION 10
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
BEGIN
    IF (NEW.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Credit = COALESCE(
            (SELECT SUM(COALESCE(d.Montant, 0))
             FROM {detailTable} d
             WHERE d.{fkCol} = NEW.{fkCol}
               AND COALESCE(d.Statut_Dette, 1) = 1), 0)
        WHERE p.{fkCol} = NEW.{fkCol};
        {ContextTrackBlock(ctxKey, $"NEW.{fkCol}")}
    END
END";

        private static string BuildDetailUpdateTrigger(string name, string detailTable, string partyTable, string fkCol, string ctxKey) => $@"
CREATE OR ALTER TRIGGER {name} FOR {detailTable}
ACTIVE AFTER UPDATE POSITION 10
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
BEGIN
    IF (NEW.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Credit = COALESCE(
            (SELECT SUM(COALESCE(d.Montant, 0))
             FROM {detailTable} d
             WHERE d.{fkCol} = NEW.{fkCol}
               AND COALESCE(d.Statut_Dette, 1) = 1), 0)
        WHERE p.{fkCol} = NEW.{fkCol};
        {ContextTrackBlock(ctxKey, $"NEW.{fkCol}")}
    END

    IF (OLD.{fkCol} IS NOT NULL AND (NEW.{fkCol} IS NULL OR OLD.{fkCol} <> NEW.{fkCol})) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Credit = COALESCE(
            (SELECT SUM(COALESCE(d.Montant, 0))
             FROM {detailTable} d
             WHERE d.{fkCol} = OLD.{fkCol}
               AND COALESCE(d.Statut_Dette, 1) = 1), 0)
        WHERE p.{fkCol} = OLD.{fkCol};
        {ContextTrackBlock(ctxKey, $"OLD.{fkCol}")}
    END
END";

        private static string BuildDetailDeleteTrigger(
            string name, string detailTable, string partyTable, string fkCol, string ctxKey, string reopenKey, string payTable) => $@"
CREATE OR ALTER TRIGGER {name} FOR {detailTable}
ACTIVE AFTER DELETE POSITION 10
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_prev VARCHAR(255);
DECLARE VARIABLE v_curr VARCHAR(20);
DECLARE VARIABLE v_tag VARCHAR(25);
DECLARE VARIABLE v_list VARCHAR(255);
BEGIN
    IF (OLD.{fkCol} IS NOT NULL) THEN
    BEGIN
        UPDATE {partyTable} p
        SET p.Credit = COALESCE(
            (SELECT SUM(COALESCE(d.Montant, 0))
             FROM {detailTable} d
             WHERE d.{fkCol} = OLD.{fkCol}
               AND COALESCE(d.Statut_Dette, 1) = 1), 0)
        WHERE p.{fkCol} = OLD.{fkCol};
        {ContextTrackBlock(ctxKey, $"OLD.{fkCol}")}
    END

    IF (OLD.CYCLE_ID IS NOT NULL AND COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT'), '0') <> '1') THEN
    BEGIN
        v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'TOUCHED_DEBT', '1');
        v_tag = ',' || CAST(OLD.CYCLE_ID AS VARCHAR(20)) || ',';
        v_list = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', '{reopenKey}'), '');
        IF (POSITION(:v_tag, :v_list) = 0) THEN
        BEGIN
            IF (CHAR_LENGTH(:v_list) + CHAR_LENGTH(:v_tag) <= 240) THEN
            BEGIN
                IF (:v_list = '') THEN v_list = :v_tag;
                ELSE v_list = :v_list || SUBSTRING(:v_tag FROM 2);
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', '{reopenKey}', :v_list);
            END
            ELSE
            BEGIN
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '1');
                UPDATE {detailTable} SET Statut_Dette = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                UPDATE {payTable} SET Statut = 1, CYCLE_ID = NULL WHERE CYCLE_ID = OLD.CYCLE_ID;
                v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '0');
            END
        END
    END
END";

        private static string BuildCommitTrigger() => @"
CREATE OR ALTER TRIGGER TR_TX_AUTO_CYCLE_SETTLE
ACTIVE ON TRANSACTION COMMIT POSITION 100
SQL SECURITY INVOKER
AS
DECLARE VARIABLE v_dummy INTEGER;
DECLARE VARIABLE v_reopen_cust VARCHAR(255);
DECLARE VARIABLE v_reopen_supp VARCHAR(255);
DECLARE VARIABLE v_single_client VARCHAR(255);
DECLARE VARIABLE v_single_supp VARCHAR(255);
DECLARE VARIABLE v_cid INTEGER;
DECLARE VARIABLE v_sid INTEGER;
DECLARE VARIABLE v_cycle INTEGER;
BEGIN
    IF (COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'TOUCHED_DEBT'), '0') <> '1') THEN
        EXIT;

    v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '1');

    v_reopen_cust = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'REOPEN_CUST_CYCLES'), '');
    IF (:v_reopen_cust <> '') THEN
    BEGIN
        UPDATE VenteDetails
        SET Statut_Dette = 1, CYCLE_ID = NULL
        WHERE CYCLE_ID IS NOT NULL
          AND POSITION(',' || CAST(CYCLE_ID AS VARCHAR(20)) || ',', :v_reopen_cust) > 0;

        UPDATE CustomerPayments
        SET Statut = 1, CYCLE_ID = NULL
        WHERE CYCLE_ID IS NOT NULL
          AND POSITION(',' || CAST(CYCLE_ID AS VARCHAR(20)) || ',', :v_reopen_cust) > 0;
    END

    v_reopen_supp = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'REOPEN_SUPP_CYCLES'), '');
    IF (:v_reopen_supp <> '') THEN
    BEGIN
        UPDATE AchatDetails
        SET Statut_Dette = 1, CYCLE_ID = NULL
        WHERE CYCLE_ID IS NOT NULL
          AND POSITION(',' || CAST(CYCLE_ID AS VARCHAR(20)) || ',', :v_reopen_supp) > 0;

        UPDATE FournisseurPayments
        SET Statut = 1, CYCLE_ID = NULL
        WHERE CYCLE_ID IS NOT NULL
          AND POSITION(',' || CAST(CYCLE_ID AS VARCHAR(20)) || ',', :v_reopen_supp) > 0;
    END

    v_single_client = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'SINGLE_CLIENT_ID'), '');
    IF (:v_single_client = '*') THEN
    BEGIN
        FOR SELECT ID_Client FROM Clients
            WHERE COALESCE(Credit, 0) > 0
              AND ABS(COALESCE(Credit, 0) - COALESCE(Versement, 0)) <= 0.005
            INTO :v_cid
        DO
        BEGIN
            v_cycle = NEXT VALUE FOR SEQ_DEBT_CYCLE_ID;
            UPDATE VenteDetails
            SET Statut_Dette = 0, CYCLE_ID = :v_cycle
            WHERE ID_Client = :v_cid AND COALESCE(Statut_Dette, 1) = 1;

            UPDATE CustomerPayments
            SET Statut = 0, CYCLE_ID = :v_cycle
            WHERE ID_Client = :v_cid AND COALESCE(Statut, 1) = 1;
        END
    END
    ELSE IF (:v_single_client <> '') THEN
    BEGIN
        v_cid = CAST(:v_single_client AS INTEGER);
        IF (EXISTS(SELECT 1 FROM Clients
                   WHERE ID_Client = :v_cid
                     AND COALESCE(Credit, 0) > 0
                     AND ABS(COALESCE(Credit, 0) - COALESCE(Versement, 0)) <= 0.005)) THEN
        BEGIN
            v_cycle = NEXT VALUE FOR SEQ_DEBT_CYCLE_ID;
            UPDATE VenteDetails
            SET Statut_Dette = 0, CYCLE_ID = :v_cycle
            WHERE ID_Client = :v_cid AND COALESCE(Statut_Dette, 1) = 1;

            UPDATE CustomerPayments
            SET Statut = 0, CYCLE_ID = :v_cycle
            WHERE ID_Client = :v_cid AND COALESCE(Statut, 1) = 1;
        END
    END

    v_single_supp = COALESCE(RDB$GET_CONTEXT('USER_TRANSACTION', 'SINGLE_SUPP_ID'), '');
    IF (:v_single_supp = '*') THEN
    BEGIN
        FOR SELECT ID_Fournisseurs FROM Fournisseurs
            WHERE COALESCE(Credit, 0) > 0
              AND ABS(COALESCE(Credit, 0) - COALESCE(Versement, 0)) <= 0.005
            INTO :v_sid
        DO
        BEGIN
            v_cycle = NEXT VALUE FOR SEQ_DEBT_CYCLE_ID;
            UPDATE AchatDetails
            SET Statut_Dette = 0, CYCLE_ID = :v_cycle
            WHERE ID_Fournisseurs = :v_sid AND COALESCE(Statut_Dette, 1) = 1;

            UPDATE FournisseurPayments
            SET Statut = 0, CYCLE_ID = :v_cycle
            WHERE ID_Fournisseurs = :v_sid AND COALESCE(Statut, 1) = 1;
        END
    END
    ELSE IF (:v_single_supp <> '') THEN
    BEGIN
        v_sid = CAST(:v_single_supp AS INTEGER);
        IF (EXISTS(SELECT 1 FROM Fournisseurs
                   WHERE ID_Fournisseurs = :v_sid
                     AND COALESCE(Credit, 0) > 0
                     AND ABS(COALESCE(Credit, 0) - COALESCE(Versement, 0)) <= 0.005)) THEN
        BEGIN
            v_cycle = NEXT VALUE FOR SEQ_DEBT_CYCLE_ID;
            UPDATE AchatDetails
            SET Statut_Dette = 0, CYCLE_ID = :v_cycle
            WHERE ID_Fournisseurs = :v_sid AND COALESCE(Statut_Dette, 1) = 1;

            UPDATE FournisseurPayments
            SET Statut = 0, CYCLE_ID = :v_cycle
            WHERE ID_Fournisseurs = :v_sid AND COALESCE(Statut, 1) = 1;
        END
    END

    v_dummy = RDB$SET_CONTEXT('USER_TRANSACTION', 'IN_CYCLE_COMMIT', '0');
END";

        /// <summary>
        /// Loads full payment history (both active and archived/settled cycles) for UI inspection.
        /// </summary>
        public static async Task<List<PaymentCycleEntry>> LoadPaymentsAsync(bool isSupplier, int partyId)
        {
            string table = isSupplier ? "FournisseurPayments" : "CustomerPayments";
            string fkCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";

            DataTable dt;
            try
            {
                dt = await DatabaseService.QueryAsync(
                    $"SELECT PaymentID, Versement, COALESCE(Notes, '') AS Notes, Date_Versement, COALESCE(Statut, 1) AS Statut, CYCLE_ID FROM {table} WHERE {fkCol} = @id ORDER BY Date_Versement DESC, PaymentID DESC",
                    new[] { new FbParameter("@id", partyId) });
            }
            catch
            {
                dt = await DatabaseService.QueryAsync(
                    $"SELECT PaymentID, Versement, COALESCE(Notes, '') AS Notes, Date_Versement FROM {table} WHERE {fkCol} = @id ORDER BY Date_Versement DESC, PaymentID DESC",
                    new[] { new FbParameter("@id", partyId) });
            }

            var list = new List<PaymentCycleEntry>(dt.Rows.Count);
            foreach (DataRow r in dt.Rows)
            {
                int? cycleId = dt.Columns.Contains("CYCLE_ID") && r["CYCLE_ID"] != DBNull.Value
                    ? Convert.ToInt32(r["CYCLE_ID"])
                    : null;
                int statut = dt.Columns.Contains("Statut") && r["Statut"] != DBNull.Value
                    ? Convert.ToInt32(r["Statut"])
                    : 1;

                list.Add(new PaymentCycleEntry
                {
                    Id = Convert.ToInt32(r["PaymentID"]),
                    Amount = r["Versement"] == DBNull.Value ? 0m : Convert.ToDecimal(r["Versement"]),
                    Notes = r["Notes"]?.ToString()?.Trim() ?? "",
                    RawDate = ParseFirebirdDate(r["Date_Versement"]),
                    Statut = statut,
                    CycleId = cycleId
                });
            }

            return list;
        }

        /// <summary>
        /// Loads payments and matching cycle Credit for Statement PDFs/reports so active cycles
        /// show active totals and recently settled accounts fall back cleanly to their last closed cycle.
        /// </summary>
        public static async Task<(List<SupplierSummaryItem> Items, string PartyName, decimal CycleCredit)> LoadStatementAsync(bool isSupplier, int partyId)
        {
            string partyTable = isSupplier ? "Fournisseurs" : "Clients";
            string idCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";
            string nameCol = isSupplier ? "Nom" : "Nom_Client";
            string detailTable = isSupplier ? "AchatDetails" : "VenteDetails";
            string payTable = isSupplier ? "FournisseurPayments" : "CustomerPayments";

            DataTable dtParty = await DatabaseService.QueryAsync(
                $"SELECT {nameCol} AS PartyName, COALESCE(Credit, 0) AS Credit FROM {partyTable} WHERE {idCol} = @id",
                new[] { new FbParameter("@id", partyId) });

            if (dtParty.Rows.Count == 0)
                return (new List<SupplierSummaryItem>(), "", 0m);

            string partyName = dtParty.Rows[0]["PartyName"]?.ToString()?.Trim() ?? "";
            decimal activeCredit = dtParty.Rows[0]["Credit"] == DBNull.Value ? 0m : Convert.ToDecimal(dtParty.Rows[0]["Credit"]);

            bool hasStatutCol = true;
            DataTable dtPayments;
            try
            {
                dtPayments = await DatabaseService.QueryAsync($@"
                    SELECT p.Date_Versement, COALESCE(p.Notes, '') AS Notes, p.Versement
                    FROM {payTable} p
                    WHERE p.{idCol} = @id AND COALESCE(p.Statut, 1) = 1
                    ORDER BY p.Date_Versement DESC, p.PaymentID DESC",
                    new[] { new FbParameter("@id", partyId) });
            }
            catch
            {
                hasStatutCol = false;
                dtPayments = await DatabaseService.QueryAsync($@"
                    SELECT p.Date_Versement, COALESCE(p.Notes, '') AS Notes, p.Versement
                    FROM {payTable} p
                    WHERE p.{idCol} = @id
                    ORDER BY p.Date_Versement DESC, p.PaymentID DESC",
                    new[] { new FbParameter("@id", partyId) });
            }

            decimal cycleCredit = activeCredit;

            // If active cycle is completely settled (0 credit & 0 open payments), render the latest archived cycle cleanly
            if (hasStatutCol && dtPayments.Rows.Count == 0 && activeCredit <= 0.005m)
            {
                try
                {
                    int lastCycle = await DatabaseService.ExecuteScalarAsync<int>(
                        $"SELECT COALESCE(MAX(CYCLE_ID), 0) FROM {payTable} WHERE {idCol} = @id AND COALESCE(Statut, 1) = 0",
                        new[] { new FbParameter("@id", partyId) });
                    if (lastCycle > 0)
                    {
                        dtPayments = await DatabaseService.QueryAsync($@"
                            SELECT p.Date_Versement, COALESCE(p.Notes, '') AS Notes, p.Versement
                            FROM {payTable} p
                            WHERE p.{idCol} = @id AND p.CYCLE_ID = @cid
                            ORDER BY p.Date_Versement DESC, p.PaymentID DESC",
                            new[] { new FbParameter("@id", partyId), new FbParameter("@cid", lastCycle) });

                        cycleCredit = await DatabaseService.ExecuteScalarAsync<decimal>(
                            $"SELECT COALESCE(SUM(COALESCE(Montant, 0)), 0) FROM {detailTable} WHERE {idCol} = @id AND CYCLE_ID = @cid",
                            new[] { new FbParameter("@id", partyId), new FbParameter("@cid", lastCycle) });
                    }
                }
                catch { }
            }

            var items = new List<SupplierSummaryItem>(dtPayments.Rows.Count);
            foreach (DataRow r in dtPayments.Rows)
            {
                items.Add(new SupplierSummaryItem
                {
                    Date = ParseFirebirdDate(r["Date_Versement"]),
                    Name = partyName,
                    Notes = r["Notes"]?.ToString()?.Trim() ?? "",
                    GlobalCredit = cycleCredit,
                    Versement = r["Versement"] == DBNull.Value ? 0m : Convert.ToDecimal(r["Versement"])
                });
            }

            return (items, partyName, cycleCredit);
        }

        /// <summary>
        /// Safely archives an already-settled account cycle (Statut = 0, shared CYCLE_ID) inside one atomic transaction
        /// instead of permanently deleting payment history rows.
        /// </summary>
        public static async Task ArchiveSettledCycleAsync(bool isSupplier, int partyId)
        {
            string idCol = isSupplier ? "ID_Fournisseurs" : "ID_Client";
            string detailTable = isSupplier ? "AchatDetails" : "VenteDetails";
            string payTable = isSupplier ? "FournisseurPayments" : "CustomerPayments";

            int cycleId = await DatabaseService.ExecuteScalarAsync<int>("SELECT NEXT VALUE FOR SEQ_DEBT_CYCLE_ID FROM RDB$DATABASE");

            string[] cmds =
            {
                $"UPDATE {detailTable} SET Statut_Dette = 0, CYCLE_ID = @cid WHERE {idCol} = @id AND COALESCE(Statut_Dette, 1) = 1",
                $"UPDATE {payTable} SET Statut = 0, CYCLE_ID = @cid WHERE {idCol} = @id AND COALESCE(Statut, 1) = 1"
            };
            FbParameter[][] pars =
            {
                new[] { new FbParameter("@cid", cycleId), new FbParameter("@id", partyId) },
                new[] { new FbParameter("@cid", cycleId), new FbParameter("@id", partyId) }
            };

            await DatabaseService.ExecuteTransactionAsync(cmds, pars);
        }

        private static DateTime ParseFirebirdDate(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.Now;
            if (v is DateTime dt) return dt;
            string s = v.ToString()?.Trim() ?? "";
            int si = s.LastIndexOf(' ');
            if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.Now;
        }

        private static void TryBackupLocalDatabase(string connectionString)
        {
            try
            {
                var builder = new FbConnectionStringBuilder(connectionString);
                string dbPath = builder.Database ?? "";
                if (!File.Exists(dbPath)) return;

                string dir = Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
                string name = Path.GetFileNameWithoutExtension(dbPath);
                string backupPath = Path.Combine(dir, $"{name}_pre_cycle_{DateTime.Now:yyyyMMdd_HHmmss}.bak.fdb");
                File.Copy(dbPath, backupPath, overwrite: true);
                AppLogger.Info("DebtCycleService", $"Created pre-migration database backup at {backupPath}");

                var oldCycleBackups = new DirectoryInfo(dir)
                    .GetFiles($"{name}_pre_cycle_*.bak.fdb")
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .Skip(1)
                    .ToList();
                foreach (var oldFile in oldCycleBackups)
                {
                    try { oldFile.Delete(); } catch { }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("DebtCycleService", $"Pre-migration local backup skipped: {ex.Message}", ex);
            }
        }

        private static bool HasColumn(FbConnection conn, string tableName, string columnName)
        {
            using var cmd = new FbCommand(
                "SELECT COUNT(*) FROM RDB$RELATION_FIELDS WHERE TRIM(RDB$RELATION_NAME) = @t AND TRIM(RDB$FIELD_NAME) = @c",
                conn);
            cmd.Parameters.AddWithValue("@t", tableName.ToUpperInvariant());
            cmd.Parameters.AddWithValue("@c", columnName.ToUpperInvariant());
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }

        private static bool HasTrigger(FbConnection conn, string triggerName)
        {
            using var cmd = new FbCommand(
                "SELECT COUNT(*) FROM RDB$TRIGGERS WHERE TRIM(RDB$TRIGGER_NAME) = @tr",
                conn);
            cmd.Parameters.AddWithValue("@tr", triggerName.ToUpperInvariant());
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }

        private static bool HasIndex(FbConnection conn, string indexName)
        {
            using var cmd = new FbCommand(
                "SELECT COUNT(*) FROM RDB$INDICES WHERE TRIM(RDB$INDEX_NAME) = @ix",
                conn);
            cmd.Parameters.AddWithValue("@ix", indexName.ToUpperInvariant());
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }

        private static void ExecIgnore(FbConnection conn, string sql)
        {
            try
            {
                ExecNonQuery(conn, sql);
            }
            catch
            {
                // Object already exists — ignore cleanly.
            }
        }

        private static void ExecNonQuery(FbConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static void ExecNonQuery(FbConnection conn, FbTransaction tx, string sql)
        {
            using var cmd = new FbCommand(sql, conn, tx);
            cmd.ExecuteNonQuery();
        }
    }
}
