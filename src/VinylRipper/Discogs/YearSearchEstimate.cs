namespace VinylRipper.Discogs;

/// <summary>
/// Cuánto tarda buscar el año de unos discos: una consulta a Discogs por disco, y Discogs deja unas 60
/// por minuto (≈ 1 s por disco: 300 discos, unos 5 minutos). Los que ya están guardados no cuentan.
/// </summary>
public static class YearSearchEstimate
{
    /// <summary>Segundos por consulta a Discogs, con el límite de unas 60 por minuto.</summary>
    public const double SecondsPerRequest = 1.0;

    public static TimeSpan For(int requests) => TimeSpan.FromSeconds(Math.Max(0, requests) * SecondsPerRequest);

    /// <summary>"menos de un minuto", "un minuto", "unos 5 minutos", "1 h 10 min"…</summary>
    public static string Describe(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(1)) return "menos de un minuto";
        var minutes = (int)Math.Ceiling(time.TotalMinutes);
        if (minutes == 1) return "un minuto";
        if (minutes < 60) return $"unos {minutes} minutos";
        var (h, m) = (minutes / 60, minutes % 60);
        return m == 0 ? $"unas {h} h" : $"unas {h} h {m} min";
    }
}
