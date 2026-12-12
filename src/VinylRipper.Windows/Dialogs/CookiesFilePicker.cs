using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace VinylRipper.Windows.Dialogs;

/// <summary>Elegir el cookies.txt con la sesión de YouTube (desde ⚙ o desde el aviso de bloqueo).</summary>
public static class CookiesFilePicker
{
    /// <returns>La ruta elegida, o null si se cancela.</returns>
    public static string? Pick(Window? owner)
    {
        var downloads = DownloadsFolder();
        var dlg = new OpenFileDialog
        {
            Title = "Archivo de cookies de YouTube (cookies.txt): se guardará cifrado y se borrará",
            Filter = "Cookies (*.txt)|*.txt|Todos|*.*",
            InitialDirectory = Directory.Exists(downloads) ? downloads : string.Empty,
        };
        return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
    }

    /// <summary>
    /// La carpeta Descargas de verdad: el usuario puede haberla movido (p. ej. a D:\Bibliotecas\Descargas), y .NET
    /// no la da. Windows la apunta en el registro, con su id de carpeta conocida; si no, la de siempre.
    /// </summary>
    private static string DownloadsFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string path && path.Length > 0)
                return Environment.ExpandEnvironmentVariables(path);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
