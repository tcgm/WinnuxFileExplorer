using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace FileSurfer.Core.Views.Helpers;

/// <summary>
/// Subtracts the parameter (a number) from a double value, never going below zero. Used to size
/// group header rows to the list's width minus its scrollbar and padding.
/// </summary>
public sealed class SubtractConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double amount = double.TryParse(
            parameter?.ToString(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double parsed
        )
            ? parsed
            : 0;
        return value is double d ? Math.Max(0, d - amount) : value;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
