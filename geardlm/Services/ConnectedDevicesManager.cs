using System;
using System.Collections.Generic;
using System.Linq;

namespace Nexus.Services
{
    public class ConnectedDevice
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string IpAddress { get; set; } = "";
        public DateTime ConnectedAt { get; set; }
        public DateTime LastActivity { get; set; }
        public string JwtToken { get; set; } = "";
        public bool IsActive => (DateTime.Now - LastActivity).TotalMinutes < 10;
    }

    public static class ConnectedDevicesManager
    {
        private static readonly Dictionary<string, ConnectedDevice> _devices = new Dictionary<string, ConnectedDevice>();
        private static readonly object _lock = new object();

        public static void RegisterDevice(string deviceId, string deviceName, string ipAddress, string jwtToken)
        {
            lock (_lock)
            {
                _devices[deviceId] = new ConnectedDevice
                {
                    DeviceId = deviceId,
                    DeviceName = string.IsNullOrEmpty(deviceName) ? $"Device {_devices.Count + 1}" : deviceName,
                    IpAddress = ipAddress,
                    ConnectedAt = DateTime.Now,
                    LastActivity = DateTime.Now,
                    JwtToken = jwtToken
                };
            }
        }

        public static void UpdateActivity(string deviceId)
        {
            lock (_lock)
            {
                if (_devices.TryGetValue(deviceId, out var device))
                {
                    device.LastActivity = DateTime.Now;
                }
            }
        }

        public static void RemoveDevice(string deviceId)
        {
            lock (_lock)
            {
                _devices.Remove(deviceId);
            }
        }

        public static List<ConnectedDevice> GetActiveDevices()
        {
            lock (_lock)
            {
                CleanupInactiveDevices();
                return _devices.Values.Where(d => d.IsActive).ToList();
            }
        }

        public static List<ConnectedDevice> GetAllDevices()
        {
            lock (_lock)
            {
                CleanupInactiveDevices();
                return _devices.Values.ToList();
            }
        }

        public static int ActiveDeviceCount => GetActiveDevices().Count;

        public static bool IsTokenValid(string jwtToken)
        {
            lock (_lock)
            {
                return _devices.Values.Any(d => d.JwtToken == jwtToken && d.IsActive);
            }
        }

        public static void UpdateActivityByToken(string jwtToken)
        {
            lock (_lock)
            {
                var device = _devices.Values.FirstOrDefault(d => d.JwtToken == jwtToken);
                if (device != null)
                    device.LastActivity = DateTime.Now;
            }
        }

        public static void RemoveDeviceByToken(string jwtToken)
        {
            lock (_lock)
            {
                var key = _devices.FirstOrDefault(d => d.Value.JwtToken == jwtToken).Key;
                if (key != null)
                    _devices.Remove(key);
            }
        }

        private static void CleanupInactiveDevices()
        {
            var inactiveDevices = _devices.Where(d => !d.Value.IsActive).Select(d => d.Key).ToList();
            foreach (var deviceId in inactiveDevices)
            {
                _devices.Remove(deviceId);
            }
        }
    }
}
