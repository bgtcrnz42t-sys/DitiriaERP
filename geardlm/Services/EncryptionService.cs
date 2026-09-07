using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Nexus.Services
{
    public static class EncryptionService
    {
        private static readonly byte[] DefaultKey;

        static EncryptionService()
        {
            DefaultKey = GenerateMachineKey();
        }

        private static byte[] GenerateMachineKey()
        {
            try
            {
                string guid = "";
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                if (key != null) guid = key.GetValue("MachineGuid")?.ToString() ?? "";

                string source = string.IsNullOrEmpty(guid) ? Environment.MachineName : guid;
                source += "|GearDLM-AES-SALT";

                using var sha = SHA256.Create();
                return sha.ComputeHash(Encoding.UTF8.GetBytes(source)).Take(32).ToArray();
            }
            catch
            {
                using var sha = SHA256.Create();
                return sha.ComputeHash(Encoding.UTF8.GetBytes("GearDLM-FALLBACK-" + Environment.MachineName)).Take(32).ToArray();
            }
        }

        private static byte[] GetKeyBytes(string key)
        {
            using (var sha256 = SHA256.Create())
            {
                return sha256.ComputeHash(Encoding.UTF8.GetBytes(key)).Take(32).ToArray();
            }
        }

        public static string Encrypt(string plainText)
        {
            return Encrypt(plainText, DefaultKey);
        }

        public static string Encrypt(string plainText, string key)
        {
            return Encrypt(plainText, GetKeyBytes(key));
        }

        private static string Encrypt(string plainText, byte[] key)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = key;
                aes.GenerateIV(); // Random IV each time
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
                var plainBytes = Encoding.UTF8.GetBytes(plainText);

                using (var ms = new MemoryStream())
                {
                    // Prepend IV to ciphertext
                    ms.Write(aes.IV, 0, aes.IV.Length);
                    using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
                    {
                        cs.Write(plainBytes, 0, plainBytes.Length);
                        cs.FlushFinalBlock();
                    }
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
        }

        public static string? Decrypt(string cipherText)
        {
            return Decrypt(cipherText, DefaultKey);
        }

        public static string? Decrypt(string cipherText, string key)
        {
            return Decrypt(cipherText, GetKeyBytes(key));
        }

        private static string? Decrypt(string cipherText, byte[] key)
        {
            try
            {
                var cipherBytes = Convert.FromBase64String(cipherText);
                if (cipherBytes.Length < 16) return null;

                using (var aes = Aes.Create())
                {
                    aes.Key = key;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;

                    // Extract IV from first 16 bytes
                    var iv = new byte[16];
                    Buffer.BlockCopy(cipherBytes, 0, iv, 0, 16);
                    aes.IV = iv;

                    var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
                    var encryptedData = new byte[cipherBytes.Length - 16];
                    Buffer.BlockCopy(cipherBytes, 16, encryptedData, 0, encryptedData.Length);

                    using (var ms = new MemoryStream(encryptedData))
                    {
                        using (var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read))
                        {
                            using (var reader = new StreamReader(cs))
                            {
                                return reader.ReadToEnd();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Decryption error: " + ex.Message);
                return null;
            }
        }
    }
}
