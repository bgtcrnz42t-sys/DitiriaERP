using System;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexus.Helpers;

namespace Nexus.Models
{
    public class SupplierOrderItem : INotifyPropertyChanged
    {
        public int ArticleId { get; set; }
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public string Unit { get; set; } = "Pcs";
        public string UnitDisplay => UnitHelper.GetLocalizedName(Unit);
        public decimal CurrentStock { get; set; }
        public decimal MinStock { get; set; }

        private byte[]? _imageData;
        public byte[]? ImageData
        {
            get => _imageData;
            set
            {
                _imageData = value;
                _imageSource = null;
                OnPropertyChanged(nameof(ImageData));
                OnPropertyChanged(nameof(HasImage));
                OnPropertyChanged(nameof(ImageSource));
            }
        }

        public bool HasImage => ImageData != null && ImageData.Length > 0;

        private ImageSource? _imageSource;
        public ImageSource? ImageSource
        {
            get
            {
                if (_imageSource != null) return _imageSource;
                if (ImageData == null || ImageData.Length == 0) return null;
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.StreamSource = new MemoryStream(ImageData);
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.EndInit();
                    bi.Freeze();
                    _imageSource = bi;
                    return _imageSource;
                }
                catch { return null; }
            }
        }

        public bool IsLowStock => MinStock > 0 && CurrentStock <= MinStock;
        public string Notes { get; set; } = "";

        private decimal _orderQty = 1;
        public decimal OrderQty
        {
            get => _orderQty;
            set
            {
                if (_orderQty != value)
                {
                    _orderQty = value;
                    OnPropertyChanged(nameof(OrderQty));
                    OnPropertyChanged(nameof(TotalEstimated));
                }
            }
        }

        private decimal _unitPrice;
        public decimal UnitPrice
        {
            get => _unitPrice;
            set
            {
                if (_unitPrice != value)
                {
                    _unitPrice = value;
                    OnPropertyChanged(nameof(UnitPrice));
                    OnPropertyChanged(nameof(TotalEstimated));
                }
            }
        }

        public decimal TotalEstimated => OrderQty * UnitPrice;
        public bool HidePriceInSearch { get; set; }
        public System.Windows.Visibility SearchPriceVisibility => HidePriceInSearch ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
