using Aegis;
using Aegis.Interfaces;
using Aegis.Models.License;
using Aegis.Models.Utils;
using Aegis.Utilities;
using Microsoft.Win32;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Services
{
    public enum LicenseStatus
    {
        Unlicensed,
        Trial,
        Pro,

        Expired,
        Tampered
    }

    public class GearDLMHardwareIdentifier : IHardwareIdentifier
    {
        public string GetHardwareIdentifier() => LicenseService.HWID;
        public bool ValidateHardwareIdentifier(string hardwareId) => LicenseService.HWID == hardwareId;
    }

    public class LicenseService
    {
        private const int TRIAL_DAYS = 7;
        public const int TRIAL_MAX_PRODUCTS = 120;
        public const int TRIAL_MAX_INVOICES = 120;

        private static readonly string AppDataDir = DatabaseService.DataDir;
        private static readonly string LicensePath = Path.Combine(AppDataDir, "license.bin");

        public static LicenseStatus Status { get; private set; } = LicenseStatus.Unlicensed;
        public static string HWID { get; private set; } = "";
        public static int DaysRemaining { get; private set; } = 0;
        public static string LicenseType => "Pro";
        public static bool IsActivated => Status == LicenseStatus.Pro;

        // Public key only — private key is NEVER in the client app
        private const string PUBLIC_KEY = "MIIBCgKCAQEAs01CZrKksPCHsurEkUBJM/5l4nSHycst+XGVFx+kAixWy7QepvUGq2zrk+3Qaw1LoGc85HYkibUxkhMqsrIonHwjDM5OubiQ5n7lJNzbCFpYf/yOJgbFtIpqtppKY63XLmUmfqAj4DoSNLI4I/6vmE/NW6ZtoyntoKS3yCEw57BbLmewC3FleKSlZqdNAaZBGH3MgfM93QeN9KBvKVrtsP/FW7vtIWAzc9Ma6KCQJDJyuhgVyEKTOb24qaJNEeaC9evdmnMOkBeCxG5a6QJbBVYuw2lFcJHsrk99JqucaGQIA41WfWHH3HfIpWx5XezrQwlSiybHz0UzSMjjI30EHQIDAQAB";

        static LicenseService()
        {
            HWID = GenerateHWID();

            LicenseUtils.LoadLicensingSecrets(new LicensingSecrets
            {
                PublicKey = PUBLIC_KEY,
                PrivateKey = ""
            });

            LicenseManager.SetHardwareIdentifier(new GearDLMHardwareIdentifier());
        }

        public static void Initialize()
        {
            // Anti-debugger probe: if dnSpy/x64dbg is attached, silently flag as tampered
            if (NativeBridge.IsDebuggerDetected())
            {
                Status = LicenseStatus.Tampered;
                return;
            }
            try
            {
                Directory.CreateDirectory(AppDataDir);

                if (!File.Exists(LicensePath))
                {
                    Status = LicenseStatus.Unlicensed;
                    return;
                }

                var result = Task.Run(() => LicenseManager.LoadLicenseAsync(LicensePath)).GetAwaiter().GetResult();
                var lics = result.License;

                if (lics != null && (result.Status == Aegis.Enums.LicenseStatus.Valid || result.Status == Aegis.Enums.LicenseStatus.Expired))
                {
                    string type = GetFeature(lics, "LicenseType");

                    if (type == "Trial" && (result.Status == Aegis.Enums.LicenseStatus.Expired ||
                        (lics.ExpirationDate.HasValue && lics.ExpirationDate.Value < DateTime.UtcNow)))
                    {
                        Status = LicenseStatus.Expired;
                        DaysRemaining = 0;
                    }
                    else if (type == "Trial")
                    {
                        Status = LicenseStatus.Trial;
                        DaysRemaining = lics.ExpirationDate.HasValue
                            ? Math.Max(0, (int)(lics.ExpirationDate.Value - DateTime.UtcNow).TotalDays)
                            : TRIAL_DAYS;
                    }
                    else if (type == "Wholesale" || type == "Retail" || type == "Pro")
                    {
                        Status = LicenseStatus.Pro;
                    }
                    else
                    {
                        Status = LicenseStatus.Tampered;
                    }
                }
                else
                {
                    Status = LicenseStatus.Tampered;
                }

                // Cryptographic token binding: only genuine Aegis validation sets this
                if (Status == LicenseStatus.Pro || Status == LicenseStatus.Trial)
                {
                    DatabaseService.SetLicenseIntegrityToken(
                        EncryptionService.Encrypt($"DITIRIA-OK-{HWID}-{(int)Status}"));
                }
                else
                {
                    DatabaseService.SetLicenseIntegrityToken("");
                }
            }
            catch
            {
                Status = LicenseStatus.Tampered;
            }
        }

        public static bool Activate(string base64License)
        {
            try
            {
                byte[] data = Convert.FromBase64String(base64License);
                File.WriteAllBytes(LicensePath, data);
                File.SetAttributes(LicensePath, FileAttributes.Hidden);

                Initialize();

                if (Status == LicenseStatus.Tampered || Status == LicenseStatus.Unlicensed)
                {
                    try { File.Delete(LicensePath); } catch { }
                    Status = LicenseStatus.Unlicensed;
                    return false;
                }
                return true;
            }
            catch
            {
                try { File.Delete(LicensePath); } catch { }
                Status = LicenseStatus.Unlicensed;
                return false;
            }
        }

        public static bool CheckProductLimit()
        {
            if (Status == LicenseStatus.Trial)
            {
                var dt = DatabaseService.Query("SELECT COUNT(*) as cnt FROM Stock");
                if (dt.Rows.Count > 0 && Convert.ToInt32(dt.Rows[0]["cnt"]) > TRIAL_MAX_PRODUCTS)
                    return false;
            }
            return true;
        }

        public static bool CheckInvoiceLimit()
        {
            if (Status == LicenseStatus.Trial)
            {
                var dt = DatabaseService.Query(@"
                    SELECT (SELECT COUNT(*) FROM VenteDetails WHERE Date_Vente >= CURRENT_DATE) +
                           (SELECT COUNT(*) FROM AchatDetails WHERE Date_Achat >= CURRENT_DATE) as total FROM RDB$DATABASE");
                if (dt.Rows.Count > 0)
                {
                    int total = Convert.ToInt32(dt.Rows[0]["total"]);
                    if (total > TRIAL_MAX_INVOICES)
                        return false;
                }
            }
            return true;
        }

        private static string GetFeature(BaseLicense lic, string name)
        {
            if (lic?.Features?.ContainsKey(name) == true && lic.Features[name] != null)
                return lic.Features[name].AsString() ?? "";
            return "";
        }

        /// <summary>
        /// Normalizes any hardware fingerprint (including native core output prefixed with NEXUS-)
        /// to the unified Ditiria prefix (<c>DITIRIA-...</c>).
        /// </summary>
        public static string FormatDitiriaHwid(string rawHwid)
        {
            if (string.IsNullOrWhiteSpace(rawHwid))
                return "DITIRIA-UNKNOWN";

            string trimmed = rawHwid.Trim();
            if (trimmed.StartsWith("DITIRIA-", StringComparison.OrdinalIgnoreCase))
                return "DITIRIA-" + trimmed.Substring("DITIRIA-".Length);
            if (trimmed.StartsWith("NEXUS-", StringComparison.OrdinalIgnoreCase))
                return "DITIRIA-" + trimmed.Substring("NEXUS-".Length);
            return "DITIRIA-" + trimmed;
        }

        private static string GenerateHWID()
        {
            try
            {
                string? nativeHwid = NativeBridge.GetHWID();
                if (!string.IsNullOrEmpty(nativeHwid))
                    return FormatDitiriaHwid(nativeHwid);
            }
            catch { }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    string guid = key?.GetValue("MachineGuid")?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(guid))
                    {
                        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(guid));
                        return "DITIRIA-" + BitConverter.ToString(hash).Replace("-", "").Substring(0, 16);
                    }
                }
            }
            catch { }

            byte[] fb = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName));
            return "DITIRIA-" + BitConverter.ToString(fb).Replace("-", "").Substring(0, 16);
        }
    }
}
