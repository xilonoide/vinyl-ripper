using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace VinylRipper.Windows.Controls;

/// <summary>true → Visible, false → Collapsed (o al revés con <c>Invert</c>).</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value is true;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null / cadena vacía / colección vacía → Collapsed.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var has = value switch
        {
            null => false,
            string s => s.Length > 0,
            int i => i > 0,
            System.Collections.ICollection c => c.Count > 0,
            _ => true,
        };
        if (Invert) has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>
/// Carga una imagen remota sin bloquear ni reventar el binding si la URL falla o está vacía.
/// </summary>
public sealed class UrlToImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = uri;
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 96;
            img.EndInit();
            return img;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// La línea de año y formato de un disco ("1996 · 12\"", o sólo lo que se sepa). Si el disco no traía año (los discos sueltos de las
/// listas) y ya se ha encontrado, lo toma de la tabla de años encontrados (segundo valor), que se va llenando
/// mientras se buscan: así el disco no se sustituye y no se pierde lo marcado en la lista.
/// </summary>
public sealed class ReleaseMetaConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [VinylRipper.Discogs.ReleaseSummary r, ..]) return string.Empty;
        var year = r.Year;
        if (year is null && values.Length > 1 && values[1] is IReadOnlyDictionary<long, int> found && found.TryGetValue(r.ReleaseId, out var y))
            year = y;
        // Sólo lo que haya: "1998 · 12\"", "1998" o "12\"", sin un punto colgando.
        return string.Join(" · ", new[] { year?.ToString(), r.Format }.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
