using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace XbyFund.Wpf.Converters;

/// <summary>值等于 ConverterParameter 时 Visible，否则 Collapsed（用于按建仓方式显隐字段）。</summary>
public sealed class EqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
