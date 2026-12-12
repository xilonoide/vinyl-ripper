using System.Security.Cryptography;
using System.Text;
using VinylRipper.Security;

namespace VinylRipper.YouTube;

/// <summary>
/// La sesión de YouTube del usuario (el contenido de un cookies.txt), guardada cifrada con
/// <see cref="ISecretProtector"/> (en Windows, DPAPI del usuario) en un archivo propio de la app. Al importarla
/// se borra el cookies.txt original: con él se entra en la cuenta de Google, y así no queda en claro en Descargas. En claro sólo
/// existe en memoria y en la copia temporal que usa cada proceso de yt-dlp (ver <see cref="YtDlpOptions.Cookies"/>).
/// </summary>
public sealed class YouTubeCookieStore(string filePath, ISecretProtector protector)
{
    private readonly object _gate = new();
    private string? _cached;
    private bool _loaded;

    public string FilePath { get; } = filePath;

    /// <summary>Hay una sesión guardada (aunque luego no se pudiera descifrar).</summary>
    public bool Exists => File.Exists(FilePath);

    /// <summary>Cuándo se importó la sesión guardada, o null si no hay.</summary>
    public DateTime? ImportedAt => Exists ? File.GetLastWriteTime(FilePath) : null;

    /// <summary>
    /// Las cookies guardadas, en claro, si las hay, se pueden descifrar y siguen teniendo la sesión
    /// iniciada (<see cref="YouTubeCookies.Check(string)"/>); si no, null.
    /// </summary>
    public string? Load()
    {
        lock (_gate)
        {
            if (_loaded) return _cached;
            _loaded = true;
            try
            {
                var text = Exists ? Decrypt(File.ReadAllBytes(FilePath)) : null;
                _cached = text is not null && YouTubeCookies.CheckText(text) is null ? text : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _cached = null;
                _loaded = false; // se puede volver a intentar
            }
            return _cached;
        }
    }

    /// <summary>
    /// Lee <paramref name="cookiesTxt"/>, lo comprueba, lo guarda cifrado y borra el original.
    /// </summary>
    /// <returns>
    /// Si no vale, por qué (y no se guarda ni se borra nada). Si se ha guardado, null en <c>Error</c>; y en
    /// <c>NotDeleted</c>, por qué no se ha podido borrar el original, si es el caso.
    /// </returns>
    public (string? Error, string? NotDeleted) Import(string cookiesTxt)
    {
        string text;
        try
        {
            if (!File.Exists(cookiesTxt)) return ($"No existe el archivo {cookiesTxt}.", null);
            text = File.ReadAllText(cookiesTxt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"No se puede leer {cookiesTxt}: {ex.Message}", null);
        }
        if (YouTubeCookies.CheckText(text) is { } problem) return (problem, null);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, protector.Protect(Encoding.UTF8.GetBytes(text)));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"No se ha podido guardar la sesión en {FilePath}: {ex.Message}", null);
        }
        lock (_gate) { _cached = text; _loaded = true; }

        try
        {
            File.Delete(cookiesTxt);
            return (null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"No he podido borrar {cookiesTxt} ({ex.Message}): bórralo tú, que ya no hace falta.");
        }
    }

    /// <summary>En claro, o null si no se puede descifrar (de otro usuario de Windows, de la versión anterior o dañada).</summary>
    private string? Decrypt(byte[] data)
    {
        try { return Encoding.UTF8.GetString(protector.Unprotect(data)); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Olvida la sesión guardada.</summary>
    public void Remove()
    {
        lock (_gate) { _cached = null; _loaded = true; }
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }
}
