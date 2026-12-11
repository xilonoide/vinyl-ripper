using System.IO.Compression;
using System.Runtime.InteropServices;

namespace VinylRipper.YouTube;

/// <summary>Las herramientas externas que se pueden descargar a <c>tools/</c> desde Configuración.</summary>
public enum Tool
{
    /// <summary>Baja el audio de YouTube y demás.</summary>
    YtDlp,
    /// <summary>Convierte a MP3 y escribe portada y etiquetas.</summary>
    Ffmpeg,
    /// <summary>Intérprete de JavaScript con el que yt-dlp resuelve los retos de YouTube (sin él faltan formatos y fallan descargas).</summary>
    Deno,
}

/// <summary>
/// Descarga yt-dlp, ffmpeg y deno a la carpeta <c>tools/</c> de la aplicación, sin instaladores ni permisos
/// de administrador: yt-dlp es un ejecutable suelto; ffmpeg (la compilación que recomienda yt-dlp) y deno
/// vienen en un zip del que sólo se sacan sus ejecutables. Sólo para Windows x64.
/// </summary>
public sealed class ToolInstaller(HttpClient http, ToolLocator locator)
{
    private const string FfmpegZipUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
    private const string DenoZipUrl = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";

    public static string DisplayName(Tool tool) => tool switch
    {
        Tool.YtDlp => "yt-dlp",
        Tool.Ffmpeg => "ffmpeg",
        _ => "deno",
    };

    /// <summary>Descarga la herramienta (o su última versión) y devuelve la ruta de su ejecutable.</summary>
    public Task<string> InstallAsync(Tool tool, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        if (tool == Tool.YtDlp) return new YtDlpInstaller(http, locator).InstallAsync(progress, ct);
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException($"{DisplayName(tool)} sólo se descarga solo en Windows x64: instálalo con el gestor de paquetes del sistema.");

        return tool == Tool.Ffmpeg
            ? InstallFromZipAsync(FfmpegZipUrl, [ToolLocator.FfmpegFileName, ToolLocator.FfprobeFileName], progress, ct)
            : InstallFromZipAsync(DenoZipUrl, [ToolLocator.DenoFileName], progress, ct);
    }

    /// <summary>Baja el zip a temp, saca de él (esté en la carpeta que esté) los ejecutables pedidos y devuelve el primero.</summary>
    private async Task<string> InstallFromZipAsync(string url, string[] files, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var tools = locator.ToolsDirectory;
        Directory.CreateDirectory(tools);
        var zip = Path.Combine(tools, $"{Guid.NewGuid():N}.zip.download");
        try
        {
            await FileDownload.ToFileAsync(http, url, zip, progress, ct);
            using var archive = ZipFile.OpenRead(zip);
            foreach (var name in files)
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidDataException($"El zip descargado no trae {name}.");
                var target = Path.Combine(tools, name);
                var tmp = target + ".download";
                entry.ExtractToFile(tmp, overwrite: true);
                File.Move(tmp, target, overwrite: true);
            }
            return Path.Combine(tools, files[0]);
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { /* se borrará la próxima vez */ }
        }
    }
}

/// <summary>Descarga de un archivo con progreso, a un temporal que sólo se renombra si llega entero.</summary>
internal static class FileDownload
{
    public static async Task ToFileAsync(HttpClient http, string url, string target, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var tmp = target + ".part";
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var file = File.Create(tmp);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                progress?.Report(new DownloadProgress(received, total));
            }
        }
        File.Move(tmp, target, overwrite: true);
    }
}
