using System.Diagnostics;

namespace VinylRipper.YouTube;

/// <summary>Una versión de yt-dlp más nueva que la instalada.</summary>
public sealed record YtDlpUpdate(string Installed, string Latest);

/// <summary>
/// Comprueba si hay una versión de yt-dlp más nueva que la instalada. YouTube cambia a menudo y las versiones
/// viejas de yt-dlp dejan de funcionar en semanas, así que se mira al abrir la aplicación.
/// </summary>
public static class YtDlpUpdates
{
    private const string LatestReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest";

    /// <summary>La actualización disponible, o null si está al día o no se ha podido saber (sin red, etc.).</summary>
    public static async Task<YtDlpUpdate?> CheckAsync(HttpClient http, string ytDlpPath, CancellationToken ct = default)
    {
        try
        {
            var installed = GetInstalledVersionAsync(ytDlpPath, ct);
            var latest = GetLatestVersionAsync(http, ct);
            var (i, l) = (await installed, await latest);
            return i is not null && l is not null && IsNewer(l, i) ? new YtDlpUpdate(i, l) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// La última versión publicada: GitHub redirige <c>releases/latest</c> a <c>releases/tag/2026.12.06</c>
    /// (así no se gasta el límite de su API).
    /// </summary>
    internal static async Task<string?> GetLatestVersionAsync(HttpClient http, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, LatestReleaseUrl);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        return VersionFromReleaseUrl(response.RequestMessage?.RequestUri);
    }

    internal static string? VersionFromReleaseUrl(Uri? url)
    {
        var last = url?.Segments.LastOrDefault()?.Trim('/');
        return last is not null && url!.AbsolutePath.Contains("/releases/tag/", StringComparison.Ordinal) && Parse(last) is not null
            ? last
            : null;
    }

    /// <summary>Lo que dice <c>yt-dlp --version</c> (p. ej. "2026.08.19").</summary>
    internal static async Task<string?> GetInstalledVersionAsync(string ytDlpPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ytDlpPath, "--version")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["PATH"] = SearchPath.WithoutLinks(psi.Environment.TryGetValue("PATH", out var path) ? path : null);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo ejecutar yt-dlp.");
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var version = output.Trim();
        return process.ExitCode == 0 && Parse(version) is not null ? version : null;
    }

    /// <summary>Si <paramref name="candidate"/> es posterior a <paramref name="installed"/> ("2026.12.06" frente a "2026.08.19", "2026.12.06.1"…).</summary>
    public static bool IsNewer(string candidate, string installed)
    {
        var (a, b) = (Parse(candidate), Parse(installed));
        if (a is null || b is null) return false;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var (x, y) = (i < a.Length ? a[i] : 0, i < b.Length ? b[i] : 0);
            if (x != y) return x > y;
        }
        return false;
    }

    private static int[]? Parse(string version)
    {
        var parts = version.Split('.');
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        return parts.Length >= 3 ? numbers : null;
    }
}
