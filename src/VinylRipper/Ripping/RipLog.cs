using System.Text;
using VinylRipper.YouTube;

namespace VinylRipper.Ripping;

/// <summary>
/// Informe de texto de una descarga con incidencias: las pistas que no se han podido bajar ni
/// reintentándolas (qué fuentes se probaron y por qué falló cada una, con enlaces para buscarlas a mano)
/// y las que se bajaron de una fuente alternativa, que conviene escuchar por si son otra versión.
/// </summary>
public static class RipLog
{
    /// <summary>"log_rip_639xxxxxxxxxxxxxxx.txt": uno por descarga, con el número de su carpeta de salida.</summary>
    public static string FileName(string outputFolder) =>
        $"log_rip_{Path.GetFileName(outputFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}.txt";

    /// <summary>Escribe (o reescribe, tras un reintento) el informe en <paramref name="directory"/> y devuelve su ruta.</summary>
    public static string Write(string directory, RipLogData data)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName(data.OutputFolder));
        // Con BOM para que cualquier editor lea bien los acentos.
        File.WriteAllText(path, Build(data), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    internal static string Build(RipLogData data)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Vinyl Ripper — informe de descarga");
        sb.AppendLine();
        sb.AppendLine($"Empezó:               {data.StartedAt:dd/MM/yyyy HH:mm}");
        sb.AppendLine($"Ha tardado:           {FormatDuration(data.Elapsed)}");
        sb.AppendLine($"Carpeta:              {data.OutputFolder}");
        sb.AppendLine($"Descargadas:          {data.Downloaded}");
        sb.AppendLine($"  de otra fuente:     {data.Fallbacks.Count}");
        sb.AppendLine($"Sin descargar:        {data.Failures.Count} (ni reintentándolo)");

        if (data.Failures.Count > 0)
        {
            Section(sb, "PISTAS SIN DESCARGAR");
            foreach (var release in data.Failures.GroupBy(f => f.Item.ReleaseName))
            {
                ReleaseHeader(sb, release.First().Item);
                foreach (var failure in release)
                {
                    TrackHeader(sb, failure.Item);
                    Attempts(sb, failure.Attempts);
                    var selection = failure.Item.Selection;
                    var query = TrackMatcher.BuildSearchQuery(selection.Release.Artist, selection.Track);
                    sb.AppendLine($"   Buscar a mano: https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}");
                }
            }
        }

        if (data.Fallbacks.Count > 0)
        {
            Section(sb, "DESCARGADAS DE OTRA FUENTE (escúchalas: puede ser otra versión)");
            foreach (var release in data.Fallbacks.GroupBy(f => f.Item.ReleaseName))
            {
                ReleaseHeader(sb, release.First().Item);
                foreach (var fallback in release)
                {
                    TrackHeader(sb, fallback.Item);
                    Attempts(sb, fallback.Failed);
                    sb.AppendLine($"   {DescribeSource(fallback.Source)}");
                    sb.AppendLine($"      → descargada como «{fallback.Item.FileName}.mp3»");
                }
            }
        }

        ManualUrls(sb, data);
        return sb.ToString();
    }

    /// <summary>
    /// Al final, por cada pista sin descargar, los enlaces de vídeo que fallaron (no las búsquedas), listos
    /// para copiarlos al popup de la URL manual de esa pista: allí se prueban por orden y, si alguno pide
    /// iniciar sesión (p. ej. por la edad), se puede reintentar con la cuenta del usuario. Las bajadas de
    /// otra fuente no salen: ya tienen su MP3.
    /// </summary>
    private static void ManualUrls(StringBuilder sb, RipLogData data)
    {
        var tracks = data.Failures
            .Select(f => (f.Item, Urls: f.Attempts.Select(a => a.Source)
                .Where(s => !s.StartsWith(YtDlpDownloader.SearchPrefix, StringComparison.Ordinal))
                .Distinct().ToList()))
            .Where(t => t.Urls.Count > 0)
            .ToList();
        if (tracks.Count == 0) return;

        Section(sb, "ENLACES PARA «URL MANUAL»");
        sb.AppendLine("Haz doble clic en la pista (en Seleccionados) y pega sus enlaces en el popup: se prueban");
        sb.AppendLine("seguidos, por orden, hasta que uno funcione. Las pistas que no salen aquí sólo se buscaron");
        sb.AppendLine("en YouTube: para ésas usa su «Buscar a mano».");
        foreach (var (item, urls) in tracks)
        {
            sb.AppendLine();
            sb.AppendLine($"{item.ReleaseName} — {item.Selection.DisplayPosition}. {item.Selection.Track.Title}");
            foreach (var url in urls) sb.AppendLine(url);
        }
    }

    /// <summary>"42 s", "3 min 07 s", "1 h 05 min 07 s".</summary>
    internal static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        if (elapsed.TotalHours >= 1) return $"{(int)elapsed.TotalHours} h {elapsed.Minutes:00} min {elapsed.Seconds:00} s";
        if (elapsed.TotalMinutes >= 1) return $"{elapsed.Minutes} min {elapsed.Seconds:00} s";
        return $"{elapsed.Seconds} s";
    }

    private static void Section(StringBuilder sb, string title)
    {
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine(title);
        sb.AppendLine(new string('#', title.Length));
    }

    private static void ReleaseHeader(StringBuilder sb, RipItem item)
    {
        sb.AppendLine();
        sb.AppendLine(new string('=', 72));
        sb.AppendLine(item.ReleaseName);
        sb.AppendLine($"https://www.discogs.com/release/{item.Selection.Release.ReleaseId}");
        sb.AppendLine(new string('=', 72));
    }

    private static void TrackHeader(StringBuilder sb, RipItem item)
    {
        sb.AppendLine();
        sb.AppendLine($"{item.Selection.DisplayPosition}. {item.Selection.Track.Title}");
    }

    private static void Attempts(StringBuilder sb, IReadOnlyList<RipAttempt> attempts)
    {
        foreach (var attempt in attempts)
        {
            sb.AppendLine($"   {DescribeSource(attempt.Source)}");
            sb.AppendLine($"      → {attempt.Error}");
        }
    }

    /// <summary>"Vídeo de Discogs https://…" o "Búsqueda en YouTube «Artista Canción»".</summary>
    public static string DescribeSource(string source) =>
        source.StartsWith(YtDlpDownloader.SearchPrefix, StringComparison.Ordinal)
            ? $"Búsqueda en YouTube «{source[YtDlpDownloader.SearchPrefix.Length..]}»"
            : $"Vídeo de Discogs {source}";
}

/// <summary>Lo que recoge el informe de una descarga.</summary>
/// <param name="Elapsed">Desde que empezó hasta que terminó la última pasada (la de reintento, si la hubo).</param>
public sealed record RipLogData(
    DateTime StartedAt,
    TimeSpan Elapsed,
    string OutputFolder,
    int Downloaded,
    IReadOnlyList<RipFailure> Failures,
    IReadOnlyList<RipFallback> Fallbacks);
