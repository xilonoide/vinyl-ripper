using VinylRipper.Discogs;

namespace VinylRipper.Ripping;

/// <summary>
/// Etiquetas ID3 de un MP3, sacadas de Discogs (no del vídeo del que se baja el audio). El nombre del
/// archivo es aparte ("Artista - Canción"); esto es lo que leen los reproductores y programas de DJ.
/// </summary>
public sealed record Mp3Tags(
    string Title,
    string Artist,
    string Album,
    string AlbumArtist,
    int? Year,
    int TrackNumber,
    int TrackCount,
    string? Label = null,
    string? CatalogNumber = null,
    string? Genre = null)
{
    /// <summary>
    /// Las etiquetas de una pista: su título y su artista (o el del disco si la pista no tiene uno propio), el
    /// disco como álbum, su número dentro del tracklist completo, y sello, catálogo y estilos si se conocen.
    /// </summary>
    public static Mp3Tags From(TrackSelection selection, ReleaseDetails? details)
    {
        var albumArtist = FirstNonEmpty(details?.Artist, selection.Release.Artist);
        var styles = details?.Styles is { Count: > 0 } s ? string.Join("; ", s) : null;
        return new Mp3Tags(
            selection.Track.Title,
            FirstNonEmpty(selection.Track.Artist, albumArtist),
            FirstNonEmpty(details?.Title, selection.Release.Title),
            albumArtist,
            (details?.Year ?? selection.Release.Year) is { } y and > 0 ? y : null,
            selection.Index,
            selection.TotalTracks,
            details?.Label,
            details?.CatalogNumber,
            styles);
    }

    /// <summary>
    /// Pares <c>clave=valor</c> para <c>ffmpeg -metadata</c>, en el orden en que se escriben; los vacíos no
    /// van. ffmpeg los convierte en TIT2, TPE1, TALB, TPE2, TYER, TRCK, TPUB, TCON y TXXX:CATALOGNUMBER.
    /// </summary>
    public IEnumerable<string> ToFfmpegMetadata()
    {
        static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        (string Key, string? Value)[] pairs =
        [
            ("title", Clean(Title)),
            ("artist", Clean(Artist)),
            ("album", Clean(Album)),
            ("album_artist", Clean(AlbumArtist)),
            ("date", Year?.ToString()),
            ("track", TrackNumber > 0 ? (TrackCount > 0 ? $"{TrackNumber}/{TrackCount}" : TrackNumber.ToString()) : null),
            ("publisher", Clean(Label)),
            ("genre", Clean(Genre)),
            ("CATALOGNUMBER", Clean(CatalogNumber)),
        ];
        return pairs.Where(p => p.Value is not null).Select(p => $"{p.Key}={p.Value}");
    }

    private static string FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a.Trim() : (b ?? string.Empty).Trim();
}
