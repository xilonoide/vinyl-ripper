namespace VinylRipper.YouTube;

/// <summary>
/// El archivo cookies.txt con la sesión de YouTube del usuario: si hay uno que vale, descargas y escuchas lo
/// usan siempre, para que YouTube no bloquee («confirma que no eres un bot»). Es la única forma de usar la
/// sesión de Brave, Chrome o Edge: los tres cifran sus cookies ligándolas al propio navegador, y yt-dlp no sabe descifrarlas (<c>--cookies-from-browser</c> falla con
/// «Failed to decrypt with DPAPI»). Se exporta desde el navegador con una extensión.
/// </summary>
public static class YouTubeCookies
{
    /// <summary>Extensión que se recomienda para exportarlo (exporta sólo en local, sin mandarlo a ningún sitio).</summary>
    public const string ExtensionName = "Get cookies.txt LOCALLY";

    /// <summary>
    /// Cómo exportarlo, para el aviso y la configuración. Desde una ventana privada que se cierra enseguida: si
    /// el navegador sigue usando la sesión, Google renueva las cookies y las exportadas dejan de valer en minutos
    /// (yt-dlp avisa de que "have likely been rotated").
    /// </summary>
    public const string HowToExport =
        "1. Instala en tu navegador la extensión «" + ExtensionName + "» y deja que funcione en ventanas privadas " +
        "(en Brave: brave://extensions → Detalles → «Permitir en privado»).\n" +
        "2. Abre una ventana privada (Ctrl+Mayús+N) e inicia sesión en youtube.com.\n" +
        "3. En esa pestaña, pulsa la extensión y «Export»: guarda un archivo cookies.txt.\n" +
        "4. Cierra la ventana privada enseguida, sin volver a usar YouTube en ella. Si no, Google renueva las cookies " +
        "y las exportadas dejan de valer a los pocos minutos.\n" +
        "5. Impórtalo aquí: la app lo guarda cifrado y borra el archivo, que da acceso a tu cuenta de Google.";

    /// <summary>Lo que dice yt-dlp cuando las cookies ya no valen porque el navegador las ha renovado.</summary>
    internal const string RotatedMarker = "cookies are no longer valid";

    /// <summary>Explicación para el usuario cuando yt-dlp avisa de <see cref="RotatedMarker"/>.</summary>
    public const string RotatedMessage =
        "Tu sesión de YouTube guardada ya no vale: el navegador ha renovado las cookies después de exportarlas (pasa en " +
        "minutos si se exportan desde una ventana normal). Expórtalas desde una ventana privada, ciérrala enseguida e " +
        "impórtalas otra vez en ⚙ → Sesión de YouTube.";

    /// <summary>
    /// Cookies que sólo existen con la sesión iniciada en Google/YouTube: sin ninguna, el archivo se exportó
    /// sin estar dentro de la cuenta y no sirve contra el «no eres un bot».
    /// </summary>
    private static readonly string[] SignedInCookies = ["SAPISID", "__Secure-3PAPISID", "__Secure-1PSID", "__Secure-3PSID", "LOGIN_INFO", "SID"];

    /// <summary>Comprueba el contenido de un cookies.txt: null si vale, o por qué no, para mostrarlo.</summary>
    public static string? CheckText(string text) => Check(text.Split('\n').Select(l => l.TrimEnd('\r')).ToList());

    internal static string? Check(IReadOnlyList<string> lines)
    {
        // Formato Netscape: dominio, subdominios, ruta, seguro, caducidad, nombre y valor, separados por tabuladores.
        // Las cookies "HttpOnly" llevan delante "#HttpOnly_" y no son comentarios.
        var cookies = lines
            .Select(l => l.StartsWith("#HttpOnly_", StringComparison.Ordinal) ? l["#HttpOnly_".Length..] : l)
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => l.Split('\t'))
            .Where(f => f.Length >= 7)
            .ToList();
        if (cookies.Count == 0)
            return "El archivo no tiene cookies en el formato que entiende yt-dlp (Netscape, el «cookies.txt»). " +
                   $"Expórtalo con la extensión «{ExtensionName}».";

        var youtube = cookies.Where(f => f[0].TrimStart('.').EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)).ToList();
        if (youtube.Count == 0)
            return "El archivo no tiene cookies de youtube.com: expórtalo con YouTube abierto en la pestaña.";
        if (!youtube.Any(f => SignedInCookies.Contains(f[5], StringComparer.Ordinal)))
            return "Las cookies de YouTube del archivo son de alguien sin la sesión iniciada: entra en tu cuenta en youtube.com y expórtalo otra vez.";
        return null;
    }
}
