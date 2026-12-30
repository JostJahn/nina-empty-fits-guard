using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace NinaEmptyFits;

/// <summary>Keeps the N.I.N.A. button text color when it contrasts with its surface.</summary>
public sealed class ButtonTextBrushConverter : IMultiValueConverter {
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) {
        if (values[0] is not Color foreground) {
            return Binding.DoNothing;
        }
        if (values[1] is Color background && background.A == byte.MaxValue) {
            double surface = Luminance(background);
            double text = Luminance(foreground);
            double ratio = (Math.Max(surface, text) + 0.05) / (Math.Min(surface, text) + 0.05);
            if (ratio < 4.5) {
                return (surface + 0.05) / 0.05 >= 1.05 / (surface + 0.05)
                    ? Brushes.Black : Brushes.White;
            }
        }
        var brush = new SolidColorBrush(foreground);
        brush.Freeze();
        return brush;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static double Luminance(Color color) =>
        0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte channel) {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
