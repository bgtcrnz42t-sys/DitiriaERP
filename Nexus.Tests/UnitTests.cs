using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Nexus.Helpers;
using Nexus.Models;
using Nexus.Reports;
using Nexus.Services;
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
}
