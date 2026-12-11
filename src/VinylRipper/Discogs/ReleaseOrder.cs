using System.Collections;
using System.Globalization;

namespace VinylRipper.Discogs;

/// <summary>Cómo se ordena la lista de discos.</summary>
public enum ReleaseOrder
{
    /// <summary>Como viene de Discogs (la colección por artista, una lista en su orden…).</summary>
    Original,
    YearNewestFirst,
    YearOldestFirst,
    NameAscending,
    NameDescending,
}

/// <summary>
/// Compara discos según un <see cref="ReleaseOrder"/>. "Nombre" es el artista y, a igualdad, el título.
/// Por año, los discos sin año conocido van siempre al final y, entre los del mismo año, por nombre.
/// El año se pide a <paramref name="yearOf"/>, que puede conocer años que el disco no traía.
/// </summary>
public sealed class ReleaseOrderComparer(ReleaseOrder order, Func<ReleaseSummary, int?> yearOf) : IComparer, IComparer<ReleaseSummary>
{
    private static readonly CompareInfo Compare_ = CultureInfo.CurrentCulture.CompareInfo;
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public int Compare(object? x, object? y) => Compare(x as ReleaseSummary, y as ReleaseSummary);

    public int Compare(ReleaseSummary? x, ReleaseSummary? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return 1;
        if (y is null) return -1;

        switch (order)
        {
            case ReleaseOrder.YearNewestFirst or ReleaseOrder.YearOldestFirst:
            {
                var (ya, yb) = (yearOf(x), yearOf(y));
                if (ya is null != yb is null) return ya is null ? 1 : -1; // sin año, al final
                if (ya != yb) return order == ReleaseOrder.YearNewestFirst ? yb!.Value.CompareTo(ya!.Value) : ya!.Value.CompareTo(yb!.Value);
                return ByName(x, y);
            }
            case ReleaseOrder.NameDescending:
                return ByName(y, x);
            default:
                return ByName(x, y);
        }
    }

    private static int ByName(ReleaseSummary a, ReleaseSummary b)
    {
        var c = Compare_.Compare(a.Artist, b.Artist, Options);
        return c != 0 ? c : Compare_.Compare(a.Title, b.Title, Options);
    }
}
