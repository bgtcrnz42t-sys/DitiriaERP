using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dlm.Helpers;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Models;
using Nexus.Services;
using Xunit;

namespace Nexus.Tests;

public class PosSalesAndTriggerTests
{
    private sealed class TempFirebirdDb : IDisposable
    {
        private readonly string _dbPath;
        private readonly string _connStr;

        private TempFirebirdDb(string dbPath, string connStr)
        {
            _dbPath = dbPath;
            _connStr = connStr;
        }

        public static TempFirebirdDb Create(bool applyCycleMigration = true)
        {
            string? templatePath = ResolveTemplateDbPath();
            if (templatePath == null)
                throw new FileNotFoundException("Could not locate template DitiriaDB.fdb for isolated integration tests.");

            string tempPath = Path.Combine(Path.GetTempPath(), $"nx_pos_test_{Guid.NewGuid():N}.fdb");
            File.Copy(templatePath, tempPath, overwrite: true);

            string fbClient = @"C:\Program Files\Firebird\Firebird_5_0\fbclient.dll";
            string connStr = File.Exists(fbClient)
                ? $"Database={tempPath};User=SYSDBA;Password=;Charset=UTF8;ServerType=1;Pooling=false;ClientLibrary={fbClient};"
                : $"Database={tempPath};DataSource=localhost;User=SYSDBA;Password=;Charset=UTF8;ServerType=0;Pooling=false;";

            var db = new TempFirebirdDb(tempPath, connStr);
            if (applyCycleMigration)
            {
                using var conn = db.OpenConnection();
                DebtCycleService.ApplySchemaAndTriggers(conn);
            }
            return db;
        }

        private static string? ResolveTemplateDbPath()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "FBirdDB", "DitiriaDB.fdb"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "geardlm", "FBirdDB", "DitiriaDB.fdb")),
                @"c:\D\myproject\geardlm\geardlm\FBirdDB\DitiriaDB.fdb"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public FbConnection OpenConnection()
        {
            var conn = new FbConnection(_connStr);
            conn.Open();
            return conn;
        }

        public int SeedArticle(string name, decimal initialStock, decimal buyPrice, decimal wholesalePrice, decimal retailPrice)
        {
            string cb = $"CB-{Guid.NewGuid():N}"[..16];
            string rf = $"REF-{Guid.NewGuid():N}"[..12];

            using var conn = OpenConnection();
            int artId;
            using (var cmd = new FbCommand(
                "INSERT INTO Stock (UserID, Code_Barres, Reference, Designation, Quant, Unit, Prix_Achat, Prix_Gros, Prix_Detail) " +
                "VALUES (1, @cb, @ref, @des, @qty, 'Pcs', @buy, @gros, @det) RETURNING ID_Article", conn))
            {
                cmd.Parameters.Add("@cb", FbDbType.VarChar, 50).Value = cb;
                cmd.Parameters.Add("@ref", FbDbType.VarChar, 50).Value = rf;
                cmd.Parameters.Add("@des", FbDbType.VarChar, 50).Value = name;
                cmd.Parameters.Add("@qty", FbDbType.Decimal).Value = initialStock;
                cmd.Parameters.Add("@buy", FbDbType.Decimal).Value = buyPrice;
                cmd.Parameters.Add("@gros", FbDbType.Decimal).Value = wholesalePrice;
                cmd.Parameters.Add("@det", FbDbType.Decimal).Value = retailPrice;
                artId = Convert.ToInt32(cmd.ExecuteScalar());
            }

            using (var lotCmd = new FbCommand(
                "INSERT INTO Lots (Reference, Code_Barres, ID_Article, UserID, Designation, Prix_Achat, Quant_Initiale, Quant_Restante) " +
                "VALUES (@ref, @cb, @aid, 1, @des, @buy, @qi, @qr)", conn))
            {
                lotCmd.Parameters.Add("@ref", FbDbType.VarChar, 50).Value = rf;
                lotCmd.Parameters.Add("@cb", FbDbType.VarChar, 50).Value = cb;
                lotCmd.Parameters.Add("@aid", FbDbType.Integer).Value = artId;
                lotCmd.Parameters.Add("@des", FbDbType.VarChar, 50).Value = name;
                lotCmd.Parameters.Add("@buy", FbDbType.Decimal).Value = buyPrice;
                lotCmd.Parameters.Add("@qi", FbDbType.Decimal).Value = initialStock;
                lotCmd.Parameters.Add("@qr", FbDbType.Decimal).Value = initialStock;
                lotCmd.ExecuteNonQuery();
            }

            return artId;
        }

        public int SeedClient(string name)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "INSERT INTO Clients (UserID, Nom_Client, Credit, Versement) VALUES (1, @nom, 0, 0) RETURNING ID_Client", conn);
            cmd.Parameters.Add("@nom", FbDbType.VarChar, 50).Value = name;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public int SeedSupplier(string name)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "INSERT INTO Fournisseurs (UserID, Nom, Credit, Versement) VALUES (1, @nom, 0, 0) RETURNING ID_Fournisseurs", conn);
            cmd.Parameters.Add("@nom", FbDbType.VarChar, 50).Value = name;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void ExecuteSale(
            string invoiceNumber,
            int clientId,
            int userId,
            IReadOnlyList<SaleLineInput> lines,
            decimal discount = 0m,
            decimal paidAmount = 0m,
            string? paymentNotes = null)
        {
            bool includeDiscCols = Scalar<int>(
                "SELECT COUNT(*) FROM RDB$RELATION_FIELDS WHERE TRIM(RDB$RELATION_NAME)='VENTESG' AND TRIM(RDB$FIELD_NAME)='REMISE_PCT'") > 0;
            var (commands, paramsArray) = SalesService.BuildSaleTransaction(
                invoiceNumber, clientId, userId, lines, discount, paidAmount, paymentNotes, includeDiscCols);

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            try
            {
                for (int i = 0; i < commands.Length; i++)
                {
                    using var cmd = new FbCommand(commands[i], conn, tx);
                    if (paramsArray[i] != null && paramsArray[i].Length > 0)
                        cmd.Parameters.AddRange(paramsArray[i]);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        public int ExecuteSql(string sql, params FbParameter[] parameters)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(sql, conn);
            foreach (var p in parameters)
                cmd.Parameters.Add(new FbParameter(p.ParameterName, p.FbDbType, p.Size) { Value = p.Value ?? DBNull.Value });
            return cmd.ExecuteNonQuery();
        }

        public System.Threading.Tasks.Task<System.Data.DataTable> QueryAsync(string sql, FbParameter[]? parameters = null)
        {
            var dt = new System.Data.DataTable();
            using var conn = OpenConnection();
            using var cmd = new FbCommand(sql, conn);
            if (parameters != null)
            {
                foreach (var p in parameters)
                    cmd.Parameters.Add(new FbParameter(p.ParameterName, p.FbDbType, p.Size) { Value = p.Value ?? DBNull.Value });
            }
            using var da = new FbDataAdapter(cmd);
            da.Fill(dt);
            return System.Threading.Tasks.Task.FromResult(dt);
        }

        public T Scalar<T>(string sql, params (string Name, object Value)[] parameters)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(sql, conn);
            foreach (var (name, value) in parameters)
                cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            object? res = cmd.ExecuteScalar();
            return (T)Convert.ChangeType(res!, typeof(T));
        }

        public (decimal Credit, decimal Versement, decimal Remise) GetClientBalance(int clientId)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "SELECT COALESCE(Credit,0), COALESCE(Versement,0), COALESCE(Remise,0) FROM Clients WHERE ID_Client = @id", conn);
            cmd.Parameters.AddWithValue("@id", clientId);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), $"Client {clientId} not found.");
            return (r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2));
        }

        public (int? ClientId, decimal Montant, decimal AncienCredit, decimal CreditApres, decimal MontantPaye, decimal MontantRestant, int StatutDette) GetInvoiceDetail(string invoiceNo)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "SELECT ID_Client, COALESCE(Montant,0), COALESCE(Ancien_Credit,0), COALESCE(Credit_Apres,0), COALESCE(Montant_Paye,0), COALESCE(Montant_Restant,0), COALESCE(Statut_Dette,1) " +
                "FROM VenteDetails WHERE N_Facture = @inv", conn);
            cmd.Parameters.AddWithValue("@inv", invoiceNo);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), $"VenteDetails {invoiceNo} not found.");
            return (
                r.IsDBNull(0) ? null : r.GetInt32(0),
                r.GetDecimal(1),
                r.GetDecimal(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetInt32(6));
        }

        public void ExecutePurchase(
            string invoiceNumber,
            int? fournisseurId,
            int userId,
            IReadOnlyList<PurchaseItem> items,
            decimal paidAmount = 0m,
            string? paymentNotes = null)
        {
            var (commands, paramsArray) = PurchaseService.BuildPurchaseTransaction(
                invoiceNumber, fournisseurId, userId, items, paidAmount, paymentNotes);

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            try
            {
                for (int i = 0; i < commands.Length; i++)
                {
                    using var cmd = new FbCommand(commands[i], conn, tx);
                    if (paramsArray[i] != null && paramsArray[i].Length > 0)
                        cmd.Parameters.AddRange(paramsArray[i]);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        public (decimal Credit, decimal Versement, decimal Remise) GetSupplierBalance(int supplierId)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "SELECT COALESCE(Credit,0), COALESCE(Versement,0), COALESCE(Remise,0) FROM Fournisseurs WHERE ID_Fournisseurs = @id", conn);
            cmd.Parameters.AddWithValue("@id", supplierId);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), $"Supplier {supplierId} not found.");
            return (r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2));
        }

        public (int? SupplierId, decimal Montant, decimal AncienCredit, decimal CreditApres, decimal MontantPaye, decimal MontantRestant, int StatutDette) GetAchatDetail(string invoiceNo)
        {
            using var conn = OpenConnection();
            using var cmd = new FbCommand(
                "SELECT ID_Fournisseurs, COALESCE(Montant,0), COALESCE(Ancien_Credit,0), COALESCE(Credit_Apres,0), COALESCE(Montant_Paye,0), COALESCE(Montant_Restant,0), COALESCE(Statut_Dette,1) " +
                "FROM AchatDetails WHERE N_Facture = @inv", conn);
            cmd.Parameters.AddWithValue("@inv", invoiceNo);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), $"AchatDetails {invoiceNo} not found.");
            return (
                r.IsDBNull(0) ? null : r.GetInt32(0),
                r.GetDecimal(1),
                r.GetDecimal(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetInt32(6));
        }

        public void Dispose()
        {
            try { FbConnection.ClearAllPools(); } catch { }
            try
            {
                if (File.Exists(_dbPath))
                    File.Delete(_dbPath);
            }
            catch { }
        }
    }

    [Fact]
    public void Scenario1_WalkInSale_NoCustomer_NullClient_NetDiscounted_StockDecrements()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Product WalkIn", initialStock: 20m, buyPrice: 300m, wholesalePrice: 450m, retailPrice: 500m);

        // 2 x 500 = 1000, discount 100 => Net 900, walk-in (clientId = 0 => NULL)
        db.ExecuteSale(
            "FAC-WALK-001",
            clientId: 0,
            userId: 1,
            lines: new[] { new SaleLineInput(artId, 2m, "Pcs", 500m) },
            discount: 100m,
            paidAmount: 900m);

        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments"));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM Clients"));

        var detail = db.GetInvoiceDetail("FAC-WALK-001");
        Assert.Null(detail.ClientId);
        Assert.Equal(900m, detail.Montant);

        decimal remainingStock = db.Scalar<decimal>("SELECT COALESCE(Quant,0) FROM Stock WHERE ID_Article = @id", ("@id", artId));
        Assert.Equal(18m, remainingStock);
    }

    [Fact]
    public void Scenario2_CustomerCreditSale_ZeroPayment_SetsDebtAndSnapshot()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Product Credit", 15m, 300m, 450m, 500m);
        int clientId = db.SeedClient("Client Credit Zero");

        db.ExecuteSale(
            "FAC-CRED-001",
            clientId: clientId,
            userId: 1,
            lines: new[] { new SaleLineInput(artId, 2m, "Pcs", 500m) },
            discount: 0m,
            paidAmount: 0m);

        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));

        var bal = db.GetClientBalance(clientId);
        Assert.Equal((1000m, 0m, 1000m), bal);

        var detail = db.GetInvoiceDetail("FAC-CRED-001");
        Assert.Equal(clientId, detail.ClientId);
        Assert.Equal(1000m, detail.Montant);
        Assert.Equal(0m, detail.AncienCredit);
        Assert.Equal(1000m, detail.CreditApres);
        Assert.Equal(0m, detail.MontantPaye);
        Assert.Equal(1000m, detail.MontantRestant);
    }

    [Fact]
    public void Scenario3_CustomerCashSale_ExactPayment_BeforeInsertSnapshotAccurate()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Product Cash", 15m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Client Cash Exact");

        db.ExecuteSale(
            "FAC-CASH-001",
            clientId: clientId,
            userId: 1,
            lines: new[] { new SaleLineInput(artId, 3m, "Pcs", 250m) },
            discount: 0m,
            paidAmount: 750m);

        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));
        Assert.Equal(750m, db.Scalar<decimal>("SELECT COALESCE(Versement,0) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));
        Assert.Equal(0, db.Scalar<int>("SELECT FIRST 1 COALESCE(Statut,1) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));

        // Auto-cycle settlement: exact cash closes active cycle cleanly while preserving payment row & snapshot
        var bal = db.GetClientBalance(clientId);
        Assert.Equal((0m, 0m, 0m), bal);

        // Critical verification: CustomerPayments ran BEFORE VentesG, so TRG_VENTEDETAILS_SNAPSHOT_INS sees Montant_Paye = 750
        var detail = db.GetInvoiceDetail("FAC-CASH-001");
        Assert.Equal(750m, detail.Montant);
        Assert.Equal(0m, detail.AncienCredit);
        Assert.Equal(750m, detail.CreditApres);
        Assert.Equal(750m, detail.MontantPaye);
        Assert.Equal(0m, detail.MontantRestant);
        Assert.Equal(0, detail.StatutDette);
    }

    [Fact]
    public void Scenario4_Week1Credit_ThenWeek2_PayNewInvoiceOnly_OldDebtPreserved_FifoSettlesWeek1First()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("MultiWeek Item", 50m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Client MultiWeek");

        // Week 1: Invoice 1000, paid 0
        db.ExecuteSale(
            "FAC-W1",
            clientId,
            1,
            new[] { new SaleLineInput(artId, 2m, "Pcs", 500m) },
            discount: 0m,
            paidAmount: 0m);

        // Week 2: New invoice 500, paid 500 (note old 1000 debt remains Statut_Dette=1 in DB!)
        db.ExecuteSale(
            "FAC-W2",
            clientId,
            1,
            new[] { new SaleLineInput(artId, 2m, "Pcs", 250m) },
            discount: 0m,
            paidAmount: 500m);

        var bal = db.GetClientBalance(clientId);
        Assert.Equal((1500m, 500m, 1000m), bal);

        var d1 = db.GetInvoiceDetail("FAC-W1");
        var d2 = db.GetInvoiceDetail("FAC-W2");
        Assert.Equal(1, d1.StatutDette);
        Assert.Equal(1, d2.StatutDette);
        Assert.Equal(1000m, d2.AncienCredit);
        Assert.Equal(1500m, d2.CreditApres);
        Assert.Equal(500m, d2.MontantPaye);
        Assert.Equal(1000m, d2.MontantRestant);

        var fifo = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("FAC-W1", clientId, d1.Montant, d1.StatutDette),
                new FifoInvoiceInput("FAC-W2", clientId, d2.Montant, d2.StatutDette)
            },
            bal.Versement);

        // FIFO settles oldest debt first: 500 applied to FAC-W1 => W1 has 500 remaining, W2 has 500 remaining
        Assert.Equal(new FifoInvoiceAllocation(500m, 500m), fifo["FAC-W1"]);
        Assert.Equal(new FifoInvoiceAllocation(0m, 500m), fifo["FAC-W2"]);
        Assert.Equal(bal.Remise, fifo.Values.Sum(x => x.Remaining));
    }

    [Fact]
    public void Scenario5_Week1Credit_ThenWeek2_Pay1200_ThenSettleRemaining300()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("FIFO Settlement Item", 50m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Client FIFO Settlement");

        db.ExecuteSale("FAC-F1", clientId, 1, new[] { new SaleLineInput(artId, 2m, "Pcs", 500m) }, 0m, 0m);
        db.ExecuteSale("FAC-F2", clientId, 1, new[] { new SaleLineInput(artId, 2m, "Pcs", 250m) }, 0m, 1200m);

        var balAfterW2 = db.GetClientBalance(clientId);
        Assert.Equal((1500m, 1200m, 300m), balAfterW2);

        var fifoW2 = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("FAC-F1", clientId, 1000m, 1),
                new FifoInvoiceInput("FAC-F2", clientId, 500m, 1)
            },
            balAfterW2.Versement);

        Assert.Equal(new FifoInvoiceAllocation(1000m, 0m), fifoW2["FAC-F1"]);
        Assert.Equal(new FifoInvoiceAllocation(200m, 300m), fifoW2["FAC-F2"]);

        // Final payment of 300 via CustomerPayments only (triggers recalculate Versement)
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand(
            "INSERT INTO CustomerPayments (ID_Client, Versement, Notes, Date_Versement, UserID) VALUES (@cid, @amt, @notes, CURRENT_TIMESTAMP, 1)", conn))
        {
            cmd.Parameters.AddWithValue("@cid", clientId);
            cmd.Parameters.AddWithValue("@amt", 300m);
            cmd.Parameters.AddWithValue("@notes", PosSalesHelper.TruncateNote("Final settlement of old and new invoices"));
            cmd.ExecuteNonQuery();
        }

        // Auto-cycle settlement closed active cycle cleanly once Remise hit 0, preserving all payments & snapshots
        var balFinal = db.GetClientBalance(clientId);
        Assert.Equal((0m, 0m, 0m), balFinal);
        Assert.Equal(2, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));
        Assert.Equal(0, db.GetInvoiceDetail("FAC-F1").StatutDette);
        Assert.Equal(0, db.GetInvoiceDetail("FAC-F2").StatutDette);

        var fifoFinal = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("FAC-F1", clientId, 1000m, 0),
                new FifoInvoiceInput("FAC-F2", clientId, 500m, 0)
            },
            balFinal.Versement);

        Assert.Equal(new FifoInvoiceAllocation(1000m, 0m), fifoFinal["FAC-F1"]);
        Assert.Equal(new FifoInvoiceAllocation(500m, 0m), fifoFinal["FAC-F2"]);
    }

    [Fact]
    public void Scenario6_PayCustomerAndSupplier_SingleTriggerVersement_Over50CharNoteTruncated()
    {
        using var db = TempFirebirdDb.Create();
        int clientId = db.SeedClient("Client Pay Note");
        int supplierId = db.SeedSupplier("Supplier Pay Note");

        string veryLongNote = new string('A', 75);
        string safeNote = PosSalesHelper.TruncateNote(veryLongNote, 50);
        Assert.Equal(50, safeNote.Length);

        using (var conn = db.OpenConnection())
        {
            using (var cCmd = new FbCommand(
                "INSERT INTO CustomerPayments (ID_Client, Versement, Notes, Date_Versement, UserID) VALUES (@cid, 500, @notes, CURRENT_TIMESTAMP, 1)", conn))
            {
                cCmd.Parameters.AddWithValue("@cid", clientId);
                cCmd.Parameters.AddWithValue("@notes", safeNote);
                cCmd.ExecuteNonQuery();
            }

            using (var sCmd = new FbCommand(
                "INSERT INTO FournisseurPayments (ID_Fournisseurs, Versement, Notes, Date_Versement, UserID) VALUES (@sid, 400, @notes, CURRENT_TIMESTAMP, 1)", conn))
            {
                sCmd.Parameters.AddWithValue("@sid", supplierId);
                sCmd.Parameters.AddWithValue("@notes", safeNote);
                sCmd.ExecuteNonQuery();
            }
        }

        // Verify trigger computed exact Versement once (NOT 1000 / 800 from manual double UPDATE!)
        Assert.Equal(500m, db.Scalar<decimal>("SELECT COALESCE(Versement,0) FROM Clients WHERE ID_Client = @id", ("@id", clientId)));
        Assert.Equal(400m, db.Scalar<decimal>("SELECT COALESCE(Versement,0) FROM Fournisseurs WHERE ID_Fournisseurs = @id", ("@id", supplierId)));
    }

    [Fact]
    public void Scenario7_DiscountDistribution_ExactNetTotal_MultiLineAndUnitLines_SavedInDb()
    {
        // Unit check 1: Desktop SalesService.ApplyDiscountToLines preserves exact Net with uneven rounding
        var lines = new List<SaleLineInput>
        {
            new(1, 1m, "Pcs", 333m),
            new(2, 1m, "Pcs", 333m),
            new(3, 1m, "Pcs", 334m)
        };
        var desktopScaled = SalesService.ApplyDiscountToLines(lines, 100m);
        decimal desktopNet = desktopScaled.Sum(x => Math.Round(x.Quant * x.UnitPrice, 2, MidpointRounding.AwayFromZero));
        Assert.Equal(900m, desktopNet);

        // Unit check 2: Mobile PosSalesHelper.ScalePricesForDiscount matches multi-quantity and 100% discount
        var qtyItems = new List<(decimal Quantity, decimal Price)> { (3m, 100m), (2m, 150m) };
        var mobilePrices = PosSalesHelper.ScalePricesForDiscount(qtyItems, 75m);
        decimal mobileNet = qtyItems.Select((x, i) => Math.Round(x.Quantity * mobilePrices[i], 2, MidpointRounding.AwayFromZero)).Sum();
        Assert.Equal(525m, mobileNet);
        Assert.All(mobilePrices, p => Assert.True(p >= 0m));

        var fullDisc = PosSalesHelper.ScalePricesForDiscount(qtyItems, 9999m);
        Assert.All(fullDisc, p => Assert.Equal(0m, p));

        // DB persistence check with fractional discount on real Firebird database
        using var db = TempFirebirdDb.Create();
        int a1 = db.SeedArticle("Disc Art 1", 20m, 100m, 300m, 333m);
        int a2 = db.SeedArticle("Disc Art 2", 20m, 100m, 300m, 333m);
        int a3 = db.SeedArticle("Disc Art 3", 20m, 100m, 300m, 334m);
        int clientId = db.SeedClient("Client Discount");

        db.ExecuteSale(
            "FAC-DISC-001",
            clientId,
            1,
            new[]
            {
                new SaleLineInput(a1, 1m, "Pcs", 333m),
                new SaleLineInput(a2, 1m, "Pcs", 333m),
                new SaleLineInput(a3, 1m, "Pcs", 334m)
            },
            discount: 123m,
            paidAmount: 877m);

        var detail = db.GetInvoiceDetail("FAC-DISC-001");
        var bal = db.GetClientBalance(clientId);
        Assert.Equal(877m, detail.Montant);
        Assert.Equal(877m, detail.MontantPaye);
        Assert.Equal(0m, detail.MontantRestant);
        Assert.Equal(0, detail.StatutDette);
        Assert.Equal((0m, 0m, 0m), bal);
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 0", ("@c", clientId)));
    }

    [Fact]
    public void Scenario8_AtomicTransactionRollback_FailureMidSale_RevertsPaymentInvoiceAndStock()
    {
        using var db = TempFirebirdDb.Create();
        int validArtId = db.SeedArticle("Valid Item", 10m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Client Rollback");

        // Second line intentionally uses missing ID_Article = 999999 to trigger VENTESG_STOCK_FK violation mid-transaction
        Assert.ThrowsAny<Exception>(() =>
            db.ExecuteSale(
                "FAC-FAIL-001",
                clientId,
                1,
                new[]
                {
                    new SaleLineInput(validArtId, 2m, "Pcs", 250m),
                    new SaleLineInput(999999, 1m, "Pcs", 100m)
                },
                discount: 0m,
                paidAmount: 400m));

        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM VenteDetails WHERE N_Facture = 'FAC-FAIL-001'"));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM VentesG WHERE N_Facture = 'FAC-FAIL-001'"));

        var bal = db.GetClientBalance(clientId);
        Assert.Equal((0m, 0m, 0m), bal);

        decimal stockLeft = db.Scalar<decimal>("SELECT COALESCE(Quant,0) FROM Stock WHERE ID_Article = @id", ("@id", validArtId));
        Assert.Equal(10m, stockLeft);
    }

    [Fact]
    public void FifoAllocation_WalkInAndStatutDetteZero_AlwaysTreatedAsSettled()
    {
        var alloc = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("FAC-WALK", 0, 500m, 1),
                new FifoInvoiceInput("FAC-RESET", 7, 1000m, 0),
                new FifoInvoiceInput("FAC-OPEN", 7, 600m, 1)
            },
            totalClientVersement: 200m);

        Assert.Equal(new FifoInvoiceAllocation(500m, 0m), alloc["FAC-WALK"]);
        Assert.Equal(new FifoInvoiceAllocation(1000m, 0m), alloc["FAC-RESET"]);
        Assert.Equal(new FifoInvoiceAllocation(200m, 400m), alloc["FAC-OPEN"]);
    }

    [Fact]
    public void Purchase_SupplierCreditZeroPayment_SetsDebtSnapshotAndStock()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("Supplier Credit Zero");

        var item = new PurchaseItem
        {
            Reference = "REF-PUR-ZERO",
            CodeBarres = "CB-PUR-ZERO-01",
            Designation = "Brake Pad Set",
            Unit = "Pcs",
            Qty = 10m,
            Price = 200m,
            PrixGros = 260m,
            PrixDetail = 300m
        };

        db.ExecutePurchase("ACH-CRED-001", supplierId, userId: 1, new[] { item }, paidAmount: 0m);

        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId)));
        Assert.Equal((2000m, 0m, 2000m), db.GetSupplierBalance(supplierId));

        var detail = db.GetAchatDetail("ACH-CRED-001");
        Assert.Equal(supplierId, detail.SupplierId);
        Assert.Equal(2000m, detail.Montant);
        Assert.Equal(0m, detail.AncienCredit);
        Assert.Equal(2000m, detail.CreditApres);
        Assert.Equal(0m, detail.MontantPaye);
        Assert.Equal(2000m, detail.MontantRestant);

        decimal stockQty = db.Scalar<decimal>("SELECT COALESCE(SUM(Quant),0) FROM Stock WHERE Reference = 'REF-PUR-ZERO'");
        decimal lotQty = db.Scalar<decimal>("SELECT COALESCE(SUM(Quant_Restante),0) FROM Lots WHERE Reference = 'REF-PUR-ZERO'");
        Assert.Equal(10m, stockQty);
        Assert.Equal(10m, lotQty);
    }

    [Fact]
    public void Purchase_SupplierExactCash_PaymentBeforeAchats_SingleVersementAndSnapshotZeroRemaining()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("Supplier Cash Exact");

        var item = new PurchaseItem
        {
            Reference = "REF-PUR-CASH",
            CodeBarres = "CB-PUR-CASH-01",
            Designation = "Oil Filter Pro",
            Unit = "Pcs",
            Qty = 5m,
            Price = 300m,
            PrixGros = 380m,
            PrixDetail = 450m
        };

        string longNote = new string('N', 80); // Verifies truncation <= 50 chars before DB insert
        db.ExecutePurchase("ACH-CASH-001", supplierId, userId: 1, new[] { item }, paidAmount: 1500m, paymentNotes: longNote);

        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId)));
        Assert.Equal(0, db.Scalar<int>("SELECT FIRST 1 COALESCE(Statut,1) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId)));
        string storedNote = db.Scalar<string>("SELECT FIRST 1 Notes FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId));
        Assert.True(storedNote.Length <= 50);

        // Auto-cycle settlement archives exact cash purchase while keeping snapshot & payment receipt
        Assert.Equal((0m, 0m, 0m), db.GetSupplierBalance(supplierId));

        var detail = db.GetAchatDetail("ACH-CASH-001");
        Assert.Equal(1500m, detail.Montant);
        Assert.Equal(1500m, detail.MontantPaye);
        Assert.Equal(0m, detail.MontantRestant);
        Assert.Equal(0m, detail.AncienCredit);
        Assert.Equal(1500m, detail.CreditApres);
        Assert.Equal(0, detail.StatutDette);
    }

    [Fact]
    public void Purchase_MultiWeekPartialPayment_FifoAndSupplierRemiseAccurate()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("Supplier MultiWeek");

        db.ExecutePurchase("ACH-W1", supplierId, userId: 1, new[]
        {
            new PurchaseItem { Reference = "REF-MW1", CodeBarres = "CB-MW1", Designation = "Part W1", Unit = "Pcs", Qty = 10m, Price = 100m, PrixGros = 150m, PrixDetail = 180m }
        }, paidAmount: 0m);

        db.ExecutePurchase("ACH-W2", supplierId, userId: 1, new[]
        {
            new PurchaseItem { Reference = "REF-MW2", CodeBarres = "CB-MW2", Designation = "Part W2", Unit = "Pcs", Qty = 5m, Price = 100m, PrixGros = 150m, PrixDetail = 180m }
        }, paidAmount: 500m);

        Assert.Equal((1500m, 500m, 1000m), db.GetSupplierBalance(supplierId));

        // Additional payment of 700 settles Week 1 (1000) and leaves 300 on Week 2
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand(
            "INSERT INTO FournisseurPayments (ID_Fournisseurs, Versement, Notes, Date_Versement, UserID) VALUES (@fid, 700, 'Pay 700', CURRENT_TIMESTAMP, 1)", conn))
        {
            cmd.Parameters.AddWithValue("@fid", supplierId);
            cmd.ExecuteNonQuery();
        }

        var bal = db.GetSupplierBalance(supplierId);
        Assert.Equal((1500m, 1200m, 300m), bal);

        var fifo = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("ACH-W1", supplierId, 1000m, 1),
                new FifoInvoiceInput("ACH-W2", supplierId, 500m, 1)
            },
            totalClientVersement: bal.Versement);

        Assert.Equal(new FifoInvoiceAllocation(1000m, 0m), fifo["ACH-W1"]);
        Assert.Equal(new FifoInvoiceAllocation(200m, 300m), fifo["ACH-W2"]);
    }

    [Fact]
    public void Purchase_AtomicRollback_FailureMidInsert_RevertsPaymentAndAchatAndStock()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("Supplier Rollback");

        var validLine = new PurchaseItem
        {
            Reference = "REF-RB-VALID",
            CodeBarres = "CB-RB-VALID",
            Designation = "Valid Rollback Item",
            Unit = "Pcs",
            Qty = 5m,
            Price = 200m,
            PrixGros = 260m,
            PrixDetail = 300m
        };
        var failingLine = new PurchaseItem
        {
            Reference = new string('X', 200), // Exceeds VARCHAR limit to fail mid-transaction
            CodeBarres = new string('B', 200),
            Designation = "Failing Line",
            Unit = "Pcs",
            Qty = 1m,
            Price = 100m,
            PrixGros = 150m,
            PrixDetail = 180m
        };

        Assert.ThrowsAny<Exception>(() =>
            db.ExecutePurchase("ACH-FAIL-001", supplierId, userId: 1, new[] { validLine, failingLine }, paidAmount: 500m));

        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId)));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM AchatDetails WHERE N_Facture = 'ACH-FAIL-001'"));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM Achats WHERE N_Facture = 'ACH-FAIL-001'"));
        Assert.Equal((0m, 0m, 0m), db.GetSupplierBalance(supplierId));
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM Stock WHERE Reference = 'REF-RB-VALID'"));
    }

    [Fact]
    public void SupplierUpdate_PreservesVersementAndRemise()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("Supplier Initial");

        db.ExecutePurchase("ACH-UPD-001", supplierId, userId: 1, new[]
        {
            new PurchaseItem { Reference = "REF-SUP-UPD", CodeBarres = "CB-SUP-UPD", Designation = "Filter X", Unit = "Pcs", Qty = 10m, Price = 100m, PrixGros = 140m, PrixDetail = 170m }
        }, paidAmount: 400m);

        Assert.Equal((1000m, 400m, 600m), db.GetSupplierBalance(supplierId));

        // Exact fixed UPDATE from SuppliersPage.UpdateSupplierAsync (never overwrites Credit or Versement)
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand(
            "UPDATE Fournisseurs SET Nom = @nom, Phone = @phone, Address = @address, Notes = @notes WHERE ID_Fournisseurs = @id", conn))
        {
            cmd.Parameters.AddWithValue("@nom", "Supplier Renamed");
            cmd.Parameters.AddWithValue("@phone", "0550123456");
            cmd.Parameters.AddWithValue("@address", "Algiers");
            cmd.Parameters.AddWithValue("@notes", "Updated metadata only");
            cmd.Parameters.AddWithValue("@id", supplierId);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal("Supplier Renamed", db.Scalar<string>("SELECT Nom FROM Fournisseurs WHERE ID_Fournisseurs = @id", ("@id", supplierId)));
        Assert.Equal((1000m, 400m, 600m), db.GetSupplierBalance(supplierId));
    }

    [Fact]
    public void WholesaleDiscountAndCustomerCheckout_EndToEnd()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Wholesale Bearing", initialStock: 50m, buyPrice: 100m, wholesalePrice: 250m, retailPrice: 300m);
        int clientId = db.SeedClient("Wholesale Partner");

        // Ticket 1: 4 x 250 = 1000, discount = 150 => net = 850, paid = 500 => remaining = 350
        db.ExecuteSale(
            "FAC-WH-001",
            clientId,
            userId: 1,
            new[] { new SaleLineInput(artId, 4m, "Pcs", 250m) },
            discount: 150m,
            paidAmount: 500m,
            paymentNotes: "Acompte Wholesale");

        var d1 = db.GetInvoiceDetail("FAC-WH-001");
        Assert.Equal(850m, d1.Montant);
        Assert.Equal(500m, d1.MontantPaye);
        Assert.Equal(350m, d1.MontantRestant);
        Assert.Equal((850m, 500m, 350m), db.GetClientBalance(clientId));

        // Ticket 2: 2 x 250 = 500, discount = 50 => net = 450, paid = 0 => total remaining = 800
        db.ExecuteSale(
            "FAC-WH-002",
            clientId,
            userId: 1,
            new[] { new SaleLineInput(artId, 2m, "Pcs", 250m) },
            discount: 50m,
            paidAmount: 0m);

        var d2 = db.GetInvoiceDetail("FAC-WH-002");
        Assert.Equal(450m, d2.Montant);
        Assert.Equal(850m, d2.AncienCredit);
        Assert.Equal(1300m, d2.CreditApres);
        Assert.Equal((1300m, 500m, 800m), db.GetClientBalance(clientId));
    }

    [Fact]
    public void ExecutiveAnalyticsQueries_ComputeProfitTvaNetAndPurchasesTotals()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Analytics Part", initialStock: 30m, buyPrice: 100m, wholesalePrice: 180m, retailPrice: 200m);
        int clientId = db.SeedClient("Analytics Buyer");
        int supplierId = db.SeedSupplier("Analytics Supplier");

        db.ExecuteSale("FAC-AN-001", clientId, userId: 1, new[] { new SaleLineInput(artId, 3m, "Pcs", 200m) }, discount: 0m, paidAmount: 600m);
        db.ExecutePurchase("ACH-AN-001", supplierId, userId: 1, new[]
        {
            new PurchaseItem { Reference = "REF-AN-P1", CodeBarres = "CB-AN-P1", Designation = "Restock Part", Unit = "Pcs", Qty = 4m, Price = 100m, PrixGros = 150m, PrixDetail = 200m }
        }, paidAmount: 400m);

        decimal totalSales = db.Scalar<decimal>("SELECT COALESCE(SUM(Montant), 0) FROM VentesG");
        decimal totalProfit = db.Scalar<decimal>("SELECT COALESCE(SUM(PROFIT), 0) FROM VentesG");
        decimal totalPurchases = db.Scalar<decimal>("SELECT COALESCE(SUM(Montant), 0) FROM Achats");
        string topProduct = db.Scalar<string>("SELECT FIRST 1 Designation FROM VentesG GROUP BY Designation ORDER BY SUM(Montant) DESC");

        Assert.Equal(600m, totalSales);
        Assert.True(totalProfit > 0m);
        Assert.Equal(400m, totalPurchases);
        Assert.Equal("Analytics Part", topProduct.Trim());
    }

    [Fact]
    public void AutoCycle_MultiLinePartialPayment_Line1EqualsPaid_DoesNotFalseCloseMidInvoice()
    {
        using var db = TempFirebirdDb.Create();
        int clientId = db.SeedClient("MultiLine Trap Client");
        var lines = new List<SaleLineInput>();
        for (int i = 1; i <= 5; i++)
        {
            int artId = db.SeedArticle($"MultiLine Item {i}", initialStock: 20m, buyPrice: 100m, wholesalePrice: 400m, retailPrice: 500m);
            lines.Add(new SaleLineInput(artId, 1m, "Pcs", 500m));
        }

        // Line 1 = 500 matches Paid = 500 mid-transaction! ON TRANSACTION COMMIT must wait for all 5 lines (2500)
        db.ExecuteSale("FAC-ML-001", clientId, 1, lines, discount: 0m, paidAmount: 500m);

        var detail = db.GetInvoiceDetail("FAC-ML-001");
        Assert.Equal(2500m, detail.Montant);
        Assert.Equal(1, detail.StatutDette);
        Assert.Equal((2500m, 500m, 2000m), db.GetClientBalance(clientId));
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 1", ("@c", clientId)));
    }

    [Fact]
    public void AutoCycle_MultiLineCashPurchase_SettlesCleanlyAfterLastLineAndPreservesSnapshot()
    {
        using var db = TempFirebirdDb.Create();
        int supplierId = db.SeedSupplier("MultiLine Cash Supplier");
        var items = Enumerable.Range(1, 5).Select(i => new PurchaseItem
        {
            Reference = $"REF-ML-P{i}",
            CodeBarres = $"CB-ML-P{i}",
            Designation = $"Supp Part {i}",
            Unit = "Pcs",
            Qty = 1m,
            Price = 500m,
            PrixGros = 600m,
            PrixDetail = 700m
        }).ToList();

        db.ExecutePurchase("ACH-ML-001", supplierId, userId: 1, items, paidAmount: 2500m);

        Assert.Equal((0m, 0m, 0m), db.GetSupplierBalance(supplierId));
        var detail = db.GetAchatDetail("ACH-ML-001");
        Assert.Equal(2500m, detail.Montant);
        Assert.Equal(2500m, detail.MontantPaye);
        Assert.Equal(0m, detail.MontantRestant);
        Assert.Equal(0, detail.StatutDette);

        int payStatut = db.Scalar<int>("SELECT FIRST 1 COALESCE(Statut,1) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId));
        int payCycle = db.Scalar<int>("SELECT FIRST 1 COALESCE(CYCLE_ID,0) FROM FournisseurPayments WHERE ID_Fournisseurs = @s", ("@s", supplierId));
        int detCycle = db.Scalar<int>("SELECT FIRST 1 COALESCE(CYCLE_ID,0) FROM AchatDetails WHERE N_Facture = 'ACH-ML-001'");
        Assert.Equal(0, payStatut);
        Assert.True(payCycle > 0);
        Assert.Equal(payCycle, detCycle);
    }

    [Fact]
    public void AutoCycle_OverpaymentAdvanceDeposit_RemiseNegative_DoesNotWipeSurplusUntilConsumed()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Advance Item", 50m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Overpay Client");

        // Buy 1000, pay 1500 => Remise = -500 advance credit (MUST stay active Statut=1)
        db.ExecuteSale("FAC-OV-1", clientId, 1, new[] { new SaleLineInput(artId, 4m, "Pcs", 250m) }, 0m, 1500m);

        Assert.Equal((1000m, 1500m, -500m), db.GetClientBalance(clientId));
        Assert.Equal(1, db.GetInvoiceDetail("FAC-OV-1").StatutDette);
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 1", ("@c", clientId)));

        // Consume remaining 500 advance on second purchase => total Credit = 1500 == Versement 1500 => auto-closes!
        db.ExecuteSale("FAC-OV-2", clientId, 1, new[] { new SaleLineInput(artId, 2m, "Pcs", 250m) }, 0m, 0m);

        Assert.Equal((0m, 0m, 0m), db.GetClientBalance(clientId));
        Assert.Equal(0, db.GetInvoiceDetail("FAC-OV-1").StatutDette);
        Assert.Equal(0, db.GetInvoiceDetail("FAC-OV-2").StatutDette);
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 0", ("@c", clientId)));
    }

    [Fact]
    public void AutoCycle_ReduceOrDeleteSettledPayment_AutoReopensSharedCycle()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Reopen Part", 30m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Reopen Client");
        int supplierId = db.SeedSupplier("Reopen Supplier");

        // 1. Client settles 1000 => closes into Cycle #c1
        db.ExecuteSale("FAC-RO-1", clientId, 1, new[] { new SaleLineInput(artId, 4m, "Pcs", 250m) }, 0m, 1000m);
        Assert.Equal((0m, 0m, 0m), db.GetClientBalance(clientId));
        int cycle1 = db.Scalar<int>("SELECT COALESCE(CYCLE_ID,0) FROM VenteDetails WHERE N_Facture = 'FAC-RO-1'");
        Assert.True(cycle1 > 0);

        // Reduce archived payment from 1000 to 600 => must auto-reopen FAC-RO-1 and show Remise = 400
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand("UPDATE CustomerPayments SET Versement = 600 WHERE ID_Client = @c", conn))
        {
            cmd.Parameters.AddWithValue("@c", clientId);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal((1000m, 600m, 400m), db.GetClientBalance(clientId));
        Assert.Equal(1, db.GetInvoiceDetail("FAC-RO-1").StatutDette);
        Assert.Equal(0, db.Scalar<int>("SELECT COUNT(*) FROM VenteDetails WHERE N_Facture = 'FAC-RO-1' AND CYCLE_ID IS NOT NULL"));

        // Pay final 400 => closes into a fresh CYCLE_ID > cycle1 with both payments preserved
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand(
            "INSERT INTO CustomerPayments (ID_Client, Versement, Notes, Date_Versement, UserID) VALUES (@c, 400, 'Reopen Settle', CURRENT_TIMESTAMP, 1)", conn))
        {
            cmd.Parameters.AddWithValue("@c", clientId);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal((0m, 0m, 0m), db.GetClientBalance(clientId));
        Assert.Equal(2, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 0", ("@c", clientId)));
        int cycle2 = db.Scalar<int>("SELECT COALESCE(CYCLE_ID,0) FROM VenteDetails WHERE N_Facture = 'FAC-RO-1'");
        Assert.True(cycle2 > cycle1);

        // 2. Supplier exact cash => delete payment row => must auto-reopen supplier invoice debt
        db.ExecutePurchase("ACH-RO-1", supplierId, 1, new[]
        {
            new PurchaseItem { Reference = "REF-RO-S1", CodeBarres = "CB-RO-S1", Designation = "Supplier Reopen", Unit = "Pcs", Qty = 2m, Price = 500m, PrixGros = 600m, PrixDetail = 700m }
        }, paidAmount: 1000m);
        Assert.Equal((0m, 0m, 0m), db.GetSupplierBalance(supplierId));

        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand("DELETE FROM FournisseurPayments WHERE ID_Fournisseurs = @s", conn))
        {
            cmd.Parameters.AddWithValue("@s", supplierId);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal((1000m, 0m, 1000m), db.GetSupplierBalance(supplierId));
        Assert.Equal(1, db.GetAchatDetail("ACH-RO-1").StatutDette);
    }

    [Fact]
    public void AutoCycle_DeleteSettledInvoice_AutoReopensPaymentAsAdvanceCredit()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Void Inv Part", 30m, 100m, 200m, 200m);
        int clientId = db.SeedClient("Void Inv Client");

        db.ExecuteSale("FAC-VOID-1", clientId, 1, new[] { new SaleLineInput(artId, 3m, "Pcs", 200m) }, 0m, 0m);
        db.ExecuteSale("FAC-VOID-2", clientId, 1, new[] { new SaleLineInput(artId, 2m, "Pcs", 200m) }, 0m, 1000m);
        Assert.Equal((0m, 0m, 0m), db.GetClientBalance(clientId));

        // Delete FAC-VOID-2 (400): FAC-VOID-1 (600) + Pay-1 (1000) reopen => Remise = -400 advance credit
        using (var conn = db.OpenConnection())
        using (var cmd = new FbCommand("DELETE FROM VenteDetails WHERE N_Facture = 'FAC-VOID-2'", conn))
            cmd.ExecuteNonQuery();

        Assert.Equal((600m, 1000m, -400m), db.GetClientBalance(clientId));
        Assert.Equal(1, db.GetInvoiceDetail("FAC-VOID-1").StatutDette);
        Assert.Equal(1, db.Scalar<int>("SELECT FIRST 1 COALESCE(Statut,1) FROM CustomerPayments WHERE ID_Client = @c", ("@c", clientId)));
    }

    [Fact]
    public void AutoCycle_PreExistingSettledAccounts_ArchivedOnMigrationWithoutDeletingPayments()
    {
        // Start from unmigrated template DB first
        using var db = TempFirebirdDb.Create(applyCycleMigration: false);
        int artId = db.SeedArticle("Legacy Item", 20m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Legacy Settled Client");
        int supplierId = db.SeedSupplier("Legacy Settled Supplier");

        db.ExecuteSale("FAC-LEG-1", clientId, 1, new[] { new SaleLineInput(artId, 2m, "Pcs", 250m) }, 0m, 500m);
        db.ExecutePurchase("ACH-LEG-1", supplierId, 1, new[]
        {
            new PurchaseItem { Reference = "REF-LEG-1", CodeBarres = "CB-LEG-1", Designation = "Legacy Part", Unit = "Pcs", Qty = 4m, Price = 100m, PrixGros = 150m, PrixDetail = 200m }
        }, paidAmount: 400m);

        // Before migration: cumulative balances still sit at (500, 500, 0) and (400, 400, 0)
        Assert.Equal((500m, 500m, 0m), db.GetClientBalance(clientId));
        Assert.Equal((400m, 400m, 0m), db.GetSupplierBalance(supplierId));

        // Apply idempotent cycle migration cleanly (called twice to verify idempotency)
        using (var conn = db.OpenConnection())
        {
            DebtCycleService.ApplySchemaAndTriggers(conn);
            DebtCycleService.ApplySchemaAndTriggers(conn);
        }

        Assert.Equal((0m, 0m, 0m), db.GetClientBalance(clientId));
        Assert.Equal((0m, 0m, 0m), db.GetSupplierBalance(supplierId));
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM CustomerPayments WHERE ID_Client = @c AND Statut = 0 AND CYCLE_ID IS NOT NULL", ("@c", clientId)));
        Assert.Equal(1, db.Scalar<int>("SELECT COUNT(*) FROM FournisseurPayments WHERE ID_Fournisseurs = @s AND Statut = 0 AND CYCLE_ID IS NOT NULL", ("@s", supplierId)));
    }

    [Fact]
    public void PerProductPercentDiscount_PersistsCatalogPriceAndRemisePct_ComputesProfitAndVenteDetailsAccurately()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Brake Pad Pro", 10m, 100m, 200m, 250m);
        int clientId = db.SeedClient("Discount Client");

        decimal netUnit = SalesService.ComputeDiscountedUnitPrice(200m, 25m);
        Assert.Equal(150m, netUnit);

        db.ExecuteSale(
            "FAC-PCT-1",
            clientId,
            1,
            new[] { new SaleLineInput(artId, 2m, "Pcs", netUnit, CatalogUnitPrice: 200m, DiscountPercent: 25m) },
            discount: 0m,
            paidAmount: 300m);

        Assert.Equal(200m, db.Scalar<decimal>("SELECT COALESCE(PRIX_CATALOGUE,0) FROM VentesG WHERE N_Facture = 'FAC-PCT-1'"));
        Assert.Equal(25m, db.Scalar<decimal>("SELECT COALESCE(REMISE_PCT,0) FROM VentesG WHERE N_Facture = 'FAC-PCT-1'"));
        Assert.Equal(150m, db.Scalar<decimal>("SELECT COALESCE(PRIX_GROS,0) FROM VentesG WHERE N_Facture = 'FAC-PCT-1'"));
        Assert.Equal(300m, db.Scalar<decimal>("SELECT COALESCE(MONTANT,0) FROM VentesG WHERE N_Facture = 'FAC-PCT-1'"));
        Assert.Equal(100m, db.Scalar<decimal>("SELECT COALESCE(PROFIT,0) FROM VentesG WHERE N_Facture = 'FAC-PCT-1'"));

        var det = db.GetInvoiceDetail("FAC-PCT-1");
        Assert.Equal(300m, det.Montant);
        Assert.Equal(0, det.StatutDette);
        Assert.True(db.Scalar<int>("SELECT COALESCE(CYCLE_ID, 0) FROM VenteDetails WHERE N_Facture = 'FAC-PCT-1'") > 0);
    }

    [Fact]
    public void SoldeLifecycle_IsSoldeActive_AndBulkSoldeSql_CategoryAndClearWork()
    {
        Assert.False(SalesService.IsSoldeActive(0m, null));
        Assert.True(SalesService.IsSoldeActive(15m, null));
        Assert.True(SalesService.IsSoldeActive(15m, DateTime.Today));
        Assert.False(SalesService.IsSoldeActive(15m, DateTime.Today.AddDays(-1)));
        Assert.Equal(200m, SalesService.ComputeDiscountedUnitPrice(250m, 20m));

        using var db = TempFirebirdDb.Create();
        int artFiltre = db.SeedArticle("Oil Filter", 20m, 50m, 100m, 120m);
        int artHuile = db.SeedArticle("Engine Oil 5W30", 20m, 150m, 250m, 300m);
        db.ExecuteSql("UPDATE Stock SET Category = 'Filtres', Marque = 'Bosch' WHERE ID_Article = @id", new FbParameter("@id", artFiltre));
        db.ExecuteSql("UPDATE Stock SET Category = 'Huiles', Marque = 'Total' WHERE ID_Article = @id", new FbParameter("@id", artHuile));

        var endDate = DateTime.Today.AddDays(5);
        var (catSql, catParms) = SalesService.BuildBulkSoldeSql(SoldeScope.Category, "Filtres", null, 15m, endDate);
        db.ExecuteSql(catSql, catParms);

        Assert.Equal(15m, db.Scalar<decimal>("SELECT COALESCE(SOLDE_PCT,0) FROM Stock WHERE ID_Article = @id", ("@id", artFiltre)));
        Assert.Equal(0m, db.Scalar<decimal>("SELECT COALESCE(SOLDE_PCT,0) FROM Stock WHERE ID_Article = @id", ("@id", artHuile)));

        var (clearSql, clearParms) = SalesService.BuildBulkSoldeSql(SoldeScope.All, null, null, 0m, null);
        db.ExecuteSql(clearSql, clearParms);
        Assert.Equal(0m, db.Scalar<decimal>("SELECT COALESCE(SOLDE_PCT,0) FROM Stock WHERE ID_Article = @id", ("@id", artFiltre)));
    }

    [Fact]
    public async System.Threading.Tasks.Task PaymentStatusService_InvoicesAndParties_DistinguishesAllAccountAndInvoiceStates()
    {
        using var db = TempFirebirdDb.Create();
        int artId = db.SeedArticle("Belt Part", 50m, 50m, 100m, 100m);
        int cUnpaid = db.SeedClient("Unpaid Client");
        int cPartial = db.SeedClient("Partial Client");
        int cSettled = db.SeedClient("Settled Client");
        int cEmpty = db.SeedClient("Idle Client");

        db.ExecuteSale("INV-U1", cUnpaid, 1, new[] { new SaleLineInput(artId, 5m, "Pcs", 100m) }, 0m, 0m);
        db.ExecuteSale("INV-P1", cPartial, 1, new[] { new SaleLineInput(artId, 4m, "Pcs", 100m) }, 0m, 0m);
        db.ExecuteSale("INV-P2", cPartial, 1, new[] { new SaleLineInput(artId, 6m, "Pcs", 100m) }, 0m, 550m);
        db.ExecuteSale("INV-S1", cSettled, 1, new[] { new SaleLineInput(artId, 3m, "Pcs", 100m) }, 0m, 300m);

        var openMap = await PaymentStatusService.ComputeInvoicePaymentMapAsync(false, new[] { cUnpaid, cPartial, cSettled, cEmpty }, db.QueryAsync);

        var u1 = PaymentStatusService.ResolveInvoicePaymentInfo("INV-U1", cUnpaid, 500m, 1, null, openMap);
        Assert.Equal(InvoicePaymentState.Unpaid, u1.State);
        Assert.Equal(0m, u1.Paid);
        Assert.Equal(500m, u1.Remaining);

        var p1 = PaymentStatusService.ResolveInvoicePaymentInfo("INV-P1", cPartial, 400m, 1, null, openMap);
        Assert.Equal(InvoicePaymentState.Paid, p1.State);
        Assert.Equal(400m, p1.Paid);

        var p2 = PaymentStatusService.ResolveInvoicePaymentInfo("INV-P2", cPartial, 600m, 1, null, openMap);
        Assert.Equal(InvoicePaymentState.Partial, p2.State);
        Assert.Equal(150m, p2.Paid);
        Assert.Equal(450m, p2.Remaining);

        int settledCycle = db.Scalar<int>("SELECT COALESCE(CYCLE_ID,0) FROM VenteDetails WHERE N_Facture = 'INV-S1'");
        var s1 = PaymentStatusService.ResolveInvoicePaymentInfo("INV-S1", cSettled, 300m, 0, settledCycle, openMap);
        Assert.Equal(InvoicePaymentState.Paid, s1.State);
        Assert.Contains($"#{settledCycle}", s1.StatusLabel);

        var statuses = await PaymentStatusService.LoadPartyPaymentStatusesAsync(false, "", null, db.QueryAsync);
        Assert.Equal(PartyAccountState.Unpaid, statuses.First(x => x.ID == cUnpaid).State);
        Assert.Equal(PartyAccountState.Partial, statuses.First(x => x.ID == cPartial).State);
        var settledRow = statuses.First(x => x.ID == cSettled);
        Assert.Equal(PartyAccountState.Settled, settledRow.State);
        Assert.Equal(300m, settledRow.TotalHistoricalPaid);
        Assert.Equal(300m, settledRow.LastPaymentAmount);
        Assert.True(settledRow.LastPaymentDate.HasValue);
        Assert.True(settledRow.LastInvoiceDate.HasValue);
        Assert.True(settledRow.ClosedCycleCount >= 1);
        Assert.Equal(PartyAccountState.NoActivity, statuses.First(x => x.ID == cEmpty).State);
    }

    [Fact]
    public async System.Threading.Tasks.Task PaymentStatusService_SuppliersAndPaymentsJournal_FiltersAndComputesFifo()
    {
        using var db = TempFirebirdDb.Create();
        int sPartial = db.SeedSupplier("Atlas Auto Supply");
        int sSettled = db.SeedSupplier("Delta Parts Co");

        db.ExecutePurchase("ACH-SP-1", sPartial, 1, new[]
        {
            new PurchaseItem { Reference = "SP-R1", CodeBarres = "SP-C1", Designation = "Alternator", Unit = "Pcs", Qty = 2m, Price = 500m, PrixGros = 650m, PrixDetail = 800m }
        }, paidAmount: 400m);

        db.ExecutePurchase("ACH-SS-1", sSettled, 1, new[]
        {
            new PurchaseItem { Reference = "SS-R1", CodeBarres = "SS-C1", Designation = "Starter", Unit = "Pcs", Qty = 1m, Price = 600m, PrixGros = 750m, PrixDetail = 900m }
        }, paidAmount: 600m);

        var openMap = await PaymentStatusService.ComputeInvoicePaymentMapAsync(true, new[] { sPartial, sSettled }, db.QueryAsync);
        var spInfo = PaymentStatusService.ResolveInvoicePaymentInfo("ACH-SP-1", sPartial, 1000m, 1, null, openMap);
        Assert.Equal(InvoicePaymentState.Partial, spInfo.State);
        Assert.Equal(400m, spInfo.Paid);
        Assert.Equal(600m, spInfo.Remaining);

        var supRows = await PaymentStatusService.LoadPartyPaymentStatusesAsync(true, "", null, db.QueryAsync);
        Assert.Equal(PartyAccountState.Partial, supRows.First(x => x.ID == sPartial).State);
        Assert.Equal(PartyAccountState.Settled, supRows.First(x => x.ID == sSettled).State);

        var journal = await PaymentStatusService.LoadPaymentsJournalAsync(
            isSupplier: true,
            fromDate: DateTime.Today.AddDays(-1),
            toExclusive: DateTime.Today.AddDays(2),
            partyId: null,
            search: "Atlas",
            queryExecutor: db.QueryAsync);
        Assert.Single(journal);
        Assert.Equal(400m, journal[0].Amount);
        Assert.Equal("Atlas Auto Supply", journal[0].PartyName);
    }

    [Fact]
    public void AppSettings_EnableDiscount_DefaultsEnabledAndPersistsToggle()
    {
        using var db = TempFirebirdDb.Create();
        using var conn = db.OpenConnection();

        try
        {
            using var alter = new FbCommand("ALTER TABLE AppSettings ADD EnableDiscount SMALLINT DEFAULT 1", conn);
            alter.ExecuteNonQuery();
        }
        catch { /* Already present in template */ }

        using (var ensureRow = new FbCommand(
            "UPDATE OR INSERT INTO AppSettings (ID, ShopName) VALUES (1, 'Ditiria Test') MATCHING (ID)", conn))
        {
            ensureRow.ExecuteNonQuery();
        }

        // Null or 1 => enabled by default
        Assert.True(db.Scalar<int>("SELECT COALESCE(EnableDiscount, 1) FROM AppSettings WHERE ID = 1") != 0);

        using (var disableCmd = new FbCommand("UPDATE AppSettings SET EnableDiscount = 0 WHERE ID = 1", conn))
            disableCmd.ExecuteNonQuery();
        Assert.Equal(0, db.Scalar<int>("SELECT EnableDiscount FROM AppSettings WHERE ID = 1"));

        using (var enableCmd = new FbCommand("UPDATE AppSettings SET EnableDiscount = 1 WHERE ID = 1", conn))
            enableCmd.ExecuteNonQuery();
        Assert.Equal(1, db.Scalar<int>("SELECT EnableDiscount FROM AppSettings WHERE ID = 1"));
    }

    [Theory]
    [InlineData(true, 15, 200, 170)]
    [InlineData(false, 15, 200, 200)]
    [InlineData(true, 0, 200, 200)]
    public void PosDiscountSetting_WhenDisabled_KeepsCatalogPriceWithoutSolde(
        bool discountEnabled,
        decimal soldePct,
        decimal catalogPrice,
        decimal expectedNetPrice)
    {
        decimal appliedPct = discountEnabled && PosSalesHelper.IsSoldeActive(soldePct, null) ? soldePct : 0m;
        decimal actualNet = PosSalesHelper.ComputeDiscountedUnitPrice(catalogPrice, appliedPct);
        Assert.Equal(expectedNetPrice, actualNet);
    }
}
