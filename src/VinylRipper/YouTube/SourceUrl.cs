namespace VinylRipper.YouTube;

/// <summary>URLs que pega el usuario a mano para bajar una pista.</summary>
public static class SourceUrl
{
    /// <summary>
    /// Comprueba que <paramref name="text"/> es una dirección web (http o https) y la devuelve limpia; sin
    /// esquema se da por https. No se limita a YouTube: yt-dlp baja de cientos de webs (SoundCloud,
    /// Bandcamp, Mixcloud, Vimeo…) y, si no reconoce una, lo dice al intentar bajarla ("Unsupported URL").
    /// </summary>
    public static bool TryParse(string? text, out string url)
    {
        url = string.Empty;
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace)) return false;
        if (!trimmed.Contains("://", StringComparison.Ordinal)) trimmed = "https://" + trimmed;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        // Un nombre de dominio de verdad ("soundcloud.com"), no "localhost" ni una palabra suelta.
        if (!uri.Host.Contains('.') || uri.Host.StartsWith('.') || uri.Host.EndsWith('.')) return false;

        url = uri.AbsoluteUri;
        return true;
    }

    /// <summary>
    /// Varias URLs, una por línea, en el mismo orden: las líneas vacías no cuentan y las repetidas sólo
    /// una vez. false si no hay ninguna o alguna línea no es una dirección web (quedan en <paramref name="invalid"/>).
    /// </summary>
    public static bool TryParseLines(string? text, out IReadOnlyList<string> urls, out IReadOnlyList<string> invalid)
    {
        var valid = new List<string>();
        var bad = new List<string>();
        foreach (var line in (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (!TryParse(line, out var url)) bad.Add(line);
            else if (!valid.Contains(url)) valid.Add(url);
        }
        urls = valid;
        invalid = bad;
        return valid.Count > 0 && bad.Count == 0;
    }
}
