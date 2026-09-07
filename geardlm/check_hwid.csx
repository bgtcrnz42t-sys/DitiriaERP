#r "System.Management.dll"
using System;
using System.Text;
using System.Security.Cryptography;
using System.Net.NetworkInformation;
using Microsoft.Win32;
using System.Management;

var parts = new System.Collections.Generic.List<string>();

try {
    var nics = NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up
            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
            && !n.Description.ToLower().Contains("virtual")
            && !n.Description.ToLower().Contains("vmware")
            && !n.Description.ToLower().Contains("hyper-v"))
        .ToList();
    if (nics.Count > 0) {
        string mac = BitConverter.ToString(nics[0].GetPhysicalAddress().GetAddressBytes());
        parts.Add(mac);
        Console.WriteLine("MAC: " + mac);
    }
} catch { }

try {
    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
    string guid = key?.GetValue("MachineGuid")?.ToString() ?? "";
    if (!string.IsNullOrEmpty(guid)) {
        parts.Add(guid);
        Console.WriteLine("MachineGuid: " + guid);
    }
} catch { }

try {
    using var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BaseBoard");
    foreach (var obj in searcher.Get()) {
        string serial = obj["SerialNumber"]?.ToString() ?? "";
        if (!string.IsNullOrEmpty(serial)) {
            parts.Add(serial);
            Console.WriteLine("Motherboard: " + serial);
        }
    }
} catch { }

string combined = string.Join("|", parts.Where(p => !string.IsNullOrEmpty(p)));
Console.WriteLine("Combined: " + combined);

using (SHA256 sha = SHA256.Create()) {
    byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(combined));
    string hwid = "NEXUS-" + BitConverter.ToString(hash).Replace("-", "").Substring(0, 16);
    Console.WriteLine("HWID: " + hwid);
}