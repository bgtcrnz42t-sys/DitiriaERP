using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using QRCoder;


namespace Nexus.Services
{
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

        public static string GenerateSecureQrUrl()
        {
            var ip = GetLocalIpAddress();
            var apiKey = Uri.EscapeDataString(DatabaseService.GetMobileSecret());
            var port = ApiHostService.ActivePort;
            return $"https://{ip}:{port}/api/mobile/connect?key={apiKey}";
        }

        public static Bitmap GenerateQrCode(string url, int size = 300)
        {
            using (var qrGenerator = new QRCodeGenerator())
            {
                using (var qrData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q))
                {
                    using (var qrCode = new QRCode(qrData))
                    {
                        return qrCode.GetGraphic(size);
                    }
                }
            }
        }

        public static byte[] GenerateQrCodePng(string url, int pixelsPerModule = 10)
        {
            using (var qrGenerator = new QRCodeGenerator())
            {
                using (var qrData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q))
                {
                    using (var qrCode = new PngByteQRCode(qrData))
                    {
                        return qrCode.GetGraphic(pixelsPerModule);
                    }
                }
            }
        }

        public static byte[] BitmapToByteArray(Bitmap bitmap)
        {
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                return stream.ToArray();
            }
        }
    }
}
