using System;
using System.Collections.Generic;
using Nexus.Helpers;
using System.ComponentModel;

namespace Nexus.Reports
{
    public class ShopInfo
    {
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public string Website { get; set; } = "";
        public string FooterText { get; set; } = "";
        public string LogoPath { get; set; } = "";
        public byte[]? LogoBytes { get; set; }
        public bool ShowLogo { get; set; } = true;
        public string TaxId { get; set; } = "";
        public string ICE { get; set; } = "";
        public string RC { get; set; } = "";
        public string NIS { get; set; } = "";
    }

    public class ProductPurchaseItem
    {
        public string InvoiceNo { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public string Supplier { get; set; } = "";
        public string SupplierNIF { get; set; } = "";
        public string SuppICE { get; set; } = "";
        public string SuppRC { get; set; } = "";
        public string SuppNIS { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal Total => Qty * Price;
        public string Unit { get; set; } = "";
        public DateTime Date { get; set; }
        public decimal AncienCredit { get; set; }
        public decimal MontantPaye { get; set; }
        public decimal CreditApres { get; set; }
        public decimal MontantRestant { get; set; }
    }

    public class WholesaleSaleItem
    {
        public string InvoiceNo { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public string Client { get; set; } = "";
        public string NIF { get; set; } = "";
        public string ClientICE { get; set; } = "";
        public string ClientRC { get; set; } = "";
        public string ClientNIS { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        // TVA fields (unit price without tax + tax rate in %). When the source
        // data has no TVA columns these default so that: HT amount == Total, TVA == 0,
        // and TTC == Total (backwards compatible).
        public decimal PriceHT { get; set; }
        public decimal TvaRate { get; set; }
        public decimal MontantHT => Qty * PriceHT;
        public decimal MontantTVA => Qty * PriceHT * TvaRate / 100m;
        public decimal MontantTTC => MontantHT + MontantTVA;
        public decimal Total => Qty * Price;
        public string Unit { get; set; } = "";
        public DateTime Date { get; set; }
        public decimal AncienCredit { get; set; }
        public decimal MontantPaye { get; set; }
        public decimal CreditApres { get; set; }
        public decimal MontantRestant { get; set; }
    }

    public class PurchaseRow : INotifyPropertyChanged
    {
        private bool _isSelected;

        public int Id { get; set; }
        public int? ID_Fournisseurs { get; set; }
        public string N_Facture { get; set; } = "";
        public string Fournisseur { get; set; } = "";
        public string Code_barres { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public decimal Prix_Achat { get; set; }
        public decimal Quant { get; set; }
        public string Unit { get; set; } = "";
        public string UnitDisplay => UnitHelper.GetLocalizedName(Unit);
        public decimal Montant { get; set; }
        
        public bool IsSelected 
        { 
            get => _isSelected; 
            set { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
        }
        
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class PurchaseSummaryRow
    {
        public string ID { get; set; } = "";
        public DateTime Date { get; set; }
        public string Supplier { get; set; } = "";
        public decimal Montant { get; set; }
        public int SupplierID { get; set; }
    }

    public class WholesaleSummaryRow
    {
        public string ID { get; set; } = "";
        public DateTime Date { get; set; }
        public string Client { get; set; } = "";
        public decimal Montant { get; set; }
    }

    public class SupplierStatementRow
    {
        public DateTime Date { get; set; }
        public string Description { get; set; } = "";
        public string Reference { get; set; } = "";
        public decimal PurchaseAmount { get; set; }
        public decimal PaymentAmount { get; set; }
        public decimal BalanceAfter { get; set; }
    }

    public class SupplierSummaryItem
    {
        public int ID { get; set; }
        public string Name { get; set; } = "";
        public string Phone { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public decimal Balance => Credit - Versement - Remise;
        
        // For payment mode
        public DateTime Date { get; set; }
        public string Notes { get; set; } = "";
        public decimal GlobalCredit { get; set; }
    }

    public class StockReportItem
    {
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Rayon { get; set; } = "";
        public string Category { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal Quant { get; set; }
        public decimal StockMin { get; set; }
        public decimal PrixAchat { get; set; }
        public decimal PrixGros { get; set; }
        public decimal PrixVente { get; set; }
        public decimal TotalValueAchat => Quant * PrixAchat;
        public decimal TotalValueVente => Quant * PrixVente;
        public bool IsOutOfStock => Quant <= 0;
        public bool IsLowStock => Quant > 0 && Quant <= StockMin;
    }
}
