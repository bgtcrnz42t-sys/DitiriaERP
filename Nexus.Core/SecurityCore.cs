using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Nexus.Core;

/// <summary>
/// NexusCore — Native AOT Security Engine.
/// Compiled to raw x64 machine code. No IL bytecode. No metadata.
/// ILSpy / dnSpy show: "This file does not contain a managed assembly."
/// </summary>
public static class SecurityCore
{
    // ─────────────────────────────────────────────────────────────────
    // EXPORT 1: Generate Hardware ID
    // Called from Nexus.dll via P/Invoke to get the machine fingerprint.
    // ─────────────────────────────────────────────────────────────────
    [UnmanagedCallersOnly(EntryPoint = "Core_GetHwid")]
    public static unsafe int Core_GetHwid(byte* outBuffer, int bufferLen)
    {
        try
        {
            string hwid = ComputeHwid();
            byte[] bytes = Encoding.UTF8.GetBytes(hwid);
            int len = Math.Min(bytes.Length, bufferLen - 1);
            for (int i = 0; i < len; i++)
                outBuffer[i] = bytes[i];
            outBuffer[len] = 0;
            return 1; // success
        }
        catch
        {
            return 0; // failure
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // EXPORT 2: Validate License File
    // Returns: 1=Valid/Trial, 2=Wholesale/Retail, 0=Invalid/Tampered
    // Also writes the DaysRemaining (for trial) into *outDays.
    // ─────────────────────────────────────────────────────────────────
    [UnmanagedCallersOnly(EntryPoint = "Core_ValidateLicense")]
    public static unsafe int Core_ValidateLicense(byte* licensePathUtf8, int* outDays)
    {
        try
        {
            string path = ReadUtf8String(licensePathUtf8);
            if (!File.Exists(path)) return 0;

            byte[] fileData = File.ReadAllBytes(path);

            // Step 1: Verify the RSA-2048 digital signature embedded in the file.
            // The first 256 bytes are the RSA signature; the rest is the payload.
            if (fileData.Length < 257) return 0;

            byte[] signature = fileData[..256];
            byte[] payload   = fileData[256..];

            bool sigValid = VerifyRsaSignature(payload, signature);
            if (!sigValid) return 0;

            // Step 2: Parse the payload (simple key=value format).
            string content = Encoding.UTF8.GetString(payload);
            var fields = ParseFields(content);

            // Step 3: Verify the HWID binding.
            if (fields.TryGetValue("HWID", out string? storedHwid))
            {
                string myHwid = ComputeHwid();
                if (!string.Equals(storedHwid, myHwid, StringComparison.OrdinalIgnoreCase))
                    return 0; // Hardware mismatch
            }

            // Step 4: Check license type & expiration.
            fields.TryGetValue("Type", out string? licType);
            fields.TryGetValue("Expires", out string? expiresStr);

            if (licType == "Trial")
            {
                int daysLeft = 0;
                if (expiresStr != null && DateTime.TryParse(expiresStr, out DateTime exp))
                    daysLeft = Math.Max(0, (int)(exp.ToUniversalTime() - DateTime.UtcNow).TotalDays);

                if (outDays != null) *outDays = daysLeft;
                return daysLeft > 0 ? 1 : 0; // 1 = active trial
            }

            if (licType is "Wholesale" or "Retail" or "Pro")
            {
                if (outDays != null) *outDays = 9999;
                return 2; // fully activated
            }

            return 0;
        }
        catch
        {
            return 0;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // EXPORT 3: Anti-Debugger Check
    // Returns 1 if no debugger is detected, 0 if dnSpy/x64dbg is attached.
    // ─────────────────────────────────────────────────────────────────
    [UnmanagedCallersOnly(EntryPoint = "Core_IsClean")]
    public static int Core_IsClean()
    {
        try
        {
            // Check 1: Managed debugger
            if (System.Diagnostics.Debugger.IsAttached) return 0;

            // Check 2: Windows native debugger (detects x64dbg, WinDbg, dnSpy attach)
            if (IsDebuggerPresentNative()) return 0;

            // Check 3: Remote debugger (detects dnSpy attached to process)
            if (IsRemoteDebuggerPresentNative()) return 0;

            return 1; // Clean — no debugger found
        }
        catch
        {
            return 1; // Fail open (don't break legitimate users on error)
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // EXPORT 4: Anti-Tamper — Verify the Nexus.dll has not been patched.
    // Pass the expected SHA-256 hash (hex string) of Nexus.dll.
    // Returns 1 if file is intact, 0 if file was modified (dnSpy Save Module).
    // ─────────────────────────────────────────────────────────────────
    [UnmanagedCallersOnly(EntryPoint = "Core_VerifyIntegrity")]
    public static unsafe int Core_VerifyIntegrity(byte* dllPathUtf8, byte* expectedHashUtf8)
    {
        try
        {
            string dllPath      = ReadUtf8String(dllPathUtf8);
            string expectedHash = ReadUtf8String(expectedHashUtf8);

            if (!File.Exists(dllPath)) return 0;

            byte[] fileBytes  = File.ReadAllBytes(dllPath);
            byte[] hashBytes  = SHA256.HashData(fileBytes);
            string actualHash = Convert.ToHexString(hashBytes);

            return string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }
        catch
        {
            return 0;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // EXPORT 5: Get Nexus.dll SHA-256 hash (used at build time to record
    // the expected hash which is then embedded into the app).
    // ─────────────────────────────────────────────────────────────────
    [UnmanagedCallersOnly(EntryPoint = "Core_HashDll")]
    public static unsafe int Core_HashDll(byte* dllPathUtf8, byte* outHashBuffer, int bufferLen)
    {
        try
        {
            string path = ReadUtf8String(dllPathUtf8);
            if (!File.Exists(path)) return 0;

            byte[] hash    = SHA256.HashData(File.ReadAllBytes(path));
            string hexHash = Convert.ToHexString(hash);
            byte[] bytes   = Encoding.UTF8.GetBytes(hexHash);
            int len        = Math.Min(bytes.Length, bufferLen - 1);

            for (int i = 0; i < len; i++)
                outHashBuffer[i] = bytes[i];
            outHashBuffer[len] = 0;
            return 1;
        }
        catch { return 0; }
    }

    // ─────────────────────────────────────────────────────────────────
    // PRIVATE IMPLEMENTATION (compiled to machine code, invisible in dnSpy)
    // ─────────────────────────────────────────────────────────────────

    private static string ComputeHwid()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            string guid = key?.GetValue("MachineGuid")?.ToString() ?? "";
            if (!string.IsNullOrEmpty(guid))
            {
                byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(guid));
                return "NEXUS-" + Convert.ToHexString(hash)[..16];
            }
        }
        catch { }

        byte[] fb = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName));
        return "NEXUS-" + Convert.ToHexString(fb)[..16];
    }

    private static bool VerifyRsaSignature(byte[] data, byte[] signature)
    {
        try
        {
            // RSA-2048 public key (only the public key — private key stays on your server)
            const string publicKeyPem =
                "MIIBCgKCAQEAs01CZrKksPCHsurEkUBJM/5l4nSHycst+XGVFx+kAixWy7QepvUG" +
                "q2zrk+3Qaw1LoGc85HYkibUxkhMqsrIonHwjDM5OubiQ5n7lJNzbCFpYf/yOJgbF" +
                "tipqtppKY63XLmUmfqAj4DoSNLI4I/6vmE/NW6ZtoyntoKS3yCEw57BbLmewC3Fle" +
                "KSlZqdNAaZBGH3MgfM93QeN9KBvKVrtsP/FW7vtIWAzc9Ma6KCQJDJyuhgVyEKTOb" +
                "24qaJNEeaC9evdmnMOkBeCxG5a6QJbBVYuw2lFcJHsrk99JqucaGQIA41WfWHH3Hf" +
                "IpWx5XezrQwlSiybHz0UzSMjjI30EHQIDAQAB";

            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyPem), out _);
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch
        {
            return false;
        }
    }

    private static unsafe string ReadUtf8String(byte* ptr)
    {
        if (ptr == null) return "";
        int len = 0;
        while (ptr[len] != 0) len++;
        return Encoding.UTF8.GetString(ptr, len);
    }

    private static Dictionary<string, string> ParseFields(string content)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq > 0)
                dict[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return dict;
    }

    // ─── Windows API P/Invokes (compiled to machine code, run natively) ───

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsDebuggerPresent();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CheckRemoteDebuggerPresent(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] ref bool isDebuggerPresent);

    private static bool IsDebuggerPresentNative() => IsDebuggerPresent();

    private static bool IsRemoteDebuggerPresentNative()
    {
        bool present = false;
        CheckRemoteDebuggerPresent(GetCurrentProcess(), ref present);
        return present;
    }
}
