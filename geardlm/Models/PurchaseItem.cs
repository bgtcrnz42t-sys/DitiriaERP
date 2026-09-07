namespace Nexus.Models;

using Nexus.Helpers;

public class PurchaseItem
{
    public string Reference { get; set; } = "";
    public string CodeBarres { get; set; } = "";
    public string Designation { get; set; } = "";
    public string Marque { get; set; } = "";
    public string Category { get; set; } = "";
    public string Unit { get; set; } = "";
    public string UnitDisplay => UnitHelper.GetLocalizedName(Unit);
    public decimal Qty { get; set; }
    public decimal Price { get; set; }
    public decimal PrixGros { get; set; }
    public decimal PrixDetail { get; set; }
    public decimal Total => Qty * Price;
    public decimal? StockMin { get; set; }
    public decimal? Tva { get; set; }
    public DateTime? DatePeremption { get; set; }

    public string DatePeremptionDisplay => DatePeremption?.ToString("dd/MM/yyyy") ?? "";
    public string StockMinDisplay => StockMin?.ToString("0.#") ?? "";
    public string TvaDisplay => Tva?.ToString("0.#") ?? "";
}
