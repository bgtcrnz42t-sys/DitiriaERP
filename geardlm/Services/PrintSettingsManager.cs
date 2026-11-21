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

            DatabaseService.PrintSettings? settings = null;

            // 1. Try loading from Database (Single Source of Truth)
            try
            {
                string? dbJson = DatabaseService.GetPrintSettingsJsonFromDb();
                if (!string.IsNullOrWhiteSpace(dbJson))
                {
                    settings = JsonSerializer.Deserialize<DatabaseService.PrintSettings>(dbJson);
                }
            }
            catch { }

            // 2. Fallback to local JSON file
            if (settings == null)
            {
                settings = LoadFromFile();
                if (settings != null)
                {
                    // Migrate file settings to DB so DB is initialized
                    try
                    {
                        string fileJson = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                        DatabaseService.SavePrintSettingsJsonToDb(fileJson);
                    }
                    catch { }
                }
            }

            // 3. Defaults if neither exists
            if (settings == null)
            {
                settings = new DatabaseService.PrintSettings();
                try
                {
                    string defaultJson = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                    DatabaseService.SavePrintSettingsJsonToDb(defaultJson);
                }
                catch { }
            }

            _cached = settings;
            return settings;
        }

        public static void SaveSettings(DatabaseService.PrintSettings settings)
        {
            try
            {
                _cached = settings;
                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });

                // 1. Save to Database (Centralized)
                DatabaseService.SavePrintSettingsJsonToDb(json);

                // 2. Save to local file as backup / offline cache
                if (!Directory.Exists(_folderPath))
                    Directory.CreateDirectory(_folderPath);

                File.WriteAllText(_filePath, json);
            }
            catch { }
        }

        public static void InvalidateCache()
        {
            _cached = null;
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
