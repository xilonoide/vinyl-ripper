using System.Security.Cryptography;
using System.Text;
using VinylRipper.Discogs;
using VinylRipper.Ripping;
using VinylRipper.YouTube;

namespace VinylRipper.Preview;

/// <summary>
/// Prepara una pista para escucharla en la app: la baja a m4a en <c>temp/previews</c> (la misma fuente
/// que usaría la descarga a MP3) y devuelve la ruta. Si ya se escuchó en esta sesión, reutiliza el
/// archivo sin volver a lanzar yt-dlp. La carpeta temp se vacía al abrir y al cerrar la app.
/// <para>
/// Se puede escuchar mientras se descarga, y entonces es una visita más a YouTube sumada a las de la
/// descarga: a veces YouTube responde 429 o "confirma que no eres un bot". Como en la descarga, eso es
/// pasajero, así que se espera un poco y se vuelve a probar con la misma fuente (<see cref="RetryDelays"/>).
/// </para>
/// </summary>
/// <param name="retryDelays">Esperas antes de cada reintento por un error pasajero; null = <see cref="RetryDelays"/>.</param>
public sealed class TrackPreviewService(YtDlpDownloader downloader, string previewsDirectory,
    IReadOnlyList<TimeSpan>? retryDelays = null)
{
    /// <summary>Esperas antes de volver a probar una fuente que ha fallado por algo pasajero.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

    private readonly IReadOnlyList<TimeSpan> _retryDelays = retryDelays ?? RetryDelays;

    public string PreviewsDirectory { get; } = previewsDirectory;

    /// <summary>Nombre (sin extensión) del archivo de escucha de una pista.</summary>
    public static string FileNameFor(TrackSelection track) => $"preview-{track.Release.ReleaseId}-{track.Index}";

    public string PathFor(TrackSelection track) => Path.Combine(PreviewsDirectory, FileNameFor(track) + ".m4a");

    /// <param name="videos">Vídeos que Discogs asocia al disco; vacío = buscar en YouTube.</param>
    public async Task<string> GetAsync(TrackSelection track, IReadOnlyList<Video> videos,
        IProgress<YtDlpProgress>? progress = null, CancellationToken ct = default)
    {
        var cached = PathFor(track);
        if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;

        // Como la descarga: si la fuente ya no sirve (vídeo borrado o privado, búsqueda vacía), las búsquedas alternativas.
        var (source, _) = TrackMatcher.ResolveSource(track.Release.Artist, track.Track, videos);
        var sources = TrackMatcher.SearchSources(track.Release.Artist, track.Track).Where(s => s != source).Prepend(source).ToList();
        for (var i = 0; ; i++)
        {
            try
            {
                return await DownloadAsync(sources[i], FileNameFor(track), progress, ct);
            }
            catch (YtDlpException ex) when (i < sources.Count - 1 && !RipService.IsPassingError(ex.Message))
            {
            }
        }
    }

    /// <summary>
    /// Prepara la pista con una fuente concreta y sólo ésa (la que usó la última descarga, para que suene
    /// lo mismo que se bajó). Tiene su propio archivo en caché, aparte del de <see cref="GetAsync"/>.
    /// </summary>
    public async Task<string> GetFromSourceAsync(TrackSelection track, string source,
        IProgress<YtDlpProgress>? progress = null, CancellationToken ct = default)
    {
        var name = $"{FileNameFor(track)}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..10]}";
        var cached = Path.Combine(PreviewsDirectory, name + ".m4a");
        if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;
        return await DownloadAsync(source, name, progress, ct);
    }

    /// <summary>Baja la fuente; si falla por algo pasajero, espera y lo vuelve a intentar con la misma.</summary>
    private async Task<string> DownloadAsync(string source, string name, IProgress<YtDlpProgress>? progress, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await downloader.DownloadPreviewAsync(source, PreviewsDirectory, name, progress, ct);
            }
            catch (YtDlpException ex) when (attempt < _retryDelays.Count && RipService.IsPassingError(ex.Message))
            {
                await Task.Delay(_retryDelays[attempt], ct);
            }
        }
    }
}
