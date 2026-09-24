using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VinylRipper.Discogs;
using VinylRipper.YouTube;

namespace VinylRipper.Ripping;

/// <summary>
/// Empareja las pistas de un disco con los vídeos de YouTube que Discogs tiene asociados a la
/// edición. Cuando no hay vídeo razonable devuelve null y el llamador recurre a una búsqueda.
/// </summary>
public static partial class TrackMatcher
{
    public static Video? FindVideo(Track track, IReadOnlyList<Video> videos, ISet<string>? alreadyUsed = null)
    {
        if (videos.Count == 0) return null;

        var wanted = Normalize(track.Title);
        if (wanted.Length == 0) return null;

        Video? best = null;
        var bestScore = 0.0;

        foreach (var v in videos)
        {
            if (alreadyUsed is not null && alreadyUsed.Contains(v.Uri)) continue;

            var score = Score(wanted, Normalize(v.Title));
            if (score > bestScore)
            {
                bestScore = score;
                best = v;
            }
        }

        // Umbral: exige que casi todo el título de la pista aparezca en el título del vídeo.
        return bestScore >= 0.85 ? best : null;
    }

    /// <summary>
    /// Qué hay que pasarle a yt-dlp para una pista: su vídeo de Discogs si lo hay y, si no, una
    /// búsqueda en YouTube. Lo usan tanto la descarga a MP3 como la escucha previa, para que suene
    /// exactamente lo mismo que se va a bajar.
    /// </summary>
    public static (string Source, Video? Video) ResolveSource(string releaseArtist, Track track,
        IReadOnlyList<Video> videos, ISet<string>? alreadyUsed = null)
    {
        var video = FindVideo(track, videos, alreadyUsed);
        return (video?.Uri ?? YtDlpDownloader.SearchUrl(BuildSearchQuery(releaseArtist, track)), video);
    }

    /// <summary>
    /// Búsquedas en YouTube para cuando falla la fuente principal (el vídeo de Discogs ya no existe, es
    /// privado, o la búsqueda no da resultados): la normal y, si cambia algo, otra sin lo que va entre
    /// paréntesis o corchetes ("Dogs (Live)" → "Dogs"), que a veces es lo que impide encontrarla.
    /// </summary>
    public static IReadOnlyList<string> SearchSources(string releaseArtist, Track track)
    {
        var sources = new List<string> { YtDlpDownloader.SearchUrl(BuildSearchQuery(releaseArtist, track)) };
        var bare = Spaces().Replace(Brackets().Replace(track.Title, " "), " ").Trim();
        if (bare.Length > 0)
        {
            var relaxed = YtDlpDownloader.SearchUrl(BuildSearchQuery(releaseArtist, track with { Title = bare }));
            if (relaxed != sources[0]) sources.Add(relaxed);
        }
        return sources;
    }

    /// <summary>Consulta para buscar la pista en YouTube cuando no hay vídeo asociado.</summary>
    public static string BuildSearchQuery(string releaseArtist, Track track)
    {
        var artist = track.Artist ?? releaseArtist;
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(artist) && !artist.Equals("Various", StringComparison.OrdinalIgnoreCase))
            sb.Append(artist).Append(' ');
        sb.Append(track.Title);
        return sb.ToString().Trim();
    }

    private static double Score(string wanted, string candidate)
    {
        if (candidate.Length == 0) return 0;
        if (candidate.Contains(wanted, StringComparison.Ordinal)) return 1.0;

        // Proporción de palabras de la pista presentes en el título del vídeo.
        var wantedWords = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wantedWords.Length == 0) return 0;
        var candidateWords = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var hits = wantedWords.Count(candidateWords.Contains);
        return (double)hits / wantedWords.Length;
    }

    /// <summary>Minúsculas, sin acentos ni signos de puntuación, espacios simples.</summary>
    internal static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                sb.Append(' ');
                lastSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
