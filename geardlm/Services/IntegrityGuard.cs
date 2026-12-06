using System;
using System.Reflection;

namespace Nexus.Services
{
    /// <summary>
    /// High-performance, zero-latency startup integrity and anti-tamper enforcement.
    /// Executes in &lt; 2ms before WPF initializes.
    /// </summary>
    public static class IntegrityGuard
    {
        // Authentic Strong-Name Public Key Token for Nexus (8-byte binary digest)
        private static readonly byte[] ExpectedPublicKeyToken = [0xc9, 0xf2, 0x33, 0x22, 0x1d, 0x58, 0x44, 0x28];

        private static bool _isEnforced;

        public static void Enforce()
        {
            if (_isEnforced) return;
            _isEnforced = true;

            // 1. Verify Strong Name Signature / Public Key Token
            if (!VerifyStrongName())
            {
                Environment.FailFast("Integrity Error: Assembly signature is corrupted or tampered (0xSEC01).");
            }

            // 2. Verify Native Core Presence and Heartbeat
            if (!NativeBridge.IsNativeCoreAvailable)
            {
                Environment.FailFast("Integrity Error: Core security module missing or invalid (0xSEC02).");
            }

            // 3. Verify Cryptographic Round-Trip via Native Core
            if (!VerifyNativeCrypto())
            {
                Environment.FailFast("Integrity Error: Cryptographic core verification failure (0xSEC03).");
            }

#if !DEBUG
            // 4. Anti-Debugger Probe (Active in Release builds)
            if (NativeBridge.IsDebuggerDetected())
            {
                Environment.FailFast("Security Alert: Unauthorized debugging or inspection tool detected (0xSEC04).");
            }
#endif
        }

        public static bool VerifyStrongName()
        {
            try
            {
                byte[]? tokenBytes = typeof(IntegrityGuard).Assembly.GetName().GetPublicKeyToken();
                if (tokenBytes == null || tokenBytes.Length != 8) return false;

                for (int i = 0; i < 8; i++)
                {
                    if (tokenBytes[i] != ExpectedPublicKeyToken[i]) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool VerifyNativeCrypto()
        {
            try
            {
                const string testPayload = "DITIRIA_SHIELD_2026";
                const string testKey = "DITIRIA_INTEGRITY_SALT";

                string? cipher = NativeBridge.Encrypt(testPayload, testKey);
                if (string.IsNullOrEmpty(cipher)) return false;

                string? plain = NativeBridge.Decrypt(cipher, testKey);
                return string.Equals(plain, testPayload, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }
    }
}
