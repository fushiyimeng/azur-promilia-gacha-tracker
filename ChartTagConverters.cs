using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace GachaDesktop;

/// <summary>Places a luck tag right after the colored bar, or after the label when a short bar would overlap it.</summary>
public sealed class BarTagMarginConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 4 || values[0] is not double width || values[1] is not double reserve
            || values[2] is not double portion || values[3] is not string label)
            return new Thickness(0);
        double barEnd = Math.Max(0, width - reserve) * Math.Clamp(portion, 0, 1);
        var text = new FormattedText(label, culture, FlowDirection.LeftToRight,
            new Typeface(Lang.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, Brushes.Black, 1.0);
        double labelEnd = 6 + 5 + text.Width + 5;
        return new Thickness(Math.Max(barEnd, labelEnd) + 6, 0, 0, 0);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Reserves room at the right side of a bar row for the widest current-language luck tag.</summary>
public sealed class RightMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double margin ? new Thickness(0, 0, margin, 0) : new Thickness(0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
