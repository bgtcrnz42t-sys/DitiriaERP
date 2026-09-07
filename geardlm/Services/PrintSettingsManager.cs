using System;
using System.IO;
using System.Text.Json;

namespace Nexus.Services
{
    public static class PrintSettingsManager
    {
        private static readonly string _folderPath = DatabaseService.DataDir;

        private static readonly string _filePath = Path.Combine(_folderPath, "printsettings.json");

        private static DatabaseService.PrintSettings? _cached;

        public static DatabaseService.PrintSettings GetSettings()
        {
            if (_cached != null)
                return _cached;

            var settings = LoadFromFile();
            if (settings == null)
                settings = new DatabaseService.PrintSettings();

            _cached = settings;
            return settings;
        }

        public static void SaveSettings(DatabaseService.PrintSettings settings)
        {
            try
            {
                if (!Directory.Exists(_folderPath))
                    Directory.CreateDirectory(_folderPath);

                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_filePath, json);
                _cached = settings;
            }
            catch { }
        }

        public static void MigrateFromDb()
        {
            if (File.Exists(_filePath))
                return;

            var dbSettings = DatabaseService.GetPrintSettings();
            dbSettings.DisableLogo = false;
            SaveSettings(dbSettings);
        }

        private static DatabaseService.PrintSettings? LoadFromFile()
        {
            try
            {
                if (!File.Exists(_filePath))
                    return null;

                string json = File.ReadAllText(_filePath);
                return JsonSerializer.Deserialize<DatabaseService.PrintSettings>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
