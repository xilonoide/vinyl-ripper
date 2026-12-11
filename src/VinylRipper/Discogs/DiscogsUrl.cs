using System.Text.RegularExpressions;

namespace VinylRipper.Discogs;

/// <summary>
/// Saca el número de un sello o de una lista de la URL de su página en Discogs, en cualquier idioma:
/// <c>https://www.discogs.com/es/label/2971-Time-Unlimited</c> → 2971,
/// <c>https://www.discogs.com/es/lists/Favourite-Hard-Trance/23026</c> → 23026. También vale el número solo.
/// </summary>
public static partial class DiscogsUrl
{
    public static bool TryParseLabelId(string? text, out long id) => TryParse(text, LabelPattern(), out id);

    public static bool TryParseListId(string? text, out long id) => TryParse(text, ListPattern(), out id);

    private static bool TryParse(string? text, Regex pattern, out long id)
    {
        id = 0;
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0) return false;

        if (long.TryParse(value, out id)) return id > 0;

        var match = pattern.Match(value);
        return match.Success && long.TryParse(match.Groups["id"].Value, out id) && id > 0;
    }

    // Prefijo de idioma opcional (/es/, /pt_BR/…) y, en los sellos, el nombre tras el número ("2971-Time-Unlimited").
    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?discogs\.com/(?:[a-z]{2}(?:[_-][A-Za-z]{2})?/)?label/(?<id>\d+)(?:-[^/?#]*)?/?(?:[?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    // Las listas llevan el nombre delante del número ("lists/Nombre/23026"), aunque también se aceptan sin él.
    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?discogs\.com/(?:[a-z]{2}(?:[_-][A-Za-z]{2})?/)?lists/(?:[^/?#]+/)?(?<id>\d+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ListPattern();
}
