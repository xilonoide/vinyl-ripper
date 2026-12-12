using System.Diagnostics;
using System.Text;

namespace VinylRipper.YouTube;

/// <param name="TempDirectory">Carpeta para los intermedios de yt-dlp; null = junto al MP3 final.</param>
public sealed record YtDlpOptions(string YtDlpPath, string? FfmpegPath, int AudioQuality = 0, string? TempDirectory = null)
{
    /// <summary>
    /// Sesión del navegador que usa yt-dlp (<c>--cookies-from-browser</c>, ver <see cref="BrowserSession.Argument"/>)
    /// para lo que pide iniciar sesión. null = sin sesión, que es lo normal: sólo se usa si el usuario lo confirma.
    /// </summary>
    public string? CookiesFromBrowser { get; init; }

    /// <summary>
    /// Ruta de deno, con el que yt-dlp resuelve los retos de JavaScript de YouTube (sin él faltan formatos
    /// y algunas descargas fallan). null = que lo busque yt-dlp en el PATH.
    /// </summary>
    public string? DenoPath { get; init; }
}

public sealed class YtDlpException : Exception
{
    public YtDlpException(string message) : base(message) { }
    public int ExitCode { get; init; }
    public string Output { get; init; } = string.Empty;
}

/// <summary>
/// Envuelve el proceso yt-dlp para extraer el audio de un vídeo (o del primer resultado de una
/// búsqueda): a MP3 para la descarga, o a m4a para escucharlo en la app. Reporta progreso por
/// porcentaje y devuelve la ruta del archivo generado.
/// </summary>
public sealed class YtDlpDownloader : IAudioDownloader
{
    private readonly YtDlpOptions _options;

    public YtDlpDownloader(YtDlpOptions options)
    {
        _options = options;
    }

    /// <summary>Prefijo de las búsquedas; al lanzar yt-dlp se cambia por <see cref="SearchCandidates"/> resultados.</summary>
    public const string SearchPrefix = "ytsearch1:";

    /// <summary>
    /// Resultados que se miran en una búsqueda. Se baja sólo uno, el primero que pase <see cref="MatchFilter"/>:
    /// si el primero es un directo, el siguiente.
    /// </summary>
    internal const int SearchCandidates = 5;

    /// <summary>
    /// Fuera los directos: una radio 24 h de YouTube ("… Radio Mix") no se acaba nunca, y yt-dlp la grabaría
    /// con ffmpeg sin fin. Los que ya terminaron (<c>was_live</c>) son vídeos normales y sí valen.
    /// </summary>
    internal const string MatchFilter = "!is_live & live_status != is_upcoming";

    /// <summary>Construye la URL de búsqueda en YouTube de <paramref name="query"/>.</summary>
    public static string SearchUrl(string query) =>
        SearchPrefix + string.Join(' ', query.Replace('"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// Descarga <paramref name="urlOrSearch"/> como MP3 en <paramref name="outputDirectory"/> con el
    /// nombre <paramref name="fileNameWithoutExtension"/>.mp3.
    /// </summary>
    public Task<string> DownloadMp3Async(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension,
        IProgress<YtDlpProgress>? progress = null, CancellationToken ct = default) =>
        RunAsync(BuildArguments(urlOrSearch, outputDirectory, fileNameWithoutExtension),
            outputDirectory, fileNameWithoutExtension + ".mp3", progress, ct);

    /// <summary>
    /// Descarga el audio para escucharlo en la app: <paramref name="fileNameWithoutExtension"/>.m4a.
    /// Si YouTube ya lo sirve en m4a se guarda tal cual; si sólo hay Opus/WebM, ffmpeg lo pasa a AAC,
    /// que Media Foundation (con lo que reproduce la app) abre en cualquier Windows.
    /// </summary>
    public Task<string> DownloadPreviewAsync(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension,
        IProgress<YtDlpProgress>? progress = null, CancellationToken ct = default) =>
        RunAsync(BuildPreviewArguments(urlOrSearch, outputDirectory, fileNameWithoutExtension),
            outputDirectory, fileNameWithoutExtension + ".m4a", progress, ct);

    private async Task<string> RunAsync(IEnumerable<string> arguments, string outputDirectory, string expectedFileName,
        IProgress<YtDlpProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(outputDirectory);
        if (_options.TempDirectory is not null) Directory.CreateDirectory(_options.TempDirectory);
        var expected = Path.Combine(outputDirectory, expectedFileName);

        var psi = new ProcessStartInfo
        {
            FileName = _options.YtDlpPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        // Sin las carpetas del PATH que son enlaces: Windows no deja a yt-dlp atravesarlas (WinError 448).
        psi.Environment["PATH"] = SearchPath.WithoutLinks(psi.Environment.TryGetValue("PATH", out var path) ? path : null);
        // Sin consola, Python escribe con la página de códigos de Windows y no en UTF-8 ("you�re").
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var log = new StringBuilder();
        string? destination = null;

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (log) log.AppendLine(e.Data);
            if (YtDlpProgressParser.TryParse(e.Data, out var p)) progress?.Report(p);
            destination ??= YtDlpProgressParser.TryParseDestination(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (log) log.AppendLine(e.Data);
        };

        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            throw new YtDlpException($"No se pudo ejecutar yt-dlp en '{_options.YtDlpPath}': {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ya terminó */ }
            throw;
        }

        string output;
        lock (log) output = log.ToString();

        // En una búsqueda yt-dlp acaba con código de error aunque haya bajado la pista: 101 al llegar a
        // --max-downloads, 1 si falló algún resultado anterior. El MP3 final sólo aparece cuando está completo.
        if (process.ExitCode != 0 && !File.Exists(expected))
            throw new YtDlpException(SummarizeError(output)) { ExitCode = process.ExitCode, Output = output };

        if (File.Exists(expected)) return expected;
        if (destination is not null && File.Exists(destination)) return destination;

        // Una búsqueda sin resultados no es un error para yt-dlp: termina bien, pero sin archivo.
        var message = output.Contains("Downloading 0 items", StringComparison.Ordinal)
            ? "YouTube no ha encontrado ningún vídeo con esa búsqueda."
            : output.Contains("does not pass filter", StringComparison.Ordinal)
                ? "Sólo hay emisiones en directo, que no se pueden bajar (no terminan nunca)."
                : $"yt-dlp terminó sin generar {expectedFileName}.";
        throw new YtDlpException(message) { ExitCode = 0, Output = output };
    }

    /// <summary>
    /// Argumentos para el MP3 final, con la calidad configurada. Sin los metadatos del vídeo (título, canal,
    /// fecha de subida…): las etiquetas ID3 se escriben después con los datos de Discogs (<c>CoverArtEmbedder</c>).
    /// </summary>
    internal IEnumerable<string> BuildArguments(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension) =>
    [
        "--extract-audio",
        "--audio-format", "mp3",
        "--audio-quality", Math.Clamp(_options.AudioQuality, 0, 9).ToString(),
        .. CommonArguments(urlOrSearch, outputDirectory, fileNameWithoutExtension),
    ];

    /// <summary>Argumentos para la escucha previa: el mejor audio m4a, sin recodificar si ya lo es.</summary>
    internal IEnumerable<string> BuildPreviewArguments(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension) =>
    [
        "--format", "bestaudio[ext=m4a]/bestaudio",
        "--extract-audio",
        "--audio-format", "m4a",
        .. CommonArguments(urlOrSearch, outputDirectory, fileNameWithoutExtension),
    ];

    /// <summary>Lo que comparten la descarga y la escucha: salida, rutas, ffmpeg y, al final, la fuente.</summary>
    private IEnumerable<string> CommonArguments(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension)
    {
        var search = urlOrSearch.StartsWith(SearchPrefix, StringComparison.Ordinal);
        yield return "--no-playlist";
        if (search)
        {
            // Varios resultados, pero sólo se baja el primero que no sea un directo.
            urlOrSearch = $"ytsearch{SearchCandidates}:" + urlOrSearch[SearchPrefix.Length..];
            yield return "--max-downloads"; yield return "1";
        }
        else
        {
            // Si la URL es un álbum o una lista (Bandcamp, un set de SoundCloud…), sólo la primera: todas
            // irían al mismo nombre de archivo.
            yield return "--playlist-items"; yield return "1";
        }
        yield return "--match-filter"; yield return MatchFilter;
        yield return "--newline";
        yield return "--no-colors";
        yield return "--no-mtime";
        yield return "--default-search"; yield return "ytsearch1";

        // La plantilla debe ser relativa para que yt-dlp respete --paths: los intermedios van a
        // "temp" y sólo el archivo final se mueve a "home". Nombre fijo; yt-dlp pone la extensión.
        yield return "--paths"; yield return "home:" + outputDirectory;
        if (!string.IsNullOrWhiteSpace(_options.TempDirectory))
        {
            yield return "--paths"; yield return "temp:" + _options.TempDirectory;
        }
        yield return "--output"; yield return fileNameWithoutExtension + ".%(ext)s";

        if (!string.IsNullOrWhiteSpace(_options.FfmpegPath))
        {
            yield return "--ffmpeg-location";
            yield return _options.FfmpegPath;
        }

        if (!string.IsNullOrWhiteSpace(_options.DenoPath))
        {
            yield return "--js-runtimes";
            yield return "deno:" + _options.DenoPath;
        }

        if (!string.IsNullOrWhiteSpace(_options.CookiesFromBrowser))
        {
            yield return "--cookies-from-browser";
            yield return _options.CookiesFromBrowser;
        }

        yield return "--";
        yield return urlOrSearch;
    }

    /// <summary>
    /// El error es de algo que pide iniciar sesión (vídeo con restricción de edad, "confirma que no eres un
    /// bot", sólo para miembros…): con la sesión de un navegador podría salir. yt-dlp, en esos casos, sugiere
    /// siempre usar las cookies.
    /// </summary>
    public static bool NeedsSignIn(string message) =>
        SignInMarkers.Any(m => message.Contains(m, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] SignInMarkers =
    [
        "--cookies", "Sign in to confirm", "confirm your age", "age-restricted", "inappropriate for some users",
        "login required", "requires authentication", "members-only", "members only",
    ];

    internal static string SummarizeError(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var error = lines.LastOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase));
        if (error is not null)
        {
            if (error.Contains("ffprobe and ffmpeg not found", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("ffmpeg not found", StringComparison.OrdinalIgnoreCase))
                return "yt-dlp necesita ffmpeg para convertir el audio y no lo encuentra. Instálalo o indica su ruta en la configuración.";
            if (error.Contains("cookie database", StringComparison.OrdinalIgnoreCase))
                return $"No se pueden leer las cookies de ese navegador mientras está abierto: ciérralo y vuelve a intentarlo. ({error})";
            if (error.Contains("DPAPI", StringComparison.OrdinalIgnoreCase) ||
                (error.Contains("decrypt", StringComparison.OrdinalIgnoreCase) && error.Contains("cookie", StringComparison.OrdinalIgnoreCase)))
                return $"yt-dlp no sabe descifrar las cookies de ese navegador (Chrome y Edge las cifran de una forma que no puede leer). Con Firefox suele funcionar. ({error})";
            if (error.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
                return $"yt-dlp no sabe bajar audio de esa dirección: no es una web que conozca o la página no tiene vídeo ni audio. ({error})";
            return error;
        }
        return lines.LastOrDefault() ?? "yt-dlp falló sin mensaje.";
    }
}
