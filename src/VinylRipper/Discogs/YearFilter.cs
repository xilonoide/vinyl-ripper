namespace VinylRipper.Discogs;

/// <summary>Filtro de discos por año, con los dos extremos incluidos.</summary>
public static class YearFilter
{
    /// <summary>
    /// Si el año está entre <paramref name="from"/> y <paramref name="to"/> (incluidos; null = sin límite).
    /// Puestos al revés, se entienden igual. Con algún límite puesto, un disco sin año conocido no entra.
    /// </summary>
    public static bool Matches(int? year, int? from, int? to)
    {
        if (from is null && to is null) return true;
        if (year is not { } y) return false;
        if (from > to) (from, to) = (to, from);
        return (from is null || y >= from) && (to is null || y <= to);
    }
}
