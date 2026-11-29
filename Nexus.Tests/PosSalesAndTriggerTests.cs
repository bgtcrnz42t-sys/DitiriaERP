using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dlm.Helpers;
using FirebirdSql.Data.FirebirdClient;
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

        public static TempFirebirdDb Create()
        {
            string? templatePath = ResolveTemplateDbPath();
            if (templatePath == null)
                throw new FileNotFoundException("Could not locate template NexusDB.fdb for isolated integration tests.");

            string tempPath = Path.Combine(Path.GetTempPath(), $"nx_pos_test_{Guid.NewGuid():N}.fdb");
            File.Copy(templatePath, tempPath, overwrite: true);

            string fbClient = @"C:\Program Files\Firebird\Firebird_5_0\fbclient.dll";
            string connStr = File.Exists(fbClient)
                ? $"Database={tempPath};User=SYSDBA;Password=;Charset=UTF8;ServerType=1;Pooling=false;ClientLibrary={fbClient};"
                : $"Database={tempPath};DataSource=localhost;User=SYSDBA;Password=;Charset=UTF8;ServerType=0;Pooling=false;";

            return new TempFirebirdDb(tempPath, connStr);
        }

        private static string? ResolveTemplateDbPath()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "FBirdDB", "NexusDB.fdb"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "geardlm", "FBirdDB", "NexusDB.fdb")),
                @"c:\D\myproject\geardlm\geardlm\FBirdDB\NexusDB.fdb"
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
            var (commands, paramsArray) = SalesService.BuildSaleTransaction(
                invoiceNumber, clientId, userId, lines, discount, paidAmount, paymentNotes);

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

        var bal = db.GetClientBalance(clientId);
        Assert.Equal((750m, 750m, 0m), bal);

        // Critical verification: CustomerPayments ran BEFORE VentesG, so TRG_VENTEDETAILS_SNAPSHOT_INS sees Montant_Paye = 750
        var detail = db.GetInvoiceDetail("FAC-CASH-001");
        Assert.Equal(750m, detail.Montant);
        Assert.Equal(0m, detail.AncienCredit);
        Assert.Equal(750m, detail.CreditApres);
        Assert.Equal(750m, detail.MontantPaye);
        Assert.Equal(0m, detail.MontantRestant);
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

        var balFinal = db.GetClientBalance(clientId);
        Assert.Equal((1500m, 1500m, 0m), balFinal);

        var fifoFinal = PosSalesHelper.ComputeFifoAllocations(
            new[]
            {
                new FifoInvoiceInput("FAC-F1", clientId, 1000m, 1),
                new FifoInvoiceInput("FAC-F2", clientId, 500m, 1)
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
        Assert.Equal((877m, 877m, 0m), bal);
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
}
