using System;
using System.Collections.Generic;
using Nexus.Helpers;
using Nexus.Services;
using System.ComponentModel;

namespace Nexus.Reports
{
    public class ShopInfo
    {
        public string Name { get; set; } = "";
        public string ShopName => Name;
        public string OwnerName { get; set; } = "";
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
        public decimal OriginalPrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal Savings => OriginalPrice > Price ? Math.Round((OriginalPrice - Price) * Qty, 2) : 0m;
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
        public decimal Paid { get; set; }
        public decimal Remaining { get; set; }
        public InvoicePaymentState PaymentState { get; set; }
        public string StatusLabel { get; set; } = "";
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
        public string ShopName => Name;
        public string Phone { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public decimal Balance => Credit - Versement;
        
        // For payment mode
        public DateTime Date { get; set; }
        public string Notes { get; set; } = "";
        public decimal GlobalCredit { get; set; }

        // Enriched payment tracking
        public PartyAccountState AccountState { get; set; } = PartyAccountState.NoActivity;
        public string StatusLabel { get; set; } = "";
        public string LastPaymentDisplay { get; set; } = "-";
        public string LastActivityDisplay { get; set; } = "-";
    }

    public class StockReportItem : INotifyPropertyChanged
    {
        public int ID_Article { get; set; }

        private string _reference = "";
        public string Reference { get => _reference; set { _reference = value; OnPropertyChanged(nameof(Reference)); } }

        private string _codeBarres = "";
        public string CodeBarres { get => _codeBarres; set { _codeBarres = value; OnPropertyChanged(nameof(CodeBarres)); } }

        private string _designation = "";
        public string Designation { get => _designation; set { _designation = value; OnPropertyChanged(nameof(Designation)); } }

        private string _rayon = "";
        public string Rayon { get => _rayon; set { _rayon = value; OnPropertyChanged(nameof(Rayon)); } }

        private string _category = "";
        public string Category { get => _category; set { _category = value; OnPropertyChanged(nameof(Category)); } }

        private string _unit = "";
        public string Unit { get => _unit; set { _unit = value; OnPropertyChanged(nameof(Unit)); } }

        private decimal _quant;
        public decimal Quant
        {
            get => _quant;
            set
            {
                _quant = value;
                OnPropertyChanged(nameof(Quant));
                OnPropertyChanged(nameof(IsOutOfStock));
                OnPropertyChanged(nameof(IsLowStock));
                OnPropertyChanged(nameof(TotalValueAchat));
                OnPropertyChanged(nameof(TotalValueVente));
            }
        }

        private decimal _stockMin;
        public decimal StockMin
        {
            get => _stockMin;
            set { _stockMin = value; OnPropertyChanged(nameof(StockMin)); OnPropertyChanged(nameof(IsLowStock)); }
        }

        private decimal _prixAchat;
        public decimal PrixAchat
        {
            get => _prixAchat;
            set { _prixAchat = value; OnPropertyChanged(nameof(PrixAchat)); OnPropertyChanged(nameof(TotalValueAchat)); }
        }

        private decimal _prixGros;
        public decimal PrixGros { get => _prixGros; set { _prixGros = value; OnPropertyChanged(nameof(PrixGros)); } }

        private decimal _prixVente;
        public decimal PrixVente
        {
            get => _prixVente;
            set { _prixVente = value; OnPropertyChanged(nameof(PrixVente)); OnPropertyChanged(nameof(TotalValueVente)); }
        }

        public decimal TotalValueAchat => Quant * PrixAchat;
        public decimal TotalValueVente => Quant * PrixVente;
        public bool IsOutOfStock => Quant <= 0;
        public bool IsLowStock => Quant > 0 && Quant <= StockMin;

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
