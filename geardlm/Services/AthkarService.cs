using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nexus.Services
{
    public class Thker
    {
        public int id { get; set; }
        public string text { get; set; } = "";
        public string category { get; set; } = "general";
    }

    public static class AthkarService
    {
        private static List<Thker> _athkar = new List<Thker>();
        private static readonly Random _random = new Random();
        
        // Fallback athkar in case JSON is missing
        private static readonly List<Thker> _fallbackAthkar = new List<Thker>
        {
            new Thker { id = 0, text = "سبحان الله وبحمده" },
            new Thker { id = 0, text = "أستغفر الله وأتوب إليه" },
            new Thker { id = 0, text = "اللهم صلِّ على محمد" }
        };

        static AthkarService()
        {
            LoadAthkar();
        }

        public static void LoadAthkar()
        {
            try
            {
                string filePath = Path.Combine(DatabaseService.DataDir, "athkar.json");
                if (File.Exists(filePath))
                {
                    string json = File.ReadAllText(filePath);
                    _athkar = JsonSerializer.Deserialize<List<Thker>>(json) ?? _fallbackAthkar;
                }
                else
                {
                    _athkar = _fallbackAthkar;
                }
            }
            catch
            {
                _athkar = _fallbackAthkar;
            }
        }

        public static string GetRandomThker()
        {
            if (_athkar.Count == 0) return "سبحان الله";
            int index = _random.Next(_athkar.Count);
            return _athkar[index].text;
        }
    }
}
