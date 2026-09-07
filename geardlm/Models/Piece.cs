using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nexus.Models
{
    public class Piece : INotifyPropertyChanged
    {
        private int _id;
        private string _codeBarres = string.Empty;
        private string _reference = string.Empty;
        private string _designation = string.Empty;
        private string _marque = string.Empty;
        private int _quant;
        private decimal _prixAchat;
        private decimal _prixGros;
        private decimal _prixDetail;

        public int Id
        {
            get => _id;
            set
            {
                _id = value;
                OnPropertyChanged();
            }
        }

        public string Code_barres
        {
            get => _codeBarres;
            set
            {
                _codeBarres = value;
                OnPropertyChanged();
            }
        }

        public string Référence
        {
            get => _reference;
            set
            {
                _reference = value;
                OnPropertyChanged();
            }
        }

        public string Désignation
        {
            get => _designation;
            set
            {
                _designation = value;
                OnPropertyChanged();
            }
        }

        public string Marque
        {
            get => _marque;
            set
            {
                _marque = value;
                OnPropertyChanged();
            }
        }

        public int Quant
        {
            get => _quant;
            set
            {
                _quant = value;
                OnPropertyChanged();
            }
        }

        public decimal Prix_Achat
        {
            get => _prixAchat;
            set
            {
                _prixAchat = value;
                OnPropertyChanged();
            }
        }

        public decimal Prix_Gros
        {
            get => _prixGros;
            set
            {
                _prixGros = value;
                OnPropertyChanged();
            }
        }

        public decimal Prix_Detail
        {
            get => _prixDetail;
            set
            {
                _prixDetail = value;
                OnPropertyChanged();
            }
        }

        // Color for quantity display
        public string QuantColor
        {
            get
            {
                if (Quant <= 0) return "#EF4444"; // Red
                if (Quant < 10) return "#F59E0B"; // Orange
                return "#10B981"; // Green
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
