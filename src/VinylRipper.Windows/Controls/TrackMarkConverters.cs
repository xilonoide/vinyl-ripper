using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VinylRipper.Discogs;
using VinylRipper.Windows.ViewModels;

namespace VinylRipper.Windows.Controls;

/// <summary>
/// Marca de una fila según la última descarga: [pista, marcas por clave] → la marca o null.
/// Las filas que no son pistas (discos, carpetas) nunca tienen marca.
/// </summary>
internal static class TrackMarks
{
    public static TrackMark? Find(object[] values) =>
        values is [TrackSelection track, IReadOnlyDictionary<string, TrackMark> marks, ..]
        && marks.TryGetValue(track.Key, out var mark) ? mark : null;
}

/// <summary>Fondo de la fila: amarillo si se bajó de otra fuente, rojo si no se pudo bajar, verde si se bajó de una URL manual.</summary>
public sealed class TrackMarkBrushConverter : IMultiValueConverter
{
    public Brush FallbackBrush { get; set; } = Brushes.Transparent;
    public Brush FailedBrush { get; set; } = Brushes.Transparent;
    public Brush ManualBrush { get; set; } = Brushes.Transparent;

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        TrackMarks.Find(values)?.Kind switch
        {
            TrackMarkKind.Fallback => FallbackBrush,
            TrackMarkKind.Failed => FailedBrush,
            TrackMarkKind.Manual => ManualBrush,
            _ => Brushes.Transparent,
        };

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Tooltip de la fila: qué significa su color y, debajo, lo que pasó en la descarga; null (sin tooltip)
/// si no tiene marca.
/// </summary>
public sealed class TrackMarkTipConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        TrackMarks.Find(values) is { } mark ? $"{Legend(mark.Kind)}\n\n{mark.Detail}" : null;

    private static string Legend(TrackMarkKind kind) => kind switch
    {
        TrackMarkKind.Fallback => "Amarillo: descargada, pero de otra fuente porque la suya no funcionaba. " +
                                  "Escúchala, por si es otra versión.",
        TrackMarkKind.Failed => "Rojo: no se ha podido descargar de ninguna fuente, ni reintentándolo.",
        TrackMarkKind.Manual => "Verde: descargada de la URL que pegaste a mano.",
        _ => string.Empty,
    };

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Botón de escucha: oculto (sin mover la fila) si la pista no se pudo bajar de ninguna fuente.</summary>
public sealed class TrackMarkPlayVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        TrackMarks.Find(values)?.Kind == TrackMarkKind.Failed ? Visibility.Hidden : Visibility.Visible;

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
