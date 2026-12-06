using Nexus.Resources;
using Nexus.Services;
using FirebirdSql.Data.FirebirdClient;
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus
{
    public static class DatabaseService
    {
        private const string ConnStringTemplate = "Database={0};DataSource={1};User={2};Password={3};Charset=UTF8;ServerType=0;Pooling=true;Connection Lifetime=300;";
        private static readonly string AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ditiria", "DitiriaData");
        public static string DataDir => AppDataDir;
        private static readonly string ConfigFile = Path.Combine(AppDataDir, "dbconfig.json");
        private static string _connServer = "";
        private static string _connDatabase = "";
        private static string _connUser = "";
        private static string _connPassword = "";
        private static string _rawConnStr = "";

        static DatabaseService()
        {
            try
            {
                if (File.Exists(ConfigFile))
                {
                    string content = File.ReadAllText(ConfigFile);

                    // محاولة فك التشفير أولاً
                    string? decrypted = TryDecrypt(content);
                    if (decrypted != null)
                    {
                        // إذا كان محتوى JSON (تنسيق جديد) → نقرأ الحقول
                        var fields = TryParseJson(decrypted);
                        if (fields != null)
                        {
                            _connServer = fields.Server ?? "";
                            _connDatabase = fields.Database ?? "";
                            _connUser = fields.User ?? "";
                            _connPassword = fields.Password ?? "";
                            _rawConnStr = fields.RawConnectionString ?? "";
                        }
                        else
                        {
                            // JSON فشل → نعتبر المحتوى نص سلسلة اتصال كاملة (تنسيق قديم)
                            ParseConnString(decrypted);
                        }
                    }
                    else
                    {
                        // فك التشفير فشل → نقرأ كنص سلسلة اتصال عادي (تنسيق قديم جداً)
                        ParseConnString(content);
                    }

                    // إبقاء القيم المحفوظة كما هي — LoginWindow تتعامل مع فشل الاتصال
                }
                else
                {
                    // First run: copy dbconfig.json from AppDir to AppData
                    TryMigrateConfigFromAppDir();
                }

                // Migrate any remaining legacy files from old locations
                MigrateLegacyFiles();

                // التحقق من وجود قاعدة فايربيرد — إذا وجدت والـ config يشير لقاعدة بيانات قديمة، نرحل تلقائياً
                string? fdbPath = GetFirebirdDbPath();
                if (fdbPath != null && NeedsMigration())
                {
                    _connServer = "";
                    _connDatabase = fdbPath;
                    _connUser = "SYSDBA";
                    _connPassword = "";
                    _rawConnStr = $"Database={fdbPath};User=SYSDBA;Password=;Charset=UTF8;ServerType=0;Pooling=true;Connection Lifetime=300;";
                    SaveConfig();
                }
            }
            catch
            {
                // ابقاء الحقول فارغة
            }
        }

        private static ConnConfig? TryParseJson(string json)
        {
            try { return JsonSerializer.Deserialize<ConnConfig>(json); }
            catch { return null; }
        }

        private static void ParseConnString(string connStr)
        {
            if (string.IsNullOrWhiteSpace(connStr)) return;
            try
            {
                var builder = new FbConnectionStringBuilder(connStr);
                _connServer = builder.DataSource ?? "";
                _connDatabase = builder.Database ?? "";
                _connUser = builder.UserID ?? "";
                _connPassword = builder.Password ?? "";
            }
            catch { }
        }

        private class ConnConfig
        {
            public string Server { get; set; } = "";
            public string Database { get; set; } = "";
            public string User { get; set; } = "";
            public string Password { get; set; } = "";
            public string RawConnectionString { get; set; } = "";
        }

        private static string? GetFirebirdDbPath()
        {
            string appDataDb = Path.Combine(AppDataDir, "FBird DB", "DitiriaDB.fdb");

            // Already in AppData (post-first-run, updates)
            if (File.Exists(appDataDb))
                return appDataDb;

            // First run: copy from AppDir to AppData
            string[] appDirPaths =
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FBird DB", "DitiriaDB.fdb"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FBirdDB", "DitiriaDB.fdb"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DitiriaDB.fdb"),
                Path.Combine(Directory.GetCurrentDirectory(), "FBird DB", "DitiriaDB.fdb"),
            };

            string? source = appDirPaths.FirstOrDefault(File.Exists);

            // Fallback: development source directory
            if (source == null)
            {
                string? srcDir = TryGetSourceDirectory();
                if (srcDir != null)
                {
                    string srcPath = Path.Combine(srcDir, "FBird DB", "DitiriaDB.fdb");
                    if (!File.Exists(srcPath))
                        srcPath = Path.Combine(srcDir, "FBirdDB", "DitiriaDB.fdb");
                    if (File.Exists(srcPath))
                        source = srcPath;
                }
            }

            if (source != null)
            {
                string? targetDir = Path.GetDirectoryName(appDataDb);
                if (targetDir != null)
                {
                    Directory.CreateDirectory(targetDir);
                    File.Copy(source, appDataDb, overwrite: true);
                    return appDataDb;
                }
            }

            return null;
        }

        private static string? TryGetSourceDirectory()
        {
            try
            {
                var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                while (dir != null)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, "FBird DB")) ||
                        Directory.Exists(Path.Combine(dir.FullName, "FBirdDB")))
                        return dir.FullName;
                    if (dir.Parent == null) break;
                    dir = dir.Parent;
                }
            }
            catch { }
            return null;
        }

        private static bool NeedsMigration()
        {
            if (!string.IsNullOrEmpty(_rawConnStr))
            {
                try
                {
                    var b = new FbConnectionStringBuilder(_rawConnStr);
                    string db = b.Database ?? "";
                    return !db.EndsWith(".fdb", StringComparison.OrdinalIgnoreCase);
                }
                catch { return true; }
            }
            if (!string.IsNullOrEmpty(_connDatabase))
                return !_connDatabase.EndsWith(".fdb", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private static string? TryDecrypt(string text)
        {
            try { return Decrypt(text); }
            catch { return null; }
        }

        public static string? FirebirdDbPath
        {
            get
            {
                return GetFirebirdDbPath();
            }
        }

        public static string ConnStr
        {
            get
            {
                if (!string.IsNullOrEmpty(_rawConnStr))
                    return _rawConnStr;

                if (!string.IsNullOrEmpty(_connServer))
                {
                    string user = string.IsNullOrEmpty(_connUser) ? "SYSDBA" : _connUser;
                    string pass = _connPassword;
                    return string.Format(ConnStringTemplate, _connDatabase, _connServer, user, pass);
                }

                return "";
            }
            set
            {
                try
                {
                    _rawConnStr = value ?? "";
                    var builder = new FbConnectionStringBuilder(value ?? "");
                    _connServer = builder.DataSource ?? "";
                    _connDatabase = builder.Database ?? "";
                    _connUser = builder.UserID ?? "";
                    _connPassword = builder.Password ?? "";
                    SaveConfig();
                }
                catch { }
            }
        }

        public static void SetConnectionFields(string server, string database, string user, string password)
        {
            _connServer = server ?? "";
            _connDatabase = database ?? "";
            _connUser = user ?? "";
            _connPassword = password ?? "";
            string u = string.IsNullOrEmpty(user) ? "SYSDBA" : user;
            string p = password ?? "";
            _rawConnStr = string.Format(ConnStringTemplate, _connDatabase, _connServer, u, p);
            SaveConfig();
        }

        private static void SaveConfig()
        {
            try
            {
                string json = JsonSerializer.Serialize(new ConnConfig
                {
                    Server = _connServer,
                    Database = _connDatabase,
                    User = _connUser,
                    Password = _connPassword,
                    RawConnectionString = _rawConnStr
                });
                string encrypted = Encrypt(json);
                File.WriteAllText(ConfigFile, encrypted);
            }
            catch { }
        }

        private static void TryMigrateConfigFromAppDir()
        {
            try
            {
                string appDirConfig = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dbconfig.json");
                if (!File.Exists(appDirConfig)) return;
                Directory.CreateDirectory(AppDataDir);
                if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
                File.Move(appDirConfig, ConfigFile);
                string content = File.ReadAllText(ConfigFile);
                string? decrypted = TryDecrypt(content);
                if (decrypted != null)
                {
                    var fields = TryParseJson(decrypted);
                    if (fields != null)
                    {
                        _connServer = fields.Server ?? "";
                        _connDatabase = fields.Database ?? "";
                        _connUser = fields.User ?? "";
                        _connPassword = fields.Password ?? "";
                        _rawConnStr = fields.RawConnectionString ?? "";
                    }
                    else { ParseConnString(decrypted); }
                }
                else { ParseConnString(content); }

                // Migrate other user data files from install dir to AppData
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                MigrateFile(Path.Combine(baseDir, "server_prefs.json"),
                            Path.Combine(AppDataDir, "server_prefs.json"));
                MigrateFile(Path.Combine(baseDir, "printsettings.json"),
                            Path.Combine(AppDataDir, "printsettings.json"));
            }
            catch { }
        }

        private static void MigrateFile(string source, string dest)
        {
            if (!File.Exists(source)) return;
            if (File.Exists(dest)) File.Delete(dest);
            string? dir = Path.GetDirectoryName(dest);
            if (dir != null) Directory.CreateDirectory(dir);
            File.Move(source, dest);
        }

        private static void MigrateLegacyFiles()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;

                // server_prefs.json from install dir → AppData
                MigrateFile(Path.Combine(baseDir, "server_prefs.json"),
                            Path.Combine(AppDataDir, "server_prefs.json"));

                // Clean up obsolete legacy file migration only if legacy printsettings.json still exists
                // (never create the legacy Nexus folder).
                string oldPrintDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Nexus");
                if (Directory.Exists(oldPrintDir))
                {
                    MigrateFile(Path.Combine(oldPrintDir, "printsettings.json"),
                                Path.Combine(AppDataDir, "printsettings.json"));
                }
            }
            catch { }
        }

        private static string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            byte[] data = Encoding.UTF8.GetBytes(plainText);
            byte[] encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        private static string Decrypt(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            byte[] encrypted = Convert.FromBase64String(encryptedBase64);
            byte[] data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }

        public static bool TestConnection() => TestConnection(ConnStr);
        public static bool TestConnection(string server, string db, string user, string pass)
        {
            string u = string.IsNullOrEmpty(user) ? "SYSDBA" : user;
            string p = pass ?? "";
            string cs = string.Format(ConnStringTemplate, db, server, u, p);
            return TestConnection(cs);
        }

        /// <summary>
        /// Ensures the Users table has the IsMainAdmin column that flags the
        /// main admin account (the account that opened the free trial).
        /// Idempotent — safe to call on every successful connection.
        /// </summary>
        public static void EnsureUserSchema()
        {
            if (string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "ALTER TABLE Users ADD IsMainAdmin SMALLINT DEFAULT 0";
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Column already exists (or schema locked) — ignore.
            }
        }
        public static void EnsureAchatCategoryColumn()
        {
            if (string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "ALTER TABLE Achats ADD Category VARCHAR(100) DEFAULT ''";
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Column already exists (or schema locked) — ignore.
            }
        }
        /// <summary>
        /// Ensures the purchase (Achats) table has the Stock_Min, TVA and expiry
        /// date columns. Idempotent — safe to call on every open.
        /// </summary>
        public static void EnsureAchatPurchaseColumns()
        {
            if (string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                ExecIgnore(conn, "ALTER TABLE Achats ADD STOCK_MIN NUMERIC(18,2)");
                ExecIgnore(conn, "ALTER TABLE Achats ADD TVA NUMERIC(18,2)");
                ExecIgnore(conn, "ALTER TABLE Achats ADD DATE_PEREMPTION DATE");
            }
            catch
            {
                // Schema locked or API failure — ignore.
            }
        }
        private static void ExecIgnore(FbConnection conn, string sql)
        {
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Column already exists — ignore.
            }
        }
        /// <summary>
        /// Ensures the ColumnVisibility table exists (stores per-column show/hide
        /// preferences configured by the system admin in Settings → General).
        /// Idempotent — safe to call on every successful connection.
        /// </summary>
        public static void EnsureColumnVisibilityTable()
        {
            if (string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"CREATE TABLE ColumnVisibility (
                    ColumnKey VARCHAR(100) NOT NULL PRIMARY KEY,
                    IsVisible SMALLINT DEFAULT 1,
                    CreatedAt TIMESTAMP DEFAULT CURRENT_TIMESTAMP)";
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Table already exists (or schema locked) — ignore.
            }
        }

        /// <summary>
        /// Ensures AppSettings has columns for credit ceiling policy and expiry alert days.
        /// Also ensures Stock table has DATE_PEREMPTION. Idempotent.
        /// </summary>
        private static volatile bool _alertColsEnsured;
        private static volatile bool _supplierColsEnsured;
        private static volatile bool _printColsEnsured;
        private static volatile bool _mobileDevicesTableEnsured;
        private static volatile bool _gmailColsEnsured;

        public static void EnsureAlertSettingsColumns()
        {
            if (_alertColsEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD CreditBlockPolicy SMALLINT DEFAULT 0");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD ExpiryAlertDays INTEGER DEFAULT 7");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD DebtReminderTemplate VARCHAR(1500)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD OwnerName VARCHAR(150)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD EnableDiscount SMALLINT DEFAULT 1");
                ExecIgnore(conn, "ALTER TABLE Stock ADD DATE_PEREMPTION DATE");
                _alertColsEnsured = true;
            }
            catch
            {
                // Schema locked or columns already exist - ignore.
            }
        }

        private static bool? _cachedDiscountEnabled;

        /// <summary>Invalidates the cached EnableDiscount flag after Finance settings change.</summary>
        public static void InvalidateDiscountEnabledCache() => _cachedDiscountEnabled = null;

        /// <summary>Returns whether per-item % discounts and Solde promotions are enabled globally in Finance settings.</summary>
        public static async Task<bool> IsDiscountEnabledAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _cachedDiscountEnabled.HasValue)
                return _cachedDiscountEnabled.Value;

            try
            {
                EnsureAlertSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 EnableDiscount FROM AppSettings ORDER BY ID");
                if (dt.Rows.Count > 0 && dt.Columns.Contains("EnableDiscount") && dt.Rows[0]["EnableDiscount"] != DBNull.Value)
                {
                    bool enabled = Convert.ToInt32(dt.Rows[0]["EnableDiscount"]) != 0;
                    _cachedDiscountEnabled = enabled;
                    return enabled;
                }
            }
            catch { }

            _cachedDiscountEnabled = true;
            return true;
        }

        /// <summary>
        /// Ensures AppSettings has columns for supplier message templates, and Fournisseurs has Email.
        /// </summary>
        public static void EnsureSupplierSettingsColumns()
        {
            if (_supplierColsEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD SupplierOrderTemplate VARCHAR(2000)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD SupplierStatementTemplate VARCHAR(2000)");
                ExecIgnore(conn, "ALTER TABLE Fournisseurs ADD Email VARCHAR(150)");
                _supplierColsEnsured = true;
            }
            catch { }
        }

        /// <summary>
        /// Ensures AppSettings has PrintSettingsJson column for centralized print/report settings across Desktop & Mobile. Idempotent.
        /// </summary>
        public static void EnsurePrintSettingsColumn()
        {
            if (_printColsEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD PrintSettingsJson BLOB SUB_TYPE TEXT");
                _printColsEnsured = true;
            }
            catch { }
        }

        /// <summary>
        /// Ensures MobileDevices table exists for remote mobile pairing, status, and device revocation.
        /// Idempotent.
        /// </summary>
        public static void EnsureMobileDevicesTable()
        {
            if (_mobileDevicesTableEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"CREATE TABLE MobileDevices (
                    DeviceID VARCHAR(100) NOT NULL PRIMARY KEY,
                    DeviceName VARCHAR(150),
                    IpAddress VARCHAR(64),
                    ConnectedAt TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                    LastActivity TIMESTAMP,
                    IsAuthorized SMALLINT DEFAULT 1
                )";
                cmd.ExecuteNonQuery();
                _mobileDevicesTableEnsured = true;
            }
            catch
            {
                // Table already exists - verify columns
                try
                {
                    using var conn2 = new FbConnection(ConnStr);
                    conn2.Open();
                    ExecIgnore(conn2, "ALTER TABLE MobileDevices ADD DeviceName VARCHAR(150)");
                    ExecIgnore(conn2, "ALTER TABLE MobileDevices ADD IpAddress VARCHAR(64)");
                    ExecIgnore(conn2, "ALTER TABLE MobileDevices ADD ConnectedAt TIMESTAMP DEFAULT CURRENT_TIMESTAMP");
                    ExecIgnore(conn2, "ALTER TABLE MobileDevices ADD LastActivity TIMESTAMP");
                    ExecIgnore(conn2, "ALTER TABLE MobileDevices ADD IsAuthorized SMALLINT DEFAULT 1");
                    _mobileDevicesTableEnsured = true;
                }
                catch { }
            }
        }

        private static volatile bool _supplierOrdersSchemaEnsured;

        /// <summary>
        /// Ensures SupplierOrders and SupplierOrderDetails tables, indexes, and Firebird generators exist. Idempotent.
        /// </summary>
        public static void EnsureSupplierOrdersTables()
        {
            if (_supplierOrdersSchemaEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();

                ExecIgnore(conn, @"CREATE TABLE SupplierOrders (
                    OrderID INTEGER NOT NULL PRIMARY KEY,
                    OrderNo VARCHAR(50) NOT NULL,
                    ID_Fournisseurs INTEGER DEFAULT 0,
                    SupplierName VARCHAR(200),
                    SupplierPhone VARCHAR(80),
                    SupplierEmail VARCHAR(150),
                    OrderDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TIMESTAMP,
                    UserID INTEGER DEFAULT 0,
                    Status VARCHAR(20) DEFAULT 'Draft',
                    HidePrices SMALLINT DEFAULT 0,
                    ItemsCount INTEGER DEFAULT 0,
                    TotalQty NUMERIC(18,3) DEFAULT 0,
                    TotalEstimated NUMERIC(18,2) DEFAULT 0,
                    Notes VARCHAR(1000),
                    ConvertedInvoiceNo VARCHAR(80)
                )");

                ExecIgnore(conn, @"CREATE TABLE SupplierOrderDetails (
                    DetailID INTEGER NOT NULL PRIMARY KEY,
                    OrderID INTEGER NOT NULL,
                    ID_Article INTEGER DEFAULT 0,
                    Reference VARCHAR(100),
                    Code_barres VARCHAR(100),
                    Designation VARCHAR(250),
                    Marque VARCHAR(120),
                    Category VARCHAR(120),
                    Unit VARCHAR(50),
                    CurrentStock NUMERIC(18,3) DEFAULT 0,
                    MinStock NUMERIC(18,3) DEFAULT 0,
                    OrderQty NUMERIC(18,3) DEFAULT 1,
                    UnitPrice NUMERIC(18,2) DEFAULT 0,
                    Notes VARCHAR(500)
                )");

                ExecIgnore(conn, "ALTER TABLE SupplierOrders ADD HidePrices SMALLINT DEFAULT 0");
                ExecIgnore(conn, "ALTER TABLE SupplierOrders ADD UpdatedAt TIMESTAMP");
                ExecIgnore(conn, "ALTER TABLE SupplierOrders ADD ConvertedInvoiceNo VARCHAR(80)");
                ExecIgnore(conn, "CREATE INDEX IDX_SUPP_ORDERS_NO ON SupplierOrders (OrderNo)");
                ExecIgnore(conn, "CREATE INDEX IDX_SUPP_ORD_DET_OID ON SupplierOrderDetails (OrderID)");
                ExecIgnore(conn, "CREATE GENERATOR GEN_SUPPLIER_ORDER_ID");
                ExecIgnore(conn, "CREATE GENERATOR GEN_SUPPLIER_ORDER_DETAIL_ID");

                _supplierOrdersSchemaEnsured = true;
            }
            catch { }
        }

        public class MobileDeviceInfo
        {
            public string DeviceID { get; set; } = "";
            public string DeviceName { get; set; } = "";
            public string IpAddress { get; set; } = "";
            public DateTime? ConnectedAt { get; set; }
            public DateTime? LastActivity { get; set; }
            public bool IsAuthorized { get; set; } = true;
            public string StatusDisplay => IsAuthorized ? "مصرح به ✓" : "محظور ✕";
            public string ConnectedAtDisplay => ConnectedAt.HasValue ? ConnectedAt.Value.ToString("yyyy-MM-dd HH:mm") : "—";
            public string LastActivityDisplay => LastActivity.HasValue ? LastActivity.Value.ToString("yyyy-MM-dd HH:mm") : "—";
        }

        public static List<MobileDeviceInfo> GetMobileDevicesList()
        {
            var list = new List<MobileDeviceInfo>();
            if (string.IsNullOrEmpty(ConnStr)) return list;

            try
            {
                EnsureMobileDevicesTable();
                var dt = Query("SELECT DeviceID, DeviceName, IpAddress, ConnectedAt, LastActivity, IsAuthorized FROM MobileDevices ORDER BY ConnectedAt DESC", suppressErrorDialog: true);
                foreach (System.Data.DataRow r in dt.Rows)
                {
                    list.Add(new MobileDeviceInfo
                    {
                        DeviceID = r["DeviceID"]?.ToString() ?? "",
                        DeviceName = r["DeviceName"]?.ToString() ?? "هاتف غير معروف",
                        IpAddress = r["IpAddress"]?.ToString() ?? "",
                        ConnectedAt = r["ConnectedAt"] != DBNull.Value ? Convert.ToDateTime(r["ConnectedAt"]) : null,
                        LastActivity = r["LastActivity"] != DBNull.Value ? Convert.ToDateTime(r["LastActivity"]) : null,
                        IsAuthorized = r["IsAuthorized"] == DBNull.Value || Convert.ToInt32(r["IsAuthorized"]) == 1
                    });
                }
            }
            catch { }

            return list;
        }

        public static bool SetMobileDeviceAuthorization(string deviceId, bool isAuthorized)
        {
            if (string.IsNullOrEmpty(ConnStr) || string.IsNullOrEmpty(deviceId)) return false;
            try
            {
                EnsureMobileDevicesTable();
                Execute(
                    "UPDATE MobileDevices SET IsAuthorized = @auth WHERE DeviceID = @id",
                    new[] {
                        new FbParameter("@auth", isAuthorized ? 1 : 0),
                        new FbParameter("@id", deviceId)
                    },
                    suppressErrorDialog: true);
                ApiHostService.InvalidateDeviceAuthCache(deviceId);
                return true;
            }
            catch { return false; }
        }

        public static bool DeleteMobileDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(ConnStr) || string.IsNullOrEmpty(deviceId)) return false;
            try
            {
                EnsureMobileDevicesTable();
                Execute(
                    "DELETE FROM MobileDevices WHERE DeviceID = @id",
                    new[] { new FbParameter("@id", deviceId) },
                    suppressErrorDialog: true);
                ApiHostService.InvalidateDeviceAuthCache(deviceId);
                return true;
            }
            catch { return false; }
        }

        public static string? GetPrintSettingsJsonFromDb()
        {
            if (string.IsNullOrEmpty(ConnStr)) return null;
            try
            {
                EnsurePrintSettingsColumn();
                var dt = Query("SELECT FIRST 1 PrintSettingsJson FROM AppSettings WHERE ID = 1", suppressErrorDialog: true);
                if (dt.Rows.Count > 0 && dt.Columns.Contains("PrintSettingsJson") && dt.Rows[0]["PrintSettingsJson"] != DBNull.Value)
                {
                    string json = dt.Rows[0]["PrintSettingsJson"]?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(json))
                        return json;
                }
            }
            catch { }
            return null;
        }

        public static bool SavePrintSettingsJsonToDb(string json)
        {
            if (string.IsNullOrEmpty(ConnStr)) return false;
            try
            {
                EnsurePrintSettingsColumn();
                int rows = Execute("UPDATE AppSettings SET PrintSettingsJson = @json WHERE ID = 1",
                    new FbParameter[] { new FbParameter("@json", json ?? "") }, suppressErrorDialog: true);
                return rows > 0;
            }
            catch { }
            return false;
        }

        /// <summary>Loads persisted column visibility preferences into a dictionary.</summary>
        public static Dictionary<string, bool> LoadColumnVisibility()
        {
            var prefs = new Dictionary<string, bool>();
            if (string.IsNullOrEmpty(ConnStr)) return prefs;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT ColumnKey, IsVisible FROM ColumnVisibility WHERE IsVisible = 0";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    prefs[Convert.ToString(reader["ColumnKey"]) ?? ""] = false;
            }
            catch { /* Silent — defaults to all columns visible */ }
            return prefs;
        }

        /// <summary>Persists column visibility preferences. Only hidden columns are stored.</summary>
        public static void SaveColumnVisibility(Dictionary<string, bool> preferences)
        {
            if (string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var tx = conn.BeginTransaction();
                using var clear = conn.CreateCommand();
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM ColumnVisibility";
                clear.ExecuteNonQuery();

                foreach (var kv in preferences)
                {
                    if (kv.Value) continue; // visible is the default — don't store it
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO ColumnVisibility (ColumnKey, IsVisible) VALUES (@k, 0)";
                    cmd.Parameters.AddWithValue("@k", kv.Key ?? "");
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch { /* Silent — best effort persists */ }
        }

        public static bool TestConnection(string connectionString)
        {
            try
            {
                using var conn = new FbConnection(connectionString);
                conn.Open();
                return true;
            }
            catch { return false; }
        }

        public static async Task<bool> TestConnectionAsync()
        {
            if (string.IsNullOrEmpty(ConnStr)) return false;
            return await TestConnectionAsync(ConnStr);
        }

        public static async Task<bool> TestConnectionAsync(string connectionString)
        {
            try
            {
                using var conn = new FbConnection(connectionString);
                await conn.OpenAsync();
                return true;
            }
            catch { return false; }
        }

        public static string? TestConnectionWithError(string connectionString)
        {
            try
            {
                using var conn = new FbConnection(connectionString);
                conn.Open();
                return null; // success
            }
            catch (Exception ex) { return ex.Message; }
        }

        // License integrity token: set by LicenseService after successful validation
        private static string? _integrityToken;
        private static volatile bool _isSessionPermitted = false;

        internal static void SetLicenseIntegrityToken(string encryptedToken)
        {
            _integrityToken = encryptedToken;
            _isSessionPermitted = CheckSessionIntegrity();
        }

        private static bool CheckSessionIntegrity()
        {
            try
            {
                if (!string.IsNullOrEmpty(_integrityToken))
                {
                    string expectedPrefix = $"DITIRIA-OK-{LicenseService.HWID}-";
                    string? decrypted = NativeBridge.Decrypt(_integrityToken, LicenseService.HWID)
                                        ?? EncryptionService.Decrypt(_integrityToken);

                    if (!string.IsNullOrEmpty(decrypted) && decrypted.StartsWith(expectedPrefix))
                        return true;
                }

                if (LicenseService.Status == LicenseStatus.Trial && LicenseService.DaysRemaining > 0)
                    return true;
            }
            catch { }

            return false;
        }

        private static void VerifyLicenseIntegrity()
        {
            if (_isSessionPermitted) return;

            if (CheckSessionIntegrity())
            {
                _isSessionPermitted = true;
                return;
            }

            throw new InvalidOperationException("Database Access Denied: Unauthorized license session.");
        }



        private static void AttachParameters(FbCommand cmd, DbParameter[]? parameters)
        {
            if (parameters == null) return;
            foreach (var p in parameters)
            {
                if (p == null) continue;
                DbParameter target = p is ICloneable cloneable ? (DbParameter)cloneable.Clone() : p;
                if (target.Value == null)
                {
                    target.Value = DBNull.Value;
                }
                cmd.Parameters.Add(target);
            }
        }

        public static DataTable Query(string sql, DbParameter[]? parameters = null, bool suppressErrorDialog = false)
        {
            VerifyLicenseIntegrity();
            var dt = new DataTable();
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                using var da = new FbDataAdapter(cmd);
                da.Fill(dt);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"Query failed: {ex.Message}", ex);
                if (!suppressErrorDialog && !string.IsNullOrEmpty(ConnStr))
                {
                    try
                    {
                        if (System.Windows.Application.Current?.Dispatcher != null)
                        {
                            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                            {
                                System.Windows.MessageBox.Show(string.Format(Nexus.Resources.Strings.db_error_msg, ex.Message),
                                    Nexus.Resources.Strings.db_error_title, System.Windows.MessageBoxButton.OK,
                                    System.Windows.MessageBoxImage.Error);
                            });
                        }
                    }
                    catch { }
                }
            }
            return dt;
        }

        public static Task<DataTable> QueryAsync(string sql, DbParameter[]? parameters = null)
        {
            return Task.Run(() =>
            {
                VerifyLicenseIntegrity();
                var dt = new DataTable();
                try
                {
                    using var conn = new FbConnection(ConnStr);
                    conn.Open();
                    using var cmd = new FbCommand(sql, conn);
                    AttachParameters(cmd, parameters);
                    using var da = new FbDataAdapter(cmd);
                    da.Fill(dt);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Database", $"QueryAsync failed: {ex.Message}", ex);
                }
                return dt;
            });
        }

        /// <summary>Executes a query asynchronously and rethrows on failure instead of returning an empty table.</summary>
        public static Task<DataTable> QueryOrThrowAsync(string sql, DbParameter[]? parameters = null)
        {
            return Task.Run(() =>
            {
                VerifyLicenseIntegrity();
                var dt = new DataTable();
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                using var da = new FbDataAdapter(cmd);
                da.Fill(dt);
                return dt;
            });
        }

        /// <summary>
        /// Returns whether the given table currently has the given column,
        /// via a catalog lookup on RDB$RELATION_FIELDS. Used to transparently
        /// support schema stores where an optional column may or may not exist.
        /// </summary>
        public static async Task<bool> TableHasColumnAsync(string table, string column)
        {
            try
            {
                var dt = await QueryAsync(
                    "SELECT COUNT(*) FROM RDB$RELATION_FIELDS WHERE UPPER(RDB$RELATION_NAME) = @t AND UPPER(RDB$FIELD_NAME) = @c",
                    new DbParameter[]
                    {
                        new FbParameter("@t", table.ToUpperInvariant()),
                        new FbParameter("@c", column.ToUpperInvariant())
                    });
                return dt.Rows.Count > 0 && dt.Rows[0][0] != DBNull.Value && Convert.ToInt32(dt.Rows[0][0]) > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// Reads the precomputed debt summary (previous / current credit, paid, remaining)
        /// for a given invoice number from VenteDetails or AchatDetails.
        /// Returns null when the invoice has no stored row.
        /// </summary>
        public static async Task<(decimal AncienCredit, decimal MontantPaye, decimal CreditApres, decimal MontantRestant)?> GetInvoiceDebtAsync(string table, string invoiceNumber)
        {
            if (table != "VenteDetails" && table != "AchatDetails") return null;
            try
            {
                string sql = $"SELECT FIRST 1 COALESCE(ANCIEN_CREDIT,0) AS AncienCredit, COALESCE(MONTANT_PAYE,0) AS MontantPaye, COALESCE(CREDIT_APRES,0) AS CreditApres, COALESCE(MONTANT_RESTANT,0) AS MontantRestant FROM {table} WHERE N_Facture = @inv";
                var dt = await QueryAsync(sql, new[] { new FbParameter("@inv", invoiceNumber) });
                if (dt.Rows.Count == 0) return null;
                var d = dt.Rows[0];
                return (
                    Convert.ToDecimal(d["AncienCredit"]),
                    Convert.ToDecimal(d["MontantPaye"]),
                    Convert.ToDecimal(d["CreditApres"]),
                    Convert.ToDecimal(d["MontantRestant"]));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads rows directly from a DataReader synchronously, avoiding DataTable overhead.
        /// Each row is passed to the converter callback for processing.
        /// </summary>
        public static void Read(string sql, DbParameter[]? parameters, Action<FbDataReader> processRow, string? connectionString = null)
        {
            VerifyLicenseIntegrity();
            try
            {
                using var conn = new FbConnection(connectionString ?? ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    processRow(reader);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"Read failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Reads rows directly from a DataReader, avoiding DataTable overhead.
        /// Each row is passed to the converter callback for processing.
        /// </summary>
        public static Task ReadAsync(string sql, DbParameter[]? parameters, Action<FbDataReader> processRow, string? connectionString = null)
        {
            return Task.Run(() => Read(sql, parameters, processRow, connectionString));
        }

        /// <summary>
        /// Gets product purchase history from the LOTS table for display in the history window.
        /// </summary>
        public static DataTable GetProductHistory(int articleId)
        {
            try
            {
                string sql = $@"
                    SELECT FIRST 1000
                        l.DESIGNATION AS Design,
                        l.QUANT_INITIALE AS QuantInitiale,
                        l.QUANT_RESTANTE AS QuantRestante,
                        l.DATE_PEREMPTION AS DatePeremption,
                        l.PRIX_ACHAT AS PrixAchat,
                        l.DATE_ACHAT AS DateAchat,
                        COALESCE(f.Nom, '') AS Fournisseur
                    FROM LOTS l
                    LEFT JOIN Fournisseurs f ON l.ID_FOURNISSEURS = f.ID_Fournisseurs
                    WHERE l.ID_ARTICLE = @article
                    ORDER BY l.DATE_ACHAT DESC";

                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                cmd.Parameters.Add(new FbParameter("@article", articleId));
                using var reader = cmd.ExecuteReader();
                var table = new DataTable();
                table.Load(reader);
                return table;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"GetProductHistory failed for article {articleId}: {ex.Message}", ex);
                return new DataTable();
            }
        }

        public static Task<int> ExecuteAsync(string sql, DbParameter[]? parameters = null)
        {
            return Task.Run(() =>
            {
                try
                {
                    using var conn = new FbConnection(ConnStr);
                    conn.Open();
                    using var cmd = new FbCommand(sql, conn);
                    AttachParameters(cmd, parameters);
                    return cmd.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Database", $"ExecuteAsync failed: {ex.Message}", ex);
                    return -1;
                }
            });
        }

        /// <summary>Executes a command and throws the underlying exception on failure
        /// (unlike ExecuteAsync which swallows errors and returns -1).</summary>
        public static Task<int> ExecuteOrThrowAsync(string sql, DbParameter[]? parameters = null)
        {
            return Task.Run(() =>
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                return cmd.ExecuteNonQuery();
            });
        }
        public static T ExecuteScalar<T>(string query, DbParameter[]? parameters = null)
        {
            using (var connection = new FbConnection(ConnStr)) // تأكد من اسم متغير ConnectionString لديك
            {
                using (var command = new FbCommand(query, connection))
                {
                    AttachParameters(command, parameters);

                    connection.Open();
                    object result = command.ExecuteScalar();

                    if (result == null || result == DBNull.Value)
                        return default!;

                    return (T)Convert.ChangeType(result, typeof(T));
        }
    }
        }
        public static Task<T> ExecuteScalarAsync<T>(string sql, DbParameter[]? parameters = null)
        {
            return Task.Run(() => ExecuteScalar<T>(sql, parameters));
        }
        public static object? Scalar(string sql, DbParameter[]? parameters = null)
        {
            VerifyLicenseIntegrity();
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                return cmd.ExecuteScalar();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"Scalar failed: {ex.Message}", ex);
                return null;
            }
        }

        public static int Execute(string sql, DbParameter[]? parameters = null, bool suppressErrorDialog = false)
        {
            VerifyLicenseIntegrity();
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                using var cmd = new FbCommand(sql, conn);
                AttachParameters(cmd, parameters);
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"Execute failed: {ex.Message}", ex);
                if (!suppressErrorDialog && !string.IsNullOrEmpty(ConnStr))
                {
                    try
                    {
                        if (System.Windows.Application.Current?.Dispatcher != null)
                        {
                            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                            {
                                System.Windows.MessageBox.Show(string.Format(Nexus.Resources.Strings.db_error_msg, ex.Message),
                                    Nexus.Resources.Strings.db_error_title, System.Windows.MessageBoxButton.OK,
                                    System.Windows.MessageBoxImage.Error);
                            });
                        }
                    }
                    catch { }
                }
                return -1;
            }
        }

        public static void ExecuteTransaction(string[] sqlCommands, DbParameter[][]? parametersArray = null)
        {
            ExecuteTransaction(sqlCommands, parametersArray, null);
        }

        /// <summary>
        /// Executes all SQL statements atomically inside a single parameterized <see cref="FbTransaction"/>.
        /// Rolls back and rethrows on any statement failure.
        /// </summary>
        public static void ExecuteTransaction(string[] sqlCommands, DbParameter[][]? parametersArray, string? connectionString)
        {
            if (sqlCommands == null || sqlCommands.Length == 0) return;

            VerifyLicenseIntegrity();
            using var conn = new FbConnection(connectionString ?? ConnStr);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                for (int i = 0; i < sqlCommands.Length; i++)
                {
                    string sql = sqlCommands[i];
                    if (string.IsNullOrWhiteSpace(sql)) continue;

                    using var cmd = new FbCommand(sql, conn, tx);
                    DbParameter[]? pars = parametersArray != null && i < parametersArray.Length ? parametersArray[i] : null;
                    AttachParameters(cmd, pars);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", $"Transaction rolled back: {ex.Message}", ex);
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        public static async Task ExecuteTransactionAsync(string[] sqlCommands, DbParameter[][]? parametersArray = null)
        {
            await Task.Run(() => ExecuteTransaction(sqlCommands, parametersArray));
        }

        public static DataTable GetTables()
        {
            return Query("SELECT RDB$RELATION_NAME FROM RDB$RELATIONS WHERE RDB$SYSTEM_FLAG = 0 AND RDB$VIEW_BLR IS NULL ORDER BY 1");
        }

        public static DataTable GetColumns(string tableName)
        {
            return Query(
                "SELECT rf.RDB$FIELD_NAME, f.RDB$FIELD_TYPE, f.RDB$CHARACTER_LENGTH FROM RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON rf.RDB$FIELD_SOURCE = f.RDB$FIELD_NAME WHERE UPPER(rf.RDB$RELATION_NAME) = @tableName ORDER BY rf.RDB$FIELD_POSITION",
                new DbParameter[] { new FbParameter("@tableName", (tableName ?? string.Empty).Trim().ToUpperInvariant()) });
        }

        private static string? _cachedSecret = null;
        public static string GetMobileSecret() => _cachedSecret ?? EnsureMobileSecret();

        private static string EnsureMobileSecret()
        {
            try
            {
                if (!string.IsNullOrEmpty(_cachedSecret)) return _cachedSecret;

                var dt = Query("SELECT FIRST 1 MobileSecret FROM AppSettings");
                if (dt.Rows.Count > 0 && dt.Rows[0][0] != DBNull.Value)
                {
                    _cachedSecret = dt.Rows[0][0].ToString();
                    return _cachedSecret!;
                }

                string newSecret = Guid.NewGuid().ToString("N").ToUpper();
                Execute("UPDATE AppSettings SET MobileSecret = @s WHERE ID = 1", new[] { new FbParameter("@s", newSecret) });
                _cachedSecret = newSecret;
                return _cachedSecret;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Database", "Failed to load or create MobileSecret.", ex);
                return "";
            }
        }

        public static async Task<Reports.ShopInfo> GetShopInfoAsync()
        {
            var shop = new Reports.ShopInfo();
            try
            {
                DataTable dt;
                try
                {
                    dt = await QueryAsync("SELECT FIRST 1 ShopName, OwnerName, ShopAddress, ShopPhone, ShopEmail, ShopWebsite, FooterText, LogoPath, LogoImage, ShopTaxId, ShopICE, ShopRC, ShopNIS FROM AppSettings");
                }
                catch
                {
                    dt = await QueryAsync("SELECT FIRST 1 ShopName, ShopAddress, ShopPhone, ShopEmail, ShopWebsite, FooterText, LogoPath, LogoImage, ShopTaxId, ShopICE, ShopRC, ShopNIS FROM AppSettings");
                }

                if (dt.Rows.Count > 0)
                {
                    var r = dt.Rows[0];
                    shop.Name = r["ShopName"]?.ToString() ?? "Ditiria Shop";
                    shop.OwnerName = dt.Columns.Contains("OwnerName") ? (r["OwnerName"]?.ToString() ?? "") : "";
                    shop.Address = r["ShopAddress"]?.ToString() ?? "";
                    shop.Phone = r["ShopPhone"]?.ToString() ?? "";
                    shop.Email = r["ShopEmail"]?.ToString() ?? "";
                    shop.Website = r["ShopWebsite"]?.ToString() ?? "";
                    shop.FooterText = r["FooterText"]?.ToString() ?? "";
                    shop.LogoPath = r["LogoPath"]?.ToString() ?? "";
                    shop.TaxId = r["ShopTaxId"]?.ToString() ?? "";
                    shop.ICE = r["ShopICE"]?.ToString() ?? "";
                    shop.RC = r["ShopRC"]?.ToString() ?? "";
                    shop.NIS = r["ShopNIS"]?.ToString() ?? "";

                    if (r["LogoImage"] != DBNull.Value)
                    {
                        var rawBytes = (byte[])r["LogoImage"];
                        shop.LogoBytes = ResizeImageForReport(rawBytes, 50);
                    }
                }

                // If OwnerName was not explicitly configured in AppSettings, fall back to main admin's FullName
                if (string.IsNullOrWhiteSpace(shop.OwnerName))
                {
                    try
                    {
                        var dtAdmin = await QueryAsync("SELECT FIRST 1 FullName FROM Users WHERE IsMainAdmin = 1 OR UserRole = 'Admin' ORDER BY UserID ASC");
                        if (dtAdmin.Rows.Count > 0)
                        {
                            shop.OwnerName = dtAdmin.Rows[0]["FullName"]?.ToString() ?? "";
                        }
                    }
                    catch { }
                }
            }
            catch { }

            var printSettings = PrintSettingsManager.GetSettings();
            if (printSettings.DisableLogo)
            {
                shop.LogoPath = "";
                shop.LogoBytes = null;
            }
            shop.ShowLogo = !printSettings.DisableLogo;

            return shop;
        }

        public static (string apiKey, string modelName) GetGeminiSettings()
        {
            try
            {
                var dt = Query("SELECT FIRST 1 GeminiApiKey, GeminiModelName FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    return (dt.Rows[0]["GeminiApiKey"]?.ToString() ?? "", 
                            dt.Rows[0]["GeminiModelName"]?.ToString() ?? "gemini-1.5-flash");
                }
            }
            catch { }
            return ("", "gemini-1.5-flash");
        }

        public static void SaveGeminiSettings(string apiKey, string modelName)
        {
            int rowsUpdated = Execute(
                "UPDATE AppSettings SET GeminiApiKey = @key, GeminiModelName = @model WHERE ID = 1",
                new DbParameter[]
                {
                    new FbParameter("@key", apiKey ?? ""),
                    new FbParameter("@model", modelName ?? "")
                },
                suppressErrorDialog: true);

            if (rowsUpdated == 0)
            {
                Execute(
                    "INSERT INTO AppSettings (ID, ShopName, GeminiApiKey, GeminiModelName) VALUES (1, 'Ditiria Shop', @key, @model)",
                    new DbParameter[]
                    {
                        new FbParameter("@key", apiKey ?? ""),
                        new FbParameter("@model", modelName ?? "")
                    },
                    suppressErrorDialog: true);
            }
        }

        public static PrintSettings GetPrintSettings()
        {
            var settings = new PrintSettings();
            try
            {
                var dt = Query("SELECT FIRST 1 DefaultPrinter, DefaultCopies, DefaultLayout, DefaultColor, SkipPrintDialog FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    var r = dt.Rows[0];
                    settings.DefaultPrinter = r["DefaultPrinter"]?.ToString() ?? "";
                    settings.DefaultCopies = r["DefaultCopies"] != DBNull.Value ? Convert.ToInt32(r["DefaultCopies"]) : 1;
                    settings.DefaultLayout = r["DefaultLayout"]?.ToString() ?? "Portrait";
                    settings.DefaultColor = r["DefaultColor"]?.ToString() ?? "Color";
                    settings.SkipPrintDialog = r["SkipPrintDialog"] != DBNull.Value && Convert.ToBoolean(r["SkipPrintDialog"]);
                }
            }
            catch { }
            return settings;
        }

        public class PrintSettings
        {
            public string DefaultPrinter { get; set; } = "";
            public int DefaultCopies { get; set; } = 1;
            public string DefaultLayout { get; set; } = "Portrait";
            public string DefaultColor { get; set; } = "Color";
            public string InvoiceLanguage { get; set; } = "";
            public bool SkipPrintDialog { get; set; } = false;
            public bool DisableLogo { get; set; } = false;
            public bool ShowDebtSummary { get; set; } = true;
            public bool ShowShopNIF { get; set; } = true;
            public bool ShowShopICE { get; set; } = true;
            public bool ShowShopRC { get; set; } = true;
            public bool ShowShopNIS { get; set; } = true;
            public bool ShowClientNIF { get; set; } = true;
            public bool ShowClientICE { get; set; } = true;
            public bool ShowClientRC { get; set; } = true;
            public bool ShowClientNIS { get; set; } = true;
            public bool ShowSuppNIF { get; set; } = true;
            public bool ShowSuppICE { get; set; } = true;
            public bool ShowSuppRC { get; set; } = true;
            public bool ShowSuppNIS { get; set; } = true;
            public float TicketWidth { get; set; } = 0f;
            public float QrSize { get; set; } = 0f;
            public string BarcodeLabelSize { get; set; } = "";

            // Stock print columns (admin-only). Reference ↔ Barcode: exactly one
            // is printed (default Reference). Designation is always printed.
            public string StockIdentifierColumn { get; set; } = "Reference";
            public bool PrintMarque { get; set; } = true;
            public bool PrintCategory { get; set; } = false;
            public bool PrintUnit { get; set; } = false;

            // Default document type shown in the sale-report print window:
            // "Invoice" (A4 invoice) or "Ticket" (thermal receipt).
            public string PrintType { get; set; } = "Invoice";

            // TVA display on printed sale documents. The settings are kept
            // separately for operations (thermal tickets) and invoices (A4).
            // ShowPriceHtColumn / ShowTvaRateColumn control the two TVA columns
            // independently; SaleTotalTtc prints the tax-inclusive (TTC) total and
            // shows the HT / TVA footer amounts that support it.
            public bool OperationShowPriceHtColumn { get; set; }
            public bool OperationShowTvaRateColumn { get; set; }
            public bool OperationSaleTotalTtc { get; set; }
            public bool InvoiceShowPriceHtColumn { get; set; }
            public bool InvoiceShowTvaRateColumn { get; set; }
            public bool InvoiceSaleTotalTtc { get; set; }

            // Local Mobile thermal ESC/POS printer config synced cleanly without loss
            public string ThermalPrinterIp { get; set; } = "192.168.1.200";
            public string ThermalPrinterPort { get; set; } = "9100";
        }

private static byte[]? ResizeImageForReport(byte[]? imageBytes, int maxPixels)
{
    if (imageBytes == null || imageBytes.Length == 0) return null;
    try
    {
        using var ms = new MemoryStream(imageBytes);
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if (frame.PixelWidth <= maxPixels && frame.PixelHeight <= maxPixels)
            return imageBytes;

        double scale = Math.Min((double)maxPixels / frame.PixelWidth, (double)maxPixels / frame.PixelHeight);
        int newW = (int)(frame.PixelWidth * scale);
        int newH = (int)(frame.PixelHeight * scale);

        var target = new RenderTargetBitmap(newW, newH, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawImage(frame, new System.Windows.Rect(0, 0, newW, newH));
        }
        target.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var outMs = new MemoryStream();
        encoder.Save(outMs);
        return outMs.ToArray();
    }
    catch { return imageBytes; }
}

        /// <summary>
        /// Migration one-shot : convertit en JPG unifié toutes les images produits
        /// déjà présentes en base, afin de réduire l'empreinte disque.
        /// La migration est protégée par un drapeau dans AppSettings.
        /// </summary>
        public static async Task MigrateExistingProductImagesAsync()
        {
            try
            {
                try
                {
                    var hasCol = await ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM RDB$RELATION_FIELDS WHERE TRIM(RDB$RELATION_NAME) = 'APPSETTINGS' AND TRIM(RDB$FIELD_NAME) = 'PRODUCTIMAGESOPTIMIZED'");
                    if (hasCol == 0)
                        await ExecuteAsync("ALTER TABLE AppSettings ADD ProductImagesOptimized SMALLINT DEFAULT 0");
                }
                catch { }

                bool done = false;
                try
                {
                    var flag = await ExecuteScalarAsync<object?>(
                        "SELECT FIRST 1 ProductImagesOptimized FROM AppSettings WHERE ID = 1");
                    done = flag != null && Convert.ToInt32(flag) == 1;
                }
                catch { }

                if (done) return;

                var rows = new List<(int id, byte[] raw)>();
                await ReadAsync(
                    "SELECT ID_Article, Imag FROM Stock WHERE Imag IS NOT NULL",
                    null,
                    reader =>
                    {
                        int id = Convert.ToInt32(reader.GetValue(0));
                        byte[] raw = ReadImagBytes(reader, 1);
                        if (raw.Length > 0)
                            rows.Add((id, raw));
                    });

                int converted = 0;
                int skipped = 0;
                foreach (var (id, raw) in rows)
                {
                    if (Nexus.Services.ImageOptimizer.IsJpeg(raw))
                    {
                        skipped++;
                        continue;
                    }
                    byte[] optimized = Nexus.Services.ImageOptimizer.ConvertToJpg(raw);
                    if (optimized.Length > 0 && optimized.Length != raw.Length)
                    {
                        string b64 = Convert.ToBase64String(optimized);
                        await ExecuteAsync("UPDATE Stock SET Imag = @img WHERE ID_Article = @id",
                            new[] { new FbParameter("@id", id), new FbParameter("@img", b64) });
                        converted++;
                    }
                    else
                    {
                        skipped++;
                    }
                }

                await ExecuteAsync("UPDATE AppSettings SET ProductImagesOptimized = 1 WHERE ID = 1");

                System.Diagnostics.Debug.WriteLine($"[ImageMigration] converted={converted}, skipped={skipped}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ImageMigration] error: {ex.Message}");
            }
        }

        private static byte[] ReadImagBytes(FbDataReader reader, int ordinal)
        {
            try
            {
                object val = reader.GetValue(ordinal);
                if (val == null || val == DBNull.Value) return Array.Empty<byte>();

                if (val is byte[] bytes && bytes.Length > 0) return bytes;

                if (val is string text && !string.IsNullOrEmpty(text))
                {
                    try { return Convert.FromBase64String(text); } catch { }
                    try { return System.Text.Encoding.UTF8.GetBytes(text); } catch { }
                }

                return Array.Empty<byte>();
            }
            catch { return Array.Empty<byte>(); }
        }
    
        public class GmailSettings
        {
            public string GmailUser { get; set; } = "";
            public string GmailAppPassword { get; set; } = "";
            public string SenderName { get; set; } = "";
            public bool IsConfigured => !string.IsNullOrWhiteSpace(GmailUser) && !string.IsNullOrWhiteSpace(GmailAppPassword);
        }

        public static void EnsureGmailSettingsColumns()
        {
            if (_gmailColsEnsured || string.IsNullOrEmpty(ConnStr)) return;
            try
            {
                using var conn = new FbConnection(ConnStr);
                conn.Open();
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD GmailUser VARCHAR(150)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD GmailAppPassword VARCHAR(255)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD GmailSenderName VARCHAR(100)");
                ExecIgnore(conn, "ALTER TABLE AppSettings ADD InvoiceMsgTemplate VARCHAR(2000)");
                ExecIgnore(conn, "ALTER TABLE Clients ADD Email VARCHAR(150)");
                _gmailColsEnsured = true;
            }
            catch { }
        }

        public static async Task<GmailSettings> GetGmailSettingsAsync()
        {
            var settings = new GmailSettings();
            try
            {
                EnsureGmailSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 GmailUser, GmailAppPassword, GmailSenderName, ShopName FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count > 0)
                {
                    settings.GmailUser = dt.Rows[0]["GmailUser"]?.ToString() ?? "";
                    settings.GmailAppPassword = dt.Rows[0]["GmailAppPassword"]?.ToString() ?? "";
                    string customSender = dt.Rows[0]["GmailSenderName"]?.ToString() ?? "";
                    settings.SenderName = !string.IsNullOrWhiteSpace(customSender)
                        ? customSender
                        : (dt.Rows[0]["ShopName"]?.ToString() ?? "Ditiria");
                }
            }
            catch { }
            return settings;
        }

        public static async Task SaveGmailSettingsAsync(string user, string password, string senderName)
        {
            try
            {
                EnsureGmailSettingsColumns();
                await ExecuteAsync("UPDATE AppSettings SET GmailUser = @u, GmailAppPassword = @p, GmailSenderName = @s WHERE ID = 1",
                    new FbParameter[]
                    {
                        new("@u", FbDbType.VarChar, 150) { Value = (object?)user?.Trim() ?? DBNull.Value },
                        new("@p", FbDbType.VarChar, 255) { Value = (object?)password?.Trim() ?? DBNull.Value },
                        new("@s", FbDbType.VarChar, 100) { Value = (object?)senderName?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public static async Task<string> GetInvoiceMessageTemplateAsync()
        {
            try
            {
                EnsureGmailSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 InvoiceMsgTemplate FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count > 0)
                {
                    return dt.Rows[0]["InvoiceMsgTemplate"]?.ToString() ?? "";
                }
            }
            catch { }
            return "";
        }

        public static async Task SaveInvoiceMessageTemplateAsync(string template)
        {
            try
            {
                EnsureGmailSettingsColumns();
                await ExecuteAsync("UPDATE AppSettings SET InvoiceMsgTemplate = @t WHERE ID = 1",
                    new FbParameter[]
                    {
                        new("@t", FbDbType.VarChar, 2000) { Value = (object?)template?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public static async Task<string> GetDebtReminderTemplateAsync()
        {
            try
            {
                EnsureAlertSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 DebtReminderTemplate FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count > 0 && dt.Rows[0]["DebtReminderTemplate"] != DBNull.Value)
                {
                    string custom = dt.Rows[0]["DebtReminderTemplate"]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(custom)) return custom;
                }
            }
            catch { }
            return "";
        }

        public static async Task SaveDebtReminderTemplateAsync(string template)
        {
            try
            {
                EnsureAlertSettingsColumns();
                await ExecuteAsync("UPDATE AppSettings SET DebtReminderTemplate = @t WHERE ID = 1",
                    new FbParameter[]
                    {
                        new("@t", FbDbType.VarChar, 1500) { Value = (object?)template?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public static async Task<string> GetSupplierOrderTemplateAsync()
        {
            try
            {
                EnsureSupplierSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 SupplierOrderTemplate FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count > 0 && dt.Rows[0]["SupplierOrderTemplate"] != DBNull.Value)
                {
                    string custom = dt.Rows[0]["SupplierOrderTemplate"]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(custom)) return custom;
                }
            }
            catch { }
            return "";
        }

        public static async Task SaveSupplierOrderTemplateAsync(string template)
        {
            try
            {
                EnsureSupplierSettingsColumns();
                await ExecuteAsync("UPDATE AppSettings SET SupplierOrderTemplate = @t WHERE ID = 1",
                    new FbParameter[]
                    {
                        new("@t", FbDbType.VarChar, 2000) { Value = (object?)template?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public static async Task<string> GetSupplierStatementTemplateAsync()
        {
            try
            {
                EnsureSupplierSettingsColumns();
                var dt = await QueryAsync("SELECT FIRST 1 SupplierStatementTemplate FROM AppSettings WHERE ID = 1");
                if (dt.Rows.Count > 0 && dt.Rows[0]["SupplierStatementTemplate"] != DBNull.Value)
                {
                    string custom = dt.Rows[0]["SupplierStatementTemplate"]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(custom)) return custom;
                }
            }
            catch { }
            return "";
        }

        public static async Task SaveSupplierStatementTemplateAsync(string template)
        {
            try
            {
                EnsureSupplierSettingsColumns();
                await ExecuteAsync("UPDATE AppSettings SET SupplierStatementTemplate = @t WHERE ID = 1",
                    new FbParameter[]
                    {
                        new("@t", FbDbType.VarChar, 2000) { Value = (object?)template?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public class SupplierContactInfo
        {
            public int SupplierId { get; set; }
            public string SupplierName { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Email { get; set; } = "";
            public decimal Credit { get; set; }
            public decimal Versement { get; set; }
            public decimal Balance => Credit - Versement;
            public bool HasPhone => !string.IsNullOrWhiteSpace(Phone);
            public bool HasEmail => !string.IsNullOrWhiteSpace(Email);
        }

        public static async Task<SupplierContactInfo?> GetSupplierContactInfoAsync(int supplierId, string? supplierName = null)
        {
            try
            {
                EnsureSupplierSettingsColumns();
                if (supplierId > 0)
                {
                    var dt = await QueryAsync(
                        "SELECT FIRST 1 ID_Fournisseurs, Nom, Phone, Email, Credit, Versement FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                        new[] { new FbParameter("@id", supplierId) });
                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new SupplierContactInfo
                        {
                            SupplierId = Convert.ToInt32(r["ID_Fournisseurs"]),
                            SupplierName = r["Nom"]?.ToString() ?? "",
                            Phone = r["Phone"]?.ToString() ?? "",
                            Email = dt.Columns.Contains("Email") && r["Email"] != DBNull.Value ? r["Email"].ToString() ?? "" : "",
                            Credit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0,
                            Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0
                        };
                    }
                }

                if (!string.IsNullOrWhiteSpace(supplierName))
                {
                    var dt = await QueryAsync(
                        "SELECT FIRST 1 ID_Fournisseurs, Nom, Phone, Email, Credit, Versement FROM Fournisseurs WHERE Nom = @n",
                        new[] { new FbParameter("@n", supplierName.Trim()) });
                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new SupplierContactInfo
                        {
                            SupplierId = Convert.ToInt32(r["ID_Fournisseurs"]),
                            SupplierName = r["Nom"]?.ToString() ?? "",
                            Phone = r["Phone"]?.ToString() ?? "",
                            Email = dt.Columns.Contains("Email") && r["Email"] != DBNull.Value ? r["Email"].ToString() ?? "" : "",
                            Credit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0,
                            Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0
                        };
                    }
                }
            }
            catch { }
            return null;
        }

        public static async Task SaveSupplierContactAsync(int supplierId, string phone, string email)
        {
            if (supplierId <= 0) return;
            try
            {
                EnsureSupplierSettingsColumns();
                await ExecuteAsync(@"
                    UPDATE Fournisseurs 
                    SET Phone = COALESCE(NULLIF(@phone, ''), Phone),
                        Email = COALESCE(NULLIF(@email, ''), Email)
                    WHERE ID_Fournisseurs = @id",
                    new FbParameter[]
                    {
                        new("@id", FbDbType.Integer) { Value = supplierId },
                        new("@phone", FbDbType.VarChar, 50) { Value = (object?)phone?.Trim() ?? DBNull.Value },
                        new("@email", FbDbType.VarChar, 150) { Value = (object?)email?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public static async Task<SupplierContactInfo?> GetSupplierForPurchaseInvoiceAsync(string invoiceNo, int explicitSupplierId = 0, string? explicitSupplierName = null)
        {
            try
            {
                EnsureSupplierSettingsColumns();
                if (explicitSupplierId > 0 || !string.IsNullOrWhiteSpace(explicitSupplierName))
                {
                    var found = await GetSupplierContactInfoAsync(explicitSupplierId, explicitSupplierName);
                    if (found != null) return found;
                }

                string cleanInv = (invoiceNo ?? "")
                    .Replace("Ticket_", "")
                    .Replace("Facture_", "")
                    .Replace("Achat_", "")
                    .Trim();

                if (!string.IsNullOrEmpty(cleanInv))
                {
                    var dt = await QueryAsync(@"
                        SELECT FIRST 1 f.ID_Fournisseurs, f.Nom, f.Phone, f.Email, f.Credit, f.Versement
                        FROM Achats a
                        JOIN Fournisseurs f ON a.ID_Fournisseurs = f.ID_Fournisseurs
                        WHERE a.N_Facture = @inv",
                        new[] { new FbParameter("@inv", cleanInv) });

                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new SupplierContactInfo
                        {
                            SupplierId = Convert.ToInt32(r["ID_Fournisseurs"]),
                            SupplierName = r["Nom"]?.ToString() ?? "",
                            Phone = r["Phone"]?.ToString() ?? "",
                            Email = dt.Columns.Contains("Email") && r["Email"] != DBNull.Value ? r["Email"].ToString() ?? "" : "",
                            Credit = r["Credit"] != DBNull.Value ? Convert.ToDecimal(r["Credit"]) : 0,
                            Versement = r["Versement"] != DBNull.Value ? Convert.ToDecimal(r["Versement"]) : 0
                        };
                    }
                }
            }
            catch { }
            return null;
        }



        public class InvoiceCustomerInfo
        {
            public int ClientId { get; set; }
            public string ClientName { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Email { get; set; } = "";
            public bool HasPhone => !string.IsNullOrWhiteSpace(Phone);
            public bool HasEmail => !string.IsNullOrWhiteSpace(Email);
        }

        public static async Task<InvoiceCustomerInfo?> GetCustomerForInvoiceAsync(string invoiceNo, int explicitClientId = 0, string? explicitClientName = null)
        {
            try
            {
                EnsureGmailSettingsColumns();

                // 1. If explicitClientId > 0, query Clients directly
                if (explicitClientId > 0)
                {
                    var dt = await QueryAsync(
                        "SELECT FIRST 1 ID_Client, Nom_Client, Telephone, Email FROM Clients WHERE ID_Client = @id",
                        new[] { new FbParameter("@id", explicitClientId) });
                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new InvoiceCustomerInfo
                        {
                            ClientId = Convert.ToInt32(r["ID_Client"]),
                            ClientName = r["Nom_Client"]?.ToString() ?? "",
                            Phone = r["Telephone"]?.ToString() ?? "",
                            Email = r["Email"]?.ToString() ?? ""
                        };
                    }
                }

                string cleanInv = (invoiceNo ?? "")
                    .Replace("Ticket_", "")
                    .Replace("Facture_", "")
                    .Replace("Invoice_", "")
                    .Trim();

                // 2. Query by invoice number in VentesG (Wholesale sales)
                if (!string.IsNullOrEmpty(cleanInv))
                {
                    var dt = await QueryAsync(@"
                        SELECT FIRST 1 c.ID_Client, c.Nom_Client, c.Telephone, c.Email
                        FROM VentesG vg
                        JOIN Clients c ON vg.ID_Client = c.ID_Client
                        WHERE vg.N_Facture = @inv AND vg.ID_Client > 0",
                        new[] { new FbParameter("@inv", cleanInv) });

                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new InvoiceCustomerInfo
                        {
                            ClientId = Convert.ToInt32(r["ID_Client"]),
                            ClientName = r["Nom_Client"]?.ToString() ?? "",
                            Phone = r["Telephone"]?.ToString() ?? "",
                            Email = r["Email"]?.ToString() ?? ""
                        };
                    }

                    // 3. Query by invoice number in VenteDetails
                    dt = await QueryAsync(@"
                        SELECT FIRST 1 c.ID_Client, c.Nom_Client, c.Telephone, c.Email
                        FROM VenteDetails vd
                        JOIN Clients c ON vd.ID_Client = c.ID_Client
                        WHERE vd.N_Facture = @inv AND vd.ID_Client > 0",
                        new[] { new FbParameter("@inv", cleanInv) });

                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new InvoiceCustomerInfo
                        {
                            ClientId = Convert.ToInt32(r["ID_Client"]),
                            ClientName = r["Nom_Client"]?.ToString() ?? "",
                            Phone = r["Telephone"]?.ToString() ?? "",
                            Email = r["Email"]?.ToString() ?? ""
                        };
                    }
                }

                // 4. Fallback: match by client name if known
                if (!string.IsNullOrWhiteSpace(explicitClientName) &&
                    !explicitClientName.Equals("Client Passager", StringComparison.OrdinalIgnoreCase) &&
                    !explicitClientName.Equals("زبون عابر", StringComparison.OrdinalIgnoreCase) &&
                    !explicitClientName.Equals("Passager", StringComparison.OrdinalIgnoreCase))
                {
                    var dt = await QueryAsync(@"
                        SELECT FIRST 1 ID_Client, Nom_Client, Telephone, Email
                        FROM Clients
                        WHERE LOWER(Nom_Client) = LOWER(@name) AND (IsActive IS NULL OR IsActive = 1)",
                        new[] { new FbParameter("@name", explicitClientName.Trim()) });

                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        return new InvoiceCustomerInfo
                        {
                            ClientId = Convert.ToInt32(r["ID_Client"]),
                            ClientName = r["Nom_Client"]?.ToString() ?? "",
                            Phone = r["Telephone"]?.ToString() ?? "",
                            Email = r["Email"]?.ToString() ?? ""
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[GetCustomerForInvoiceAsync] Error: {ex.Message}");
            }

            return null;
        }

        public static async Task SaveCustomerContactAsync(int clientId, string phone, string email)
        {
            if (clientId <= 0) return;
            try
            {
                EnsureGmailSettingsColumns();
                await ExecuteAsync(@"
                    UPDATE Clients 
                    SET Telephone = COALESCE(NULLIF(@phone, ''), Telephone),
                        Email = COALESCE(NULLIF(@email, ''), Email)
                    WHERE ID_Client = @id",
                    new FbParameter[]
                    {
                        new("@id", FbDbType.Integer) { Value = clientId },
                        new("@phone", FbDbType.VarChar, 50) { Value = (object?)phone?.Trim() ?? DBNull.Value },
                        new("@email", FbDbType.VarChar, 150) { Value = (object?)email?.Trim() ?? DBNull.Value }
                    });
            }
            catch { }
        }

        public class InvoiceFinancialSummary
        {
            public decimal Total { get; set; }
            public decimal Paid { get; set; }
            public decimal Remaining { get; set; }
            public decimal AncienCredit { get; set; }
            public decimal CreditApres { get; set; }
            public int ClientId { get; set; }
            public string ClientName { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Email { get; set; } = "";
        }

        public static async Task<InvoiceFinancialSummary> GetInvoiceFinancialsAsync(string invoiceNo, int clientId = 0, string clientName = "")
        {
            var summary = new InvoiceFinancialSummary
            {
                ClientId = clientId,
                ClientName = clientName ?? ""
            };

            string rawInv = (invoiceNo ?? "").Trim();
            string cleanInv = rawInv
                .Replace("Ticket_", "")
                .Replace("Facture_", "")
                .Replace("Invoice_", "")
                .Trim();

            // Strip date/timestamp suffix like _20261103_213000 or _20261103
            cleanInv = System.Text.RegularExpressions.Regex.Replace(cleanInv, @"_\d{8}(?:_\d{4,6})?$", "").Trim();
            string trimmedInv = cleanInv.TrimStart('0');
            if (string.IsNullOrEmpty(trimmedInv)) trimmedInv = cleanInv;

            if (string.IsNullOrEmpty(cleanInv)) return summary;

            try
            {
                // 1. Query VenteDetails strictly for this specific invoice
                var dtVd = await QueryAsync(@"
                    SELECT FIRST 1 
                        COALESCE(vd.Montant, 0) AS Montant,
                        COALESCE(vd.MONTANT_PAYE, 0) AS MontantPaye,
                        COALESCE(vd.MONTANT_RESTANT, 0) AS MontantRestant,
                        COALESCE(vd.ANCIEN_CREDIT, 0) AS AncienCredit,
                        COALESCE(vd.CREDIT_APRES, 0) AS CreditApres,
                        COALESCE(vd.ID_Client, 0) AS ClientID,
                        c.Nom_Client, c.Telephone, c.Email
                    FROM VenteDetails vd
                    LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                    WHERE vd.N_Facture = @inv 
                       OR vd.N_Facture = @rawInv 
                       OR vd.N_Facture = @trimmedInv",
                    new[] { 
                        new FbParameter("@inv", cleanInv),
                        new FbParameter("@rawInv", rawInv),
                        new FbParameter("@trimmedInv", trimmedInv)
                    });

                if (dtVd.Rows.Count > 0)
                {
                    var r = dtVd.Rows[0];
                    decimal montant = Convert.ToDecimal(r["Montant"]);
                    decimal montantPaye = Convert.ToDecimal(r["MontantPaye"]);
                    decimal montantRestant = Convert.ToDecimal(r["MontantRestant"]);
                    decimal ancienCredit = Convert.ToDecimal(r["AncienCredit"]);
                    decimal creditApres = Convert.ToDecimal(r["CreditApres"]);

                    summary.Total = montant;
                    summary.AncienCredit = ancienCredit;
                    summary.CreditApres = creditApres;

                    // Accurate Facture Settlement:
                    if (montantRestant > 0)
                    {
                        summary.Remaining = montantRestant;
                        summary.Paid = montantPaye > 0 ? montantPaye : Math.Max(0m, montant - montantRestant);
                    }
                    else if (montantPaye > 0)
                    {
                        summary.Paid = montantPaye;
                        summary.Remaining = montant > montantPaye ? (montant - montantPaye) : 0m;
                    }
                    else if (montant > 0)
                    {
                        // Paid in full at checkout (cash sale)
                        summary.Paid = montant;
                        summary.Remaining = 0m;
                    }

                    if (summary.CreditApres <= 0 && (summary.AncienCredit > 0 || summary.Remaining > 0))
                    {
                        summary.CreditApres = summary.AncienCredit + summary.Remaining;
                    }

                    int vdClientId = Convert.ToInt32(r["ClientID"]);
                    if (vdClientId > 0)
                    {
                        summary.ClientId = vdClientId;
                        if (string.IsNullOrWhiteSpace(summary.ClientName) || 
                            summary.ClientName == Strings.sale_retail_passenger || 
                            summary.ClientName == Strings.pos_no_client)
                        {
                            summary.ClientName = r["Nom_Client"]?.ToString() ?? "";
                        }
                        if (string.IsNullOrWhiteSpace(summary.Phone)) summary.Phone = r["Telephone"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(summary.Email)) summary.Email = r["Email"]?.ToString() ?? "";
                    }
                }

                // Check GetInvoiceDebtAsync fallback if AncienCredit was not found in VenteDetails
                if (summary.AncienCredit <= 0 && summary.CreditApres <= 0)
                {
                    var debt = await GetInvoiceDebtAsync("VenteDetails", cleanInv);
                    if (debt.HasValue)
                    {
                        summary.AncienCredit = debt.Value.AncienCredit;
                        summary.CreditApres = debt.Value.CreditApres;
                        if (summary.Paid <= 0 && debt.Value.MontantPaye > 0) summary.Paid = debt.Value.MontantPaye;
                        if (summary.Remaining <= 0 && debt.Value.MontantRestant > 0) summary.Remaining = debt.Value.MontantRestant;
                    }
                }

                // 2. Fallback for Total from VentesG if VenteDetails was not created yet or Montant was 0
                if (summary.Total <= 0)
                {
                    var dtVg = await QueryAsync(@"
                        SELECT 
                            COALESCE(SUM(vg.Quant * vg.Prix_Gros), 0) AS TotalAmount,
                            MAX(vg.ID_Client) AS ClientID
                        FROM VentesG vg
                        WHERE vg.N_Facture = @inv 
                           OR vg.N_Facture = @rawInv 
                           OR vg.N_Facture = @trimmedInv",
                        new[] { 
                            new FbParameter("@inv", cleanInv),
                            new FbParameter("@rawInv", rawInv),
                            new FbParameter("@trimmedInv", trimmedInv)
                        });

                    if (dtVg.Rows.Count > 0 && dtVg.Rows[0]["TotalAmount"] != DBNull.Value)
                    {
                        decimal vgTotal = Convert.ToDecimal(dtVg.Rows[0]["TotalAmount"]);
                        if (vgTotal > 0)
                        {
                            summary.Total = vgTotal;
                            if (summary.Remaining > 0)
                            {
                                if (summary.Paid <= 0) summary.Paid = Math.Max(0m, summary.Total - summary.Remaining);
                            }
                            else if (summary.Paid <= 0)
                            {
                                summary.Paid = summary.Total;
                                summary.Remaining = 0m;
                            }
                        }
                        if (summary.ClientId <= 0 && dtVg.Rows[0]["ClientID"] != DBNull.Value)
                        {
                            summary.ClientId = Convert.ToInt32(dtVg.Rows[0]["ClientID"]);
                        }
                    }
                }

                // 3. Retrieve Phone and Email only (for WhatsApp/Email delivery) if missing
                if (summary.ClientId > 0 && (string.IsNullOrWhiteSpace(summary.Phone) || string.IsNullOrWhiteSpace(summary.Email)))
                {
                    var dtCli = await QueryAsync(@"
                        SELECT FIRST 1 Telephone, Email, Nom_Client
                        FROM Clients
                        WHERE ID_Client = @id",
                        new[] { new FbParameter("@id", summary.ClientId) });

                    if (dtCli.Rows.Count > 0)
                    {
                        if (string.IsNullOrWhiteSpace(summary.Phone)) summary.Phone = dtCli.Rows[0]["Telephone"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(summary.Email)) summary.Email = dtCli.Rows[0]["Email"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(summary.ClientName) || summary.ClientName == Strings.sale_retail_passenger)
                        {
                            summary.ClientName = dtCli.Rows[0]["Nom_Client"]?.ToString() ?? "";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] GetInvoiceFinancialsAsync error: {ex.Message}");
            }

            return summary;
        }


    }
}
