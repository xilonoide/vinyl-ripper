using System.Text.RegularExpressions;

namespace VinylRipper.Discogs;

/// <summary>El primer corte de la cara A de un disco (botón «Añadir sólo A1»).</summary>
public static partial class SideA
{
    /// <summary>
    /// Índice (0..N-1) en el tracklist de la primera pista de la cara A: la primera cuya posición es "A",
    /// "A1", "A1a", "A.1"… (la cara "AA" de un single es la otra cara, no ésta). Si el disco no tiene cara A
    /// (un CD con posiciones "1", "2"…), su primera pista; -1 si no tiene pistas.
    /// </summary>
    public static int FirstTrackIndex(IReadOnlyList<Track> tracks)
    {
        for (var i = 0; i < tracks.Count; i++)
            if (SideAPosition().IsMatch(tracks[i].Position.Trim()))
                return i;
        return tracks.Count > 0 ? 0 : -1;
    }

    [GeneratedRegex(@"^A(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex SideAPosition();
}
