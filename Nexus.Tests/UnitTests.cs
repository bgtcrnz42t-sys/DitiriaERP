using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Dlm.Helpers;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Models;
using Nexus.Reports;
using Nexus.Services;
using Nexus.Views;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Xunit;
using ZXing;
using ZXing.Common;

namespace Nexus.Tests;

public class HelperAndFormattingTests
{
    [Theory]
    [InlineData("pcs", true)]
    [InlineData("Pièce", true)]
    [InlineData("Carton", true)]
    [InlineData("kg", false)]
    [InlineData("Litre", false)]
    [InlineData("mètre", false)]
    public void IsPieceUnit_DetectsPieceVsMeasurableUnits(string unit, bool expected)
    {
        Assert.Equal(expected, UnitHelper.IsPieceUnit(unit));
    }

    [Theory]
    [InlineData("5*123456", 5, "123456")]
    [InlineData("cable*3", 3, "cable")]
    [InlineData("2.5*cable", 2.5, "cable")]
    [InlineData("plain search", 1, "plain search")]
    [InlineData("0*item", 1, "0*item")]
    public void ParseMultiplierQuery_ParsesQuantityAndQuery(string raw, decimal expectedQty, string expectedQuery)
    {
        var (multiplier, query) = SupplierOrderKeyboardHelper.ParseMultiplierQuery(raw);
        Assert.Equal(expectedQty, multiplier);
        Assert.Equal(expectedQuery, query);
    }

    [Theory]
    [InlineData("0555123456", "213555123456")]
    [InlineData("555123456", "213555123456")]
    [InlineData("+213 555 12 34 56", "213555123456")]
    [InlineData("00213555123456", "00213555123456")]
    [InlineData("", "")]
    public void FormatPhoneNumber_NormalizesAlgerianAndInternationalNumbers(string raw, string expected)
    {
        Assert.Equal(expected, InvoiceDeliveryService.FormatPhoneNumber(raw));
    }

    [Fact]
    public void FormatSupplierOrderTemplate_ReplacesPlaceholders()
    {
        var shop = new ShopInfo { Name = "Nexus Store", Phone = "0550001122" };
        string result = InvoiceDeliveryService.FormatSupplierOrderTemplate(
            "Order {order_no} for {fournisseur}: {items_count} items, {total} DA - {shop}",
            "Alpha Supply",
            "BC-0042",
            4,
            12500m,
            shop);

        Assert.Contains("BC-0042", result);
        Assert.Contains("Alpha Supply", result);
        Assert.Contains("4", result);
        Assert.Contains("Nexus Store", result);
    }
}

public class SecurityAndQrTests
{
    [Fact]
    public void PasswordHasher_VerifySucceedsOnMatchAndFailsOnMismatchOrMalformed()
    {
        string hash = PasswordHasher.Hash("StrongPass!2026");

        Assert.Contains(":", hash);
        Assert.True(PasswordHasher.Verify("StrongPass!2026", hash));
        Assert.False(PasswordHasher.Verify("WrongPass", hash));
        Assert.False(PasswordHasher.Verify("StrongPass!2026", "not-a-valid-hash"));
    }

    [Fact]
    public void EncryptionService_RoundTripsWithDefaultAndCustomKeys()
    {
        const string secret = "SELECT * FROM Stock WHERE ID_Article = 42";

        string cipherDefault = EncryptionService.Encrypt(secret);
        Assert.NotEqual(secret, cipherDefault);
        Assert.Equal(secret, EncryptionService.Decrypt(cipherDefault));

        string cipherCustom = EncryptionService.Encrypt(secret, "TEST-MOBILE-SECRET-KEY");
        Assert.Equal(secret, EncryptionService.Decrypt(cipherCustom, "TEST-MOBILE-SECRET-KEY"));
        Assert.Null(EncryptionService.Decrypt(cipherCustom, "WRONG-KEY"));
        Assert.Null(EncryptionService.Decrypt("invalid-base64"));
    }

    [Fact]
    public void QrCodeService_GeneratesValidDecodablePngAndBitmap()
    {
        const string url = "https://192.168.1.50:5001/api/mobile/connect?key=TEST1234";

        byte[] png = QrCodeService.GenerateQrCodePng(url, 10);
        Assert.True(png.Length > 100);
        Assert.Equal((byte)0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);

        using var ms = new MemoryStream(png);
        using var bmp = new Bitmap(ms);
        Assert.InRange(bmp.Width, 160, 1200);
        Assert.Equal(bmp.Width, bmp.Height);

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] pixels = new byte[Math.Abs(data.Stride) * bmp.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            var source = new RGBLuminanceSource(pixels, bmp.Width, bmp.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
            var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
            var decoded = reader.Decode(source);
            Assert.NotNull(decoded);
            Assert.Equal(url, decoded!.Text);
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        using var directBitmap = QrCodeService.GenerateQrCode("https://example.com", 200);
        Assert.Equal(200, directBitmap.Width);
        Assert.Equal(200, directBitmap.Height);
    }
}

public class BackupAndDatabaseTests
{
    [Fact]
    public void IsRawFirebirdDatabaseFile_DetectsFdbHeaderVsGbakAndMissingFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "NexusTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string fdbMock = Path.Combine(tempDir, "legacy.fbk");
            byte[] fdbHeader = { 0x01, 0x00, 0x00, 0x00, 0x1B, 0x37, 0x04, 0x00, 0, 0, 0, 0, 0, 0, 0, 0 };
            File.WriteAllBytes(fdbMock, fdbHeader);
            Assert.True(BackupService.IsRawFirebirdDatabaseFile(fdbMock));

            string gbakMock = Path.Combine(tempDir, "real.fbk");
            byte[] gbakHeader = { 0x01, 0x05, 0x01, 0x00, 0x00, 0x00, 0x00, 0x04, 0x47, 0x42, 0x41, 0x4B, 0, 0, 0, 0 };
            File.WriteAllBytes(gbakMock, gbakHeader);
            Assert.False(BackupService.IsRawFirebirdDatabaseFile(gbakMock));

            string tooShort = Path.Combine(tempDir, "short.fbk");
            File.WriteAllBytes(tooShort, new byte[] { 0x01, 0x00, 0x00 });
            Assert.False(BackupService.IsRawFirebirdDatabaseFile(tooShort));

            Assert.False(BackupService.IsRawFirebirdDatabaseFile(Path.Combine(tempDir, "missing.fbk")));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExecuteTransaction_EmptyCommands_DoesNotOpenConnection()
    {
        var ex = Record.Exception(() => DatabaseService.ExecuteTransaction(Array.Empty<string>()));
        Assert.Null(ex);
    }

    [Fact]
    public async Task CreateAndRestoreBackup_TwoPhaseAtomicSwap_ReplacesLiveDbWithActivePoolConnection()
    {
        using var ctx = TempServicesDb.Create();
        ctx.ExecuteNonQuery("INSERT INTO APPSETTINGS (ID, SHOPNAME) VALUES (1, 'ORIGINAL_SHOP')");

        // Seed 2 existing safety backups to verify rotation keeps at most 2 after restore creates a 3rd.
        File.WriteAllText(ctx.DbPath + ".pre_restore_20260101_000001.bak", "old1");
        File.WriteAllText(ctx.DbPath + ".pre_restore_20260101_000002.bak", "old2");

        string fbkPath = Path.Combine(ctx.TempDir, "test_backup.fbk");
        var backupProgress = new List<string>();
        await BackupService.CreateBackupAsync(fbkPath, ctx.ConnectionString, new Progress<string>(m => backupProgress.Add(m)));
        Assert.True(File.Exists(fbkPath));
        Assert.True(new FileInfo(fbkPath).Length > 0);
        Assert.False(BackupService.IsMaintenanceInProgress);

        // Mutate live DB after backup and keep an open pooled connection to simulate Firebird/client locks.
        ctx.ExecuteNonQuery("UPDATE APPSETTINGS SET SHOPNAME = 'MODIFIED_AFTER_BACKUP' WHERE ID = 1");
        using var heldConnection = new FbConnection(ctx.ConnectionString);
        heldConnection.Open();

        var restoreProgress = new List<string>();
        bool beforeSwapInvoked = false;
        bool maintenanceDuringSwap = false;

        await BackupService.RestoreBackupAsync(
            fbkPath,
            ctx.ConnectionString,
            new Progress<string>(m => restoreProgress.Add(m)),
            beforeSwapAsync: () =>
            {
                beforeSwapInvoked = true;
                maintenanceDuringSwap = BackupService.IsMaintenanceInProgress;
                return Task.CompletedTask;
            });

        Assert.True(beforeSwapInvoked);
        Assert.True(maintenanceDuringSwap);
        Assert.False(BackupService.IsMaintenanceInProgress);
        Assert.Equal("ORIGINAL_SHOP", ctx.QueryScalarString("SELECT SHOPNAME FROM APPSETTINGS WHERE ID = 1"));

        var remainingBackups = Directory.GetFiles(ctx.TempDir, Path.GetFileName(ctx.DbPath) + ".pre_restore_*.bak");
        Assert.True(remainingBackups.Length <= 2, $"Expected at most 2 safety backups retained, found {remainingBackups.Length}");
        Assert.Empty(Directory.GetFiles(ctx.TempDir, "*.restoring_*.fdb"));
    }

    [Fact]
    public async Task RestoreBackup_CorruptArchive_PreservesLiveDbAndSkipsServiceShutdown()
    {
        using var ctx = TempServicesDb.Create();
        ctx.ExecuteNonQuery("INSERT INTO APPSETTINGS (ID, SHOPNAME) VALUES (1, 'SAFE_LIVE_DATA')");

        string corruptFbk = Path.Combine(ctx.TempDir, "corrupt.fbk");
        byte[] gbakFakePayload = { 0x01, 0x05, 0x01, 0x00, 0x47, 0x42, 0x41, 0x4B, 0xDE, 0xAD, 0xBE, 0xEF };
        File.WriteAllBytes(corruptFbk, gbakFakePayload);

        bool beforeSwapInvoked = false;
        await Assert.ThrowsAnyAsync<Exception>(() => BackupService.RestoreBackupAsync(
            corruptFbk,
            ctx.ConnectionString,
            beforeSwapAsync: () =>
            {
                beforeSwapInvoked = true;
                return Task.CompletedTask;
            }));

        Assert.False(beforeSwapInvoked);
        Assert.False(BackupService.IsMaintenanceInProgress);
        Assert.Empty(Directory.GetFiles(ctx.TempDir, "*.restoring_*.fdb"));
        Assert.Equal("SAFE_LIVE_DATA", ctx.QueryScalarString("SELECT SHOPNAME FROM APPSETTINGS WHERE ID = 1"));
    }

    private sealed class TempServicesDb : IDisposable
    {
        public string TempDir { get; }
        public string DbPath { get; }
        public string ConnectionString { get; }

        private TempServicesDb(string tempDir, string dbPath, string connectionString)
        {
            TempDir = tempDir;
            DbPath = dbPath;
            ConnectionString = connectionString;
        }

        public static TempServicesDb Create()
        {
            string? templatePath = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "FBirdDB", "DitiriaDB.fdb"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "geardlm", "FBirdDB", "DitiriaDB.fdb")),
                @"c:\D\myproject\geardlm\geardlm\FBirdDB\DitiriaDB.fdb"
            }.FirstOrDefault(File.Exists);

            if (templatePath == null)
                throw new FileNotFoundException("Could not locate template DitiriaDB.fdb for backup/restore tests.");

            string tempDir = Path.Combine(Path.GetTempPath(), $"NexusBackupTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            string dbPath = Path.Combine(tempDir, "DitiriaDB.fdb");
            File.Copy(templatePath, dbPath, overwrite: true);

            string connStr =
                $"Database={dbPath};DataSource=localhost;Port=3050;User=SYSDBA;Password={FirstRunService.DefaultSysdbaPassword};Charset=UTF8;ServerType=0;Pooling=true;";
            return new TempServicesDb(tempDir, dbPath, connStr);
        }

        public void ExecuteNonQuery(string sql)
        {
            using var conn = new FbConnection(ConnectionString);
            conn.Open();
            using var cmd = new FbCommand(sql, conn);
            cmd.ExecuteNonQuery();
        }

        public string? QueryScalarString(string sql)
        {
            using var conn = new FbConnection($"Database={DbPath};DataSource=localhost;Port=3050;User=SYSDBA;Password={FirstRunService.DefaultSysdbaPassword};Charset=UTF8;ServerType=0;Pooling=false;");
            conn.Open();
            using var cmd = new FbCommand(sql, conn);
            return cmd.ExecuteScalar()?.ToString();
        }

        public void Dispose()
        {
            try { FbConnection.ClearAllPools(); } catch { }
            try { Directory.Delete(TempDir, recursive: true); } catch { }
        }
    }
}

public class RpcSqlGuardTests
{
    [Theory]
    [InlineData("SELECT ID_Article, Designation, Quant FROM Stock ORDER BY Designation")]
    [InlineData("INSERT INTO VentesG (UserID, N_Facture, ID_Article, Quant, Prix_Gros) VALUES (@u, @f, @a, @q, @p)")]
    [InlineData("UPDATE Stock SET Quant = Quant - @q WHERE ID_Article = @id")]
    [InlineData("SELECT 1 FROM RDB$DATABASE")]
    [InlineData("SELECT * FROM Stock WHERE Designation = 'Test -- semi; item'")]
    [InlineData("SELECT ShopName, ShopPhone FROM AppSettings;")]
    [InlineData("WITH TopStock AS (SELECT FIRST 10 ID_Article FROM Stock) SELECT * FROM TopStock")]
    public void Validate_AllowsLegitimateMobileQueriesAndLiterals(string sql)
    {
        var res = RpcSqlGuard.Validate(sql);
        Assert.True(res.IsAllowed, $"Expected allowed for: {sql} (Reason: {res.Reason})");
    }

    [Theory]
    [InlineData("DROP TABLE Stock")]
    [InlineData("ALTER TABLE Users ADD Hack INT")]
    [InlineData("EXECUTE BLOCK AS BEGIN DELETE FROM Stock; END")]
    [InlineData("SELECT * FROM Stock; DELETE FROM Clients")]
    [InlineData("SELECT * FROM Stock -- comment bypass")]
    [InlineData("SELECT * FROM Stock /* block */")]
    [InlineData("SELECT RDB$RELATION_NAME FROM RDB$RELATIONS")]
    [InlineData("SELECT * FROM MON$STATEMENTS")]
    [InlineData("SELECT Username, PasswordHash FROM Users")]
    [InlineData("SELECT MobileSecret, GeminiApiKey FROM AppSettings")]
    [InlineData("SELECT * FROM Users")]
    [InlineData("SELECT * FROM AppSettings")]
    [InlineData("UPDATE Users SET PasswordHash = 'x' WHERE UserID = 1")]
    [InlineData("DELETE FROM MobileDevices WHERE DeviceID = 'abc'")]
    [InlineData("UPDATE AppSettings SET ShopName = 'Hacked'")]
    [InlineData("SELECT 'unterminated string")]
    public void Validate_BlocksMaliciousOrRestrictedQueries(string sql)
    {
        var res = RpcSqlGuard.Validate(sql);
        Assert.False(res.IsAllowed, $"Expected blocked for: {sql}");
    }
}

public class DomainServicesTests
{
    [Fact]
    public void PurchaseService_ComputeInvoiceDiff_DetectsAddedRemovedChangedAndUnchanged()
    {
        var origA = new PurchaseItem { Reference = "REF-A", Designation = "Bolt", Qty = 10, Price = 50m, Unit = "Pcs" };
        var origB = new PurchaseItem { Reference = "REF-B", Designation = "Nut", Qty = 20, Price = 10m, Unit = "Pcs" };
        var origC = new PurchaseItem { Reference = "REF-C", Designation = "Washer", Qty = 5, Price = 5m, Unit = "Pcs" };

        var originals = PurchaseService.CloneItems(new[] { origA, origB, origC });

        var currentA = new PurchaseItem { Reference = "REF-A", Designation = "Bolt", Qty = 10, Price = 50m, Unit = "Pcs" }; // unchanged
        var currentB = new PurchaseItem { Reference = "REF-B", Designation = "Nut", Qty = 25, Price = 10m, Unit = "Pcs" }; // changed Qty
        var currentD = new PurchaseItem { Reference = "REF-D", Designation = "Oil", Qty = 2, Price = 1000m, Unit = "L" }; // added

        var diff = PurchaseService.ComputeInvoiceDiff(originals, new[] { currentA, currentB, currentD });

        Assert.Single(diff.Added);
        Assert.Equal("REF-D", diff.Added[0].Reference);

        Assert.Single(diff.Removed);
        Assert.Equal("REF-C", diff.Removed[0].Reference);

        Assert.Single(diff.Changed);
        Assert.Equal("REF-B", diff.Changed[0].Reference);
        Assert.Equal(25m, diff.Changed[0].Qty);
    }

    [Fact]
    public void DependencyDownloadService_UrlsAndFileNames_AreValid()
    {
        Assert.StartsWith("https://", DependencyDownloadService.FirebirdDownloadUrl);
        Assert.StartsWith("https://", DependencyDownloadService.RustDeskDownloadUrl);

        Assert.EndsWith(DependencyDownloadService.FirebirdFileName, DependencyDownloadService.FirebirdDownloadUrl);
        Assert.EndsWith(DependencyDownloadService.RustDeskFileName, DependencyDownloadService.RustDeskDownloadUrl);

        Assert.False(string.IsNullOrWhiteSpace(DependencyDownloadService.GetPrerequisitesDirectory()));
        Assert.EndsWith("Firebird-5.0.4.1812-0-windows-x64.exe", DependencyDownloadService.GetFirebirdInstallerPath());
        Assert.EndsWith(".exe", DependencyDownloadService.GetRustDeskPath());
    }

    [Fact]
    public void DownloadProgressReport_FormattedProgress_FormatsAccurately()
    {
        var report = new DownloadProgressReport(
            BytesReceived: 10485760, // 10 MB
            TotalBytesToReceive: 20971520, // 20 MB
            ProgressPercentage: 50.0,
            FormattedStatus: "Testing",
            SpeedBytesPerSec: 1048576 // 1 MB/s
        );

        Assert.Equal("50% (10.0 MB / 20.0 MB)", report.FormattedProgress);
    }

    [Fact]
    public void IntegrityGuard_VerifyStrongName_MatchesExpectedToken()
    {
        Assert.True(IntegrityGuard.VerifyStrongName());
    }

    [Fact]
    public void IntegrityGuard_VerifyNativeCrypto_Succeeds()
    {
        Assert.True(IntegrityGuard.VerifyNativeCrypto());
    }

    [Fact]
    public async Task ProcessCloudRequestAsync_HealthCheck_ReturnsOk()
    {
        var (status, json) = await ApiHostService.ProcessCloudRequestAsync("/api/health", "GET", "", "");
        Assert.Equal(200, status);
        Assert.Contains("OK", json);
    }

    [Fact]
    public async Task ProcessCloudRequestAsync_InvalidKey_Returns401()
    {
        var (status, json) = await ApiHostService.ProcessCloudRequestAsync("/api/mobile/connect", "GET", "", "?key=WRONG_KEY");
        Assert.Equal(401, status);
        Assert.Contains("Invalid key", json);
    }

    [Fact]
    public async Task ProcessCloudRequestAsync_MissingBarcode_Returns400()
    {
        var (status, json) = await ApiHostService.ProcessCloudRequestAsync("/api/scanner/scan", "POST", "{}", "");
        Assert.Equal(400, status);
        Assert.Contains("Missing barcode", json);
    }

    [Fact]
    public void QrCodeService_GenerateSecureQrUrl_CloudMode_ContainsShopIdAndGateway()
    {
        var url = QrCodeService.GenerateSecureQrUrl(cloudMode: true, customGateway: "https://test.workers.dev");
        Assert.StartsWith("https://test.workers.dev/api/mobile/connect", url);
        Assert.Contains("shop=", url);
        Assert.Contains("key=", url);
    }

    [Fact]
    public void QrCodeService_GenerateUnifiedQrPayload_EmitsSingleV3Payload()
    {
        string json = QrCodeService.GenerateUnifiedQrPayload("LAN");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(3, root.GetProperty("v").GetInt32());
        Assert.StartsWith("https://", root.GetProperty("lan").GetString());
        Assert.True(root.TryGetProperty("cloud", out _));
        Assert.True(root.TryGetProperty("key", out _));
        Assert.Equal("LAN", root.GetProperty("mode").GetString());
    }
}

public class ShopRenameScannerAndReportTests
{
    [Fact]
    public void TailscaleBridge_SanitizeAndSuggestShopId_HandlesRealShopNamesAndFallbacks()
    {
        Assert.Equal("atelier-eclair-2026", TailscaleBridgeService.SanitizeShopId("  Atelier Éclair 2026! "));
        Assert.Equal("my-shop-dz", TailscaleBridgeService.SanitizeShopId("my__shop--dz"));
        Assert.Equal("custom-fallback", TailscaleBridgeService.SanitizeShopId("متجر النجاح", fallback: "custom-fallback"));
        Assert.Equal("atlas-auto-parts", TailscaleBridgeService.GetSuggestedShopId("Atlas Auto Parts"));
        Assert.True(TailscaleBridgeService.SanitizeShopId(new string('a', 100)).Length <= 63);
    }

    [Fact]
    public void PosSalesHelper_ScannerSearch_UsesDesignationOnlyForSuggestions()
    {
        string desgSql = PosSalesHelper.BuildScannerSearchPredicate(designationOnly: true);
        Assert.Contains("Designation", desgSql);
        Assert.DoesNotContain("Code_barres", desgSql);
        Assert.DoesNotContain("Reference", desgSql);

        var stock = new[]
        {
            new { Desg = "Cable USB-C 2m", Code = "61300011", Qty = 10m },
            new { Desg = "Huile Moteur 5W40", Code = "99990001", Qty = 0m },
            new { Desg = "Huile", Code = "88880002", Qty = 3m },
            new { Desg = "Produit Sans Rapport", Code = "Huile-Code", Qty = 5m }
        };

        var ranked = PosSalesHelper.RankDesignationCandidates(stock, "huile", x => x.Desg, x => x.Qty, limit: 10);
        Assert.Equal(2, ranked.Count);
        Assert.Equal("Huile", ranked[0].Desg);
        Assert.Equal("Huile Moteur 5W40", ranked[1].Desg);
    }

    [Fact]
    public void Reports_WithInlineRemise_GenerateValidPdfsAndInlineDetailsDisplay()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        foreach (string fontFile in new[] { "Tajawal-Regular.ttf", "Tajawal-Bold.ttf" })
        {
            string p = Path.Combine(AppContext.BaseDirectory, fontFile);
            if (File.Exists(p))
            {
                try { FontManager.RegisterFontFromFile(p); } catch { }
            }
        }

        var items = new List<WholesaleSaleItem>
        {
            new()
            {
                InvoiceNo = "FAC-100",
                Date = DateTime.Now,
                Client = "Client Test",
                Reference = "REF-1",
                CodeBarres = "6130001112223",
                Designation = "Article Remise",
                Qty = 2m,
                OriginalPrice = 2000m,
                DiscountPercent = 5m,
                Price = 1900m,
                Unit = "Pcs"
            },
            new()
            {
                InvoiceNo = "FAC-100",
                Date = DateTime.Now,
                Client = "Client Test",
                Reference = "REF-2",
                CodeBarres = "6130001112224",
                Designation = "Article Normal",
                Qty = 1m,
                OriginalPrice = 500m,
                DiscountPercent = 0m,
                Price = 500m,
                Unit = "Pcs"
            }
        };
        var shop = new ShopInfo { Name = "Ditiria Shop" };

        var a4Doc = new WholesaleSummaryReport(items, shop, () => "Facture", () => "#FAC-100", isInvoiceMode: true);
        byte[] a4Pdf = a4Doc.GeneratePdf();
        Assert.True(a4Pdf.Length > 500);
        Assert.Equal((byte)'%', a4Pdf[0]);
        Assert.Equal((byte)'P', a4Pdf[1]);
        Assert.Equal((byte)'D', a4Pdf[2]);
        Assert.Equal((byte)'F', a4Pdf[3]);

        var ticketDoc = new ThermalTicketReport(items, shop, () => "Ticket", () => "#FAC-100");
        byte[] ticketPdf = ticketDoc.GeneratePdf();
        Assert.True(ticketPdf.Length > 500);
        Assert.Equal((byte)'%', ticketPdf[0]);

        var discountedRow = new InvoiceDetailsDialog.InvoiceItem { Price = 1900m, DiscountPercent = 5m, Qty = 2m };
        var normalRow = new InvoiceDetailsDialog.InvoiceItem { Price = 500m, DiscountPercent = 0m, Qty = 1m };
        Assert.Equal("(5%)", discountedRow.DiscountInline);
        Assert.Equal(Visibility.Visible, discountedRow.DiscountInlineVisibility);
        Assert.Equal("", normalRow.DiscountInline);
        Assert.Equal(Visibility.Collapsed, normalRow.DiscountInlineVisibility);
    }

    [Fact]
    public void DeviceAuthCache_CachesLookup_DebouncesActivity_AndInvalidatesOnRevoke()
    {
        string devId = "test-dev-" + Guid.NewGuid().ToString("N");
        int dbLookups = 0;
        bool dbAuthorized = true;
        DateTime t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        bool Lookup(string _) { dbLookups++; return dbAuthorized; }

        try
        {
            Assert.True(ApiHostService.IsDeviceAuthorizedCached(devId, out bool flush1, Lookup, t0));
            Assert.True(flush1);
            Assert.Equal(1, dbLookups);

            // Second request 10s later hits cache and skips LastActivity DB write
            Assert.True(ApiHostService.IsDeviceAuthorizedCached(devId, out bool flush2, Lookup, t0.AddSeconds(10)));
            Assert.False(flush2);
            Assert.Equal(1, dbLookups);

            // Request after 65s refreshes cache & flushes LastActivity
            Assert.True(ApiHostService.IsDeviceAuthorizedCached(devId, out bool flush3, Lookup, t0.AddSeconds(65)));
            Assert.True(flush3);
            Assert.Equal(2, dbLookups);

            // Revocation + explicit invalidation immediately blocks device before TTL expires
            dbAuthorized = false;
            ApiHostService.InvalidateDeviceAuthCache(devId);
            Assert.False(ApiHostService.IsDeviceAuthorizedCached(devId, out bool flush4, Lookup, t0.AddSeconds(70)));
            Assert.False(flush4);
            Assert.Equal(3, dbLookups);
        }
        finally
        {
            ApiHostService.InvalidateDeviceAuthCache(devId);
        }
    }

    [Fact]
    public void PrintSettingsAndThermalTicket_PreserveDesktopParityFields_AndRender76mmWithTva()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var orig = new DatabaseService.PrintSettings
        {
            PrintType = "Ticket",
            TicketWidth = 215f,
            ShowDebtSummary = true,
            ThermalPrinterIp = "192.168.1.250",
            ThermalPrinterPort = "9100",
            OperationShowPriceHtColumn = true,
            OperationShowTvaRateColumn = true,
            OperationSaleTotalTtc = true
        };

        string json = JsonSerializer.Serialize(orig);
        var roundtrip = JsonSerializer.Deserialize<DatabaseService.PrintSettings>(json);

        Assert.NotNull(roundtrip);
        Assert.Equal("192.168.1.250", roundtrip!.ThermalPrinterIp);
        Assert.Equal("9100", roundtrip.ThermalPrinterPort);
        Assert.True(roundtrip.ShowDebtSummary);
        Assert.Equal(215f, roundtrip.TicketWidth);

        var items = new List<WholesaleSaleItem>
        {
            new()
            {
                InvoiceNo = "T-76",
                Date = DateTime.Now,
                Client = "Test Client",
                Reference = "REF-76",
                Designation = "Article TVA",
                Qty = 2m,
                Price = 1190m,
                OriginalPrice = 1190m,
                TvaRate = 19m,
                Unit = "Pcs"
            }
        };
        var doc = new ThermalTicketReport(
            items,
            new ShopInfo { Name = "Ditiria 76" },
            () => "Ticket",
            () => "#T-76",
            pageWidth: 215f)
        {
            ShowDebtSummary = true,
            ShowPriceHtColumn = true,
            ShowTvaRateColumn = true,
            SaleTotalTtc = true
        };

        byte[] pdf = doc.GeneratePdf();
        Assert.True(pdf.Length > 500);
        Assert.Equal((byte)'%', pdf[0]);
    }

    [Fact]
    public void LicenseService_FormatDitiriaHwid_ReplacesLegacyNexusPrefix()
    {
        Assert.Equal("DITIRIA-532D3C29A4CA97ED", LicenseService.FormatDitiriaHwid("NEXUS-532D3C29A4CA97ED"));
        Assert.Equal("DITIRIA-532D3C29A4CA97ED", LicenseService.FormatDitiriaHwid("nexus-532D3C29A4CA97ED"));
        Assert.Equal("DITIRIA-ABCDEF0123456789", LicenseService.FormatDitiriaHwid("DITIRIA-ABCDEF0123456789"));
        Assert.Equal("DITIRIA-ABCDEF0123456789", LicenseService.FormatDitiriaHwid("  ABCDEF0123456789  "));
        Assert.Equal("DITIRIA-UNKNOWN", LicenseService.FormatDitiriaHwid(""));
        Assert.StartsWith("DITIRIA-", LicenseService.HWID, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_FormatWindowTitle_ShowsVersionAndSuppressesLegacyNexus()
    {
        Assert.Equal("Ditiria Soft v26.12.6", MainWindow.FormatWindowTitle(null, "26.12.6"));
        Assert.Equal("Ditiria Soft v26.12.6", MainWindow.FormatWindowTitle("Nexus", "26.12.6"));
        Assert.Equal("Ditiria Soft v26.12.6", MainWindow.FormatWindowTitle("Nexus Soft", "26.12.6"));
        Assert.Equal("Ditiria Soft v26.12.6 - Boutique Atlas", MainWindow.FormatWindowTitle("Boutique Atlas", "26.12.6"));
    }

    [Fact]
    public void SalesService_ComputeSoldeImpactPreview_ComputesCountSampleAndBelowCost()
    {
        var samples = new[]
        {
            new SoldePriceSample("Article A", 2500m, 1800m),
            new SoldePriceSample("Article B", 1000m, 850m),
            new SoldePriceSample("Article C", 1200m, 600m)
        };

        var preview = SalesService.ComputeSoldeImpactPreview(samples, 20m);
        Assert.Equal(3, preview.TotalCount);
        Assert.Equal(1, preview.BelowCostCount); // Article B: 1000 * 0.8 = 800 < 850
        Assert.Equal("Article A", preview.SampleName);
        Assert.Equal(2500m, preview.SamplePrice);
        Assert.Equal(2000m, preview.SampleSoldePrice);

        var (sql, parms) = SalesService.BuildBulkSoldeSql(
            SoldeScope.SelectedIds,
            null,
            new[] { 10, 20, 30 },
            25m,
            new DateTime(2026, 12, 31));
        Assert.Contains("WHERE ID_Article IN (@id0,@id1,@id2)", sql);
        Assert.Equal(5, parms.Length);
    }

    [Fact]
    public void SalesService_FilterExpiringArticleIds_RespectsCustomDaysQuantAndIncludeExpired()
    {
        var today = new DateTime(2026, 12, 6);
        var candidates = new[]
        {
            new ExpiringStockCandidate(1, 5m, today.AddDays(-2)),  // already expired
            new ExpiringStockCandidate(2, 10m, today),             // expires today
            new ExpiringStockCandidate(3, 8m, today.AddDays(20)),  // exact 20-day cutoff
            new ExpiringStockCandidate(4, 4m, today.AddDays(21)),  // outside 20-day window
            new ExpiringStockCandidate(5, 0m, today.AddDays(5)),   // out of stock -> ignored
            new ExpiringStockCandidate(6, 12m, null)               // no expiry date -> ignored
        };

        var excludingExpired = SalesService.FilterExpiringArticleIds(candidates, withinDays: 20, includeExpired: false, asOfDate: today);
        Assert.Equal(new[] { 2, 3 }, excludingExpired);

        var includingExpired = SalesService.FilterExpiringArticleIds(candidates, withinDays: 20, includeExpired: true, asOfDate: today);
        Assert.Equal(new[] { 1, 2, 3 }, includingExpired);
    }

    [Fact]
    public void SalesService_ResolvePricePreference_MatchesHiddenStockColumns()
    {
        var hiddenDetail = new Dictionary<string, bool> { ["Stock_PrixDetail"] = true };
        Assert.Equal(SoldePriceColumnPreference.WholesaleFirst, SalesService.ResolvePricePreference(hiddenDetail));
        Assert.Contains("NULLIF(Prix_Gros, 0)", SalesService.GetSalePriceSqlExpression(SoldePriceColumnPreference.WholesaleFirst));

        var hiddenGros = new Dictionary<string, bool> { ["Stock_PrixGros"] = true };
        Assert.Equal(SoldePriceColumnPreference.DetailFirst, SalesService.ResolvePricePreference(hiddenGros));
        Assert.Contains("NULLIF(Prix_Detail, 0)", SalesService.GetSalePriceSqlExpression(SoldePriceColumnPreference.DetailFirst));
    }

    [Theory]
    [InlineData("geardlm", "Views", "BulkSoldeDialog.xaml")]
    [InlineData("geardlm", "Views", "InventoryPage.xaml")]
    public void XamlViews_AllFontAwesomeIconKindsAreValid(string dir1, string dir2, string fileName)
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string xamlPath = Path.Combine(repoRoot, dir1, dir2, fileName);
        Assert.True(File.Exists(xamlPath), $"Missing {xamlPath}");

        string xaml = File.ReadAllText(xamlPath);
        var matches = System.Text.RegularExpressions.Regex.Matches(xaml, @"PackIconFontAwesome[^>]*?\bKind=""([^""]+)""");
        Assert.NotEmpty(matches);

        var invalid = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            string kind = m.Groups[1].Value;
            if (!Enum.TryParse<MahApps.Metro.IconPacks.PackIconFontAwesomeKind>(kind, ignoreCase: false, out _))
                invalid.Add(kind);
        }

        Assert.True(invalid.Count == 0, $"Invalid PackIconFontAwesomeKind values in {fileName}: " + string.Join(", ", invalid));
    }

    [Fact]
    public async Task DebounceSlot_RapidRunCancelRunCycle_DoesNotThrowAndRunsLatest()
    {
        using var slot = new DebounceSlot();
        var executed = new List<string>();

        Task t1 = slot.RunAsync(80, _ => { executed.Add("a"); return Task.CompletedTask; });
        slot.Cancel(); // simulates clearing search box to empty string
        Task t2 = slot.RunAsync(60, _ => { executed.Add("b"); return Task.CompletedTask; });
        Task t3 = slot.RunAsync(20, _ => { executed.Add("bc"); return Task.CompletedTask; });

        await Task.WhenAll(t1, t2, t3);
        Assert.Equal(new[] { "bc" }, executed);

        // Clearing again after completion and typing a new query must also succeed cleanly.
        slot.Cancel();
        await slot.RunAsync(10, _ => { executed.Add("d"); return Task.CompletedTask; });
        Assert.Equal(new[] { "bc", "d" }, executed);
    }

    [Fact]
    public async Task DebounceSlot_Dispose_CancelsPendingRunAndIgnoresSubsequentRuns()
    {
        var slot = new DebounceSlot();
        bool ran = false;

        Task pending = slot.RunAsync(500, _ => { ran = true; return Task.CompletedTask; });
        slot.Dispose();
        await slot.RunAsync(10, _ => { ran = true; return Task.CompletedTask; });
        slot.Cancel();
        slot.Dispose();

        await pending;
        Assert.False(ran);
    }

    [Fact]
    public void SalesService_ClassifySoldeStatus_HandlesAllStates()
    {
        var today = new DateTime(2026, 12, 7);
        Assert.Equal(SoldeStatus.None, SalesService.ClassifySoldeStatus(0m, null, today));
        Assert.Equal(SoldeStatus.Permanent, SalesService.ClassifySoldeStatus(15m, null, today));
        Assert.Equal(SoldeStatus.Expired, SalesService.ClassifySoldeStatus(15m, today.AddDays(-1), today));
        Assert.Equal(SoldeStatus.EndingSoon, SalesService.ClassifySoldeStatus(15m, today, today));
        Assert.Equal(SoldeStatus.EndingSoon, SalesService.ClassifySoldeStatus(15m, today.AddDays(3), today));
        Assert.Equal(SoldeStatus.Active, SalesService.ClassifySoldeStatus(15m, today.AddDays(4), today));
    }

    [Fact]
    public void SalesService_BuildStagedSoldeCommitBatches_GroupsAndNormalizesCorrectly()
    {
        var end = new DateTime(2026, 12, 20, 14, 30, 0);
        var lines = new[]
        {
            new StagedSoldeCommitLine(0, 10m, end),     // invalid ID -> ignored
            new StagedSoldeCommitLine(1, 20m, end),     // group A
            new StagedSoldeCommitLine(2, 10m, end),     // initially 10, overridden later below
            new StagedSoldeCommitLine(3, 20m, end),     // group A
            new StagedSoldeCommitLine(2, 15m, null),    // overrides #2 -> group B
            new StagedSoldeCommitLine(4, 0m, end),      // 0% clears endDate -> group C (0, null)
            new StagedSoldeCommitLine(5, 120m, null)    // clamps 120 -> 100 -> group D
        };

        var batches = SalesService.BuildStagedSoldeCommitBatches(lines);
        Assert.Equal(4, batches.Count);

        Assert.Equal(20m, batches[0].SoldePct);
        Assert.Equal(end.Date, batches[0].SoldeEnd);
        Assert.Equal(new[] { 1, 3 }, batches[0].ArticleIds);

        Assert.Equal(15m, batches[1].SoldePct);
        Assert.Null(batches[1].SoldeEnd);
        Assert.Equal(new[] { 2 }, batches[1].ArticleIds);

        Assert.Equal(0m, batches[2].SoldePct);
        Assert.Null(batches[2].SoldeEnd);
        Assert.Equal(new[] { 4 }, batches[2].ArticleIds);

        Assert.Equal(100m, batches[3].SoldePct);
        Assert.Null(batches[3].SoldeEnd);
        Assert.Equal(new[] { 5 }, batches[3].ArticleIds);
    }

    [Fact]
    public void SalesService_BuildClearExpiredSoldeSql_BuildsParameterizedExpiredOnlyUpdate()
    {
        var today = new DateTime(2026, 12, 7, 16, 0, 0);
        var (sql, parms) = SalesService.BuildClearExpiredSoldeSql(today);

        Assert.Contains("SOLDE_PCT = 0, SOLDE_END = NULL", sql);
        Assert.Contains("SOLDE_END < @today", sql);
        Assert.Single(parms);
        Assert.Equal("@today", parms[0].ParameterName);
        Assert.Equal(today.Date, parms[0].Value);
    }
}
