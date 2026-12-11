namespace VinylRipper.YouTube;

/// <summary>
/// El PATH con el que se lanza yt-dlp. Windows le prohíbe atravesar carpetas que son enlaces (junctions)
/// creados por el usuario —"punto de montaje no confiable", WinError 448— y yt-dlp, al recorrer el PATH
/// buscando sus programas auxiliares, se para en el primero que encuentra y falla en todas las pistas
/// (pasa, p. ej., con instaladores que dejan en el PATH una carpeta <c>bin</c> que es un enlace). Esas
/// carpetas se quitan; ffmpeg no hace falta buscarlo en el PATH, se le pasa su ruta.
/// </summary>
public static class SearchPath
{
    /// <summary>El PATH sin las carpetas que son enlaces o están dentro de uno.</summary>
    public static string WithoutLinks(string? path) => WithoutLinks(path, IsLinkOrInsideLink);

    internal static string WithoutLinks(string? path, Func<string, bool> isLink) =>
        string.Join(Path.PathSeparator, (path ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(dir => !isLink(dir)));

    /// <summary>Si la carpeta, o alguna de las que la contienen, es un enlace (junction o enlace simbólico).</summary>
    internal static bool IsLinkOrInsideLink(string dir)
    {
        try
        {
            for (var d = new DirectoryInfo(Environment.ExpandEnvironmentVariables(dir.Trim('"'))); d is not null; d = d.Parent)
                if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint) && d.LinkTarget is not null)
                    return true;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return true; // si ni siquiera se puede mirar, a yt-dlp tampoco le va a servir
        }
    }
}
