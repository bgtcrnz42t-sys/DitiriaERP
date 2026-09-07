using Nexus.Helpers;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Nexus.Converters
{
    // 1. Stock & Opacity Converters
    public class StockOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int quantity) return quantity > 0 ? 1.0 : 0.3;
            if (value is decimal dq) return dq > 0 ? 1.0 : 0.3;
            return 1.0;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StockWidthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double quantity = value is decimal d ? (double)d : value is int i ? (double)i : 0;
            double maxWidth = 100;
            double maxQuantity = 100;
            return Math.Max(0, Math.Min((quantity / maxQuantity) * maxWidth, maxWidth));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StockColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            decimal quantity = value is decimal d ? d : value is int i ? (decimal)i : 0m;
            if (quantity <= 0) return new SolidColorBrush(Colors.Red);
            if (quantity < 10) return new SolidColorBrush(Colors.Orange);
            return new SolidColorBrush(Colors.Green);
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    // 2. Ecart (Difference) Converters
    public class EcartColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            decimal ecart = value is decimal d ? d : 0;
            if (ecart == 0) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A"));
            if (ecart < 0) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class EcartTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            decimal ecart = value is decimal d ? d : 0;
            return ecart > 0 ? $"+{ecart:0.###}" : ecart.ToString("0.###");
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    // 3. General UI Converters
    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value is bool b && b) ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StringToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value?.ToString() ?? "Gray")); }
            catch { return new SolidColorBrush(Colors.Gray); }
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value is bool b && b) ? new SolidColorBrush(Colors.Green) : new SolidColorBrush(Colors.Red);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class NullToStringConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return "{x:Static res:Strings.without_customer}";
            return value?.ToString();
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class QuantityFormatConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length >= 2 && values[0] != null)
            {
                decimal quantity = values[0] is decimal d ? d : (values[0] is int i ? (decimal)i : 0m);
                string unit = values[1]?.ToString() ?? "";
                return UnitHelper.FormatQuantity(quantity, unit);
            }
            return "0";
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
}
