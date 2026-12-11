using System.Runtime.InteropServices;
using VinylRipper.Configuration;

namespace VinylRipper.YouTube;

/// <summary>
/// Localiza ejecutables externos (yt-dlp, ffmpeg, deno): primero la ruta configurada, luego la carpeta
/// <c>tools/</c> de la aplicación y por último el PATH (el de la aplicación y, en Windows, el que tenga
/// ahora el sistema, para ver lo que se haya instalado con la aplicación ya abierta).
/// </summary>
public sealed class ToolLocator
{
    private readonly AppPaths _paths;

    public ToolLocator(AppPaths paths)
    {
        _paths = paths;
    }

    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static string YtDlpFileName => IsWindows ? "yt-dlp.exe" : "yt-dlp";
    public static string FfmpegFileName => IsWindows ? "ffmpeg.exe" : "ffmpeg";
    public static string FfprobeFileName => IsWindows ? "ffprobe.exe" : "ffprobe";
    public static string DenoFileName => IsWindows ? "deno.exe" : "deno";

    /// <summary>Donde se descargan las herramientas que no están instaladas.</summary>
    public string ToolsDirectory => _paths.ToolsDirectory;

    /// <summary>Ruta donde se descarga yt-dlp cuando no está instalado.</summary>
    public string BundledYtDlpPath => Path.Combine(_paths.ToolsDirectory, YtDlpFileName);

    public string? FindYtDlp(string? configuredPath) => Find(configuredPath, YtDlpFileName, BundledYtDlpPath);

    public string? FindFfmpeg(string? configuredPath) => Find(configuredPath, FfmpegFileName, Path.Combine(_paths.ToolsDirectory, FfmpegFileName));

    public string? FindDeno() => Find(null, DenoFileName, Path.Combine(_paths.ToolsDirectory, DenoFileName));

    private static string? Find(string? configuredPath, string fileName, string bundledPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (File.Exists(configuredPath)) return configuredPath;
            var inDir = Path.Combine(configuredPath, fileName);
            if (Directory.Exists(configuredPath) && File.Exists(inDir)) return inDir;
        }

        if (File.Exists(bundledPath)) return bundledPath;

        return FindOnPath(fileName);
    }

    internal static string? FindOnPath(string fileName)
    {
        var path = string.Join(Path.PathSeparator, new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            IsWindows ? Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) : null,
            IsWindows ? Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) : null,
        }.Where(p => !string.IsNullOrEmpty(p)));
        if (string.IsNullOrEmpty(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { /* entradas del PATH con caracteres inválidos */ }
        }
        return null;
    }
}
