using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ZXing;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Nexus.Services
{
    /// <summary>Generates LAN connection URLs and QR codes using ZXing.Net.</summary>
    public static class QrCodeService
    {
        public static string GetDeviceHostname()
        {
            return Environment.MachineName;
        }

        public static string GetLocalIpAddress()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return ip.ToString();
                    }
                }
            }
            catch
            {
                // Ignore
            }
            return "127.0.0.1";
        }

        public static string GenerateSecureQrUrl(bool cloudMode = false, string? customGateway = null)
        {
            var apiKey = Uri.EscapeDataString(DatabaseService.GetMobileSecret());
            if (cloudMode)
            {
                var hwid = Uri.EscapeDataString(LicenseService.HWID);
                var gateway = customGateway ?? CloudTunnelService.GatewayUrl;
                if (string.IsNullOrWhiteSpace(gateway))
                    gateway = "https://gateway.imadslm7.workers.dev";
                if (!gateway.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    gateway = "https://" + gateway;
                return $"{gateway.TrimEnd('/')}/api/mobile/connect?shop={hwid}&key={apiKey}";
            }
            var ip = GetLocalIpAddress();
            var port = ApiHostService.ActivePort;
            return $"https://{ip}:{port}/api/mobile/connect?key={apiKey}";
        }

        /// <summary>Generates a QR code Bitmap at the requested pixel size.</summary>
        public static Bitmap GenerateQrCode(string url, int size = 300)
        {
            int targetSize = Math.Clamp(size, 64, 1200);
            string payload = string.IsNullOrEmpty(url) ? " " : url;

            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new QrCodeEncodingOptions
                {
                    Width = targetSize,
                    Height = targetSize,
                    Margin = 1,
                    ErrorCorrection = ErrorCorrectionLevel.Q,
                    CharacterSet = "UTF-8"
                }
            };

            var pixelData = writer.Write(payload);
            var bitmap = new Bitmap(pixelData.Width, pixelData.Height, PixelFormat.Format32bppRgb);
            var rect = new Rectangle(0, 0, pixelData.Width, pixelData.Height);
            var bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                int rowBytes = pixelData.Width * 4;
                if (bitmapData.Stride == rowBytes)
                {
                    Marshal.Copy(pixelData.Pixels, 0, bitmapData.Scan0, pixelData.Pixels.Length);
                }
                else
                {
                    for (int y = 0; y < pixelData.Height; y++)
                    {
                        Marshal.Copy(pixelData.Pixels, y * rowBytes, IntPtr.Add(bitmapData.Scan0, y * bitmapData.Stride), rowBytes);
                    }
                }
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
            }

            return bitmap;
        }

        /// <summary>Generates a PNG-encoded QR code byte array scaled cleanly from module size.</summary>
        public static byte[] GenerateQrCodePng(string url, int pixelsPerModule = 10)
        {
            int pixelSize = Math.Clamp(pixelsPerModule * 33, 160, 1200);
            using var bitmap = GenerateQrCode(url, pixelSize);
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }
}
