namespace VinylRipper.YouTube;

/// <summary>Un navegador instalado del que yt-dlp puede tomar la sesión del usuario.</summary>
/// <param name="Name">Para mostrar: "Firefox", "Edge"…</param>
/// <param name="Argument">Valor de <c>--cookies-from-browser</c>: "firefox", "edge"… o, para los derivados de
/// Firefox que yt-dlp no conoce por nombre, "firefox:&lt;carpeta de perfiles&gt;".</param>
public sealed record BrowserSession(string Name, string Argument);

/// <summary>
/// Busca los navegadores instalados (por sus carpetas de perfiles en Windows) de los que yt-dlp sabe
/// leer las cookies. Van primero Firefox y derivados: con Chrome, Edge y demás Chromium en Windows,
/// yt-dlp a menudo no puede descifrarlas o las encuentra bloqueadas si el navegador está abierto.
/// De cada navegador, yt-dlp usa el perfil usado más recientemente.
/// </summary>
public static class BrowserSessions
{
    public static IReadOnlyList<BrowserSession> FindInstalled() =>
        Find(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <param name="roaming">%APPDATA%</param>
    /// <param name="local">%LOCALAPPDATA%</param>
    internal static IReadOnlyList<BrowserSession> Find(string roaming, string local)
    {
        (string Name, string Directory, string? Argument)[] candidates =
        [
            ("Firefox", Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"), "firefox"),
            ("LibreWolf", Path.Combine(roaming, "librewolf", "Profiles"), null),
            ("Waterfox", Path.Combine(roaming, "Waterfox", "Profiles"), null),
            ("Floorp", Path.Combine(roaming, "Floorp", "Profiles"), null),
            ("Zen", Path.Combine(roaming, "zen", "Profiles"), null),
            ("Edge", Path.Combine(local, "Microsoft", "Edge", "User Data"), "edge"),
            ("Chrome", Path.Combine(local, "Google", "Chrome", "User Data"), "chrome"),
            ("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), "brave"),
            ("Opera", Path.Combine(roaming, "Opera Software", "Opera Stable"), "opera"),
            ("Vivaldi", Path.Combine(local, "Vivaldi", "User Data"), "vivaldi"),
            ("Chromium", Path.Combine(local, "Chromium", "User Data"), "chromium"),
            ("Whale", Path.Combine(local, "Naver", "Naver Whale", "User Data"), "whale"),
        ];
        return candidates
            .Where(c => Path.IsPathRooted(c.Directory) && Directory.Exists(c.Directory))
            .Select(c => new BrowserSession(c.Name, c.Argument ?? "firefox:" + c.Directory))
            .ToList();
    }
}
