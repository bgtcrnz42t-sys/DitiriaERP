using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Nexus.Resources;
using Nexus.Services;
using Nexus.Views;

namespace Nexus.Helpers
{
    public static class UnitHelper
    {
        public static List<UnitRow> LoadUnits()
        {
            try
            {
                var dt = DatabaseService.Query("SELECT ID_Unit, Unit, AcceptDecimal FROM Units ORDER BY Unit");
                var list = new List<UnitRow>();
                foreach (DataRow r in dt.Rows)
                {
                    list.Add(new UnitRow
                    {
                        Id = r["ID_Unit"] != DBNull.Value ? Convert.ToInt32(r["ID_Unit"]) : 0,
                        Name = r["Unit"]?.ToString() ?? "",
                        AllowDecimals = r["AcceptDecimal"] != DBNull.Value && Convert.ToBoolean(r["AcceptDecimal"])
                    });
                }
                return list;
            }
            catch
            {
                return new List<UnitRow>();
            }
        }

        public static List<string> GetUnitNames()
        {
            return LoadUnits().Select(u => u.Name).ToList();
        }

        public static List<string> GetLocalizedUnitNames()
        {
            return LoadUnits().Select(u => GetLocalizedName(u.Name)).ToList();
        }

        public static string GetEnglishName(string localizedName)
        {
            if (string.IsNullOrEmpty(localizedName)) return "";
            var units = LoadUnits();
            var match = units.FirstOrDefault(u =>
                string.Equals(GetLocalizedName(u.Name), localizedName, StringComparison.OrdinalIgnoreCase));
            return match?.Name ?? localizedName;
        }

        public static string GetLocalizedName(string unit)
        {
            if (string.IsNullOrEmpty(unit)) return unit;
            return unit.ToLowerInvariant() switch
            {
                "pcs" => Strings.unit_pcs,
                "kg" => Strings.unit_kg,
                "mètre" or "metre" => Strings.unit_metre,
                "litre" => Strings.unit_litre,
                "gramme" or "gram" => Strings.unit_gramme,
                _ => unit
            };
        }

        public static bool IsPieceUnit(string unit)
        {
            if (string.IsNullOrEmpty(unit)) return true;
            string u = unit.ToLowerInvariant();
            return u.Contains("pièce") || u.Contains("piece") || u.Contains("pcs") ||
                   u.Contains("unit") || u.Contains("boît") || u.Contains("boit") ||
                   u.Contains("carton") || u.Contains("box") || u.Contains("ÕäÏæÞ") ||
                   u.Contains("pack") || u.Contains("paquet") || u.Contains("sachet") ||
                   u == "unité" || u == "unite";
        }

        public static bool AllowDecimals(string unit)
        {
            if (string.IsNullOrEmpty(unit)) return false;
            var units = LoadUnits();
            var match = units.FirstOrDefault(u =>
                u.Name.Equals(unit, StringComparison.OrdinalIgnoreCase));
            return match?.AllowDecimals ?? !IsPieceUnit(unit);
        }

        public static decimal GetStep(string unit)
        {
            if (string.IsNullOrEmpty(unit) || IsPieceUnit(unit)) return 1.0m;
            string u = unit.ToLowerInvariant();
            if (u.Contains("litre") || u == "l") return 0.25m;
            if (u.Contains("kilo") || u == "kg") return 0.5m;
            if (u.Contains("mètre") || u.Contains("metre") || u == "m") return 0.5m;
            if ((u.Contains("gramme") || u == "g") && !u.Contains("kg")) return 50m;
            return 0.50m;
        }

        public static string FormatQuantity(decimal quantity, string unit)
        {
            if (!AllowDecimals(unit))
                return Math.Round(quantity, 0).ToString("N0");
            
            // Smart formatting: 11.00 -> 11, 10.50 -> 10.5, 10.66 -> 10.66
            return quantity.ToString("G29");
        }

        public static string DisplayQuantWithUnit(decimal quantity, string unit)
        {
            var localizedUnit = GetLocalizedName(unit);
            if (!AllowDecimals(unit))
                return $"{Math.Round(quantity, 0)} {localizedUnit}";
            
            // Smart formatting: 11.00 -> 11, 10.50 -> 10.5, 10.66 -> 10.66
            return $"{quantity.ToString("G29")} {localizedUnit}";
        }

        public static string QtyFormat(string unit)
        {
            return IsPieceUnit(unit) ? "N0" : "N2";
        }
    }
}
