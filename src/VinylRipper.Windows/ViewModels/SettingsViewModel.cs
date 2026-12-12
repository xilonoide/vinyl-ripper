using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VinylRipper.Discogs;
using VinylRipper.YouTube;

namespace VinylRipper.Windows.ViewModels;

public sealed record AudioQualityOption(int Value, string Label);

/// <summary>
/// Ventana de configuración. Cada propiedad se guarda en cuanto cambia; no hay botón "Guardar".
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly HttpClient _http;

    public SettingsViewModel(AppServices services, HttpClient http)
    {
        _services = services;
        _http = http;

        var s = services.Settings;
        _discogsToken = services.DiscogsToken ?? string.Empty;
        _outputRoot = s.OutputRoot ?? string.Empty;
        _ytDlpPath = s.YtDlpPath ?? string.Empty;
        _ffmpegPath = s.FfmpegPath ?? string.Empty;
        _audioQuality = AudioQualities.FirstOrDefault(q => q.Value == s.AudioQuality) ?? AudioQualities[0];

        RefreshDetected();
        RefreshReleaseCache();
        RefreshSession();
    }

    public static IReadOnlyList<AudioQualityOption> AudioQualities { get; } =
    [
        new(0, "0 · Máxima (~245 kbps VBR)"),
        new(2, "2 · Muy alta (~190 kbps VBR)"),
        new(4, "4 · Alta (~165 kbps VBR)"),
        new(5, "5 · Media (~130 kbps VBR)"),
        new(7, "7 · Baja (~100 kbps VBR)"),
        new(9, "9 · Mínima (~65 kbps VBR)"),
    ];

    /// <summary>Se activa cuando el token cambia, para que la ventana principal recargue las listas.</summary>
    public bool TokenChanged { get; private set; }

    public string DefaultOutputRoot => _services.Paths.Root;

    [ObservableProperty] private string _discogsToken;
    [ObservableProperty] private bool _showToken;
    [ObservableProperty] private string _outputRoot;
    [ObservableProperty] private string _ytDlpPath;
    [ObservableProperty] private string _ffmpegPath;
    [ObservableProperty] private AudioQualityOption _audioQuality;

    /// <summary>"✔ Guardada (importada el …)", "No hay ninguna" o por qué no se ha podido importar.</summary>
    [ObservableProperty] private string _sessionStatus = string.Empty;
    [ObservableProperty] private bool _sessionStatusIsError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveSessionCommand))]
    private bool _hasSession;

    public static string CookiesHowTo => YouTubeCookies.HowToExport;

    [ObservableProperty] private string? _detectedYtDlp;
    [ObservableProperty] private string? _detectedFfmpeg;
    [ObservableProperty] private string? _detectedDeno;

    /// <summary>"Está todo instalado" o qué falta, sobre el botón «Instalar lo que falta».</summary>
    [ObservableProperty] private string _toolsSummary = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallMissingCommand))]
    private bool _anyToolMissing;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _busyText;
    [ObservableProperty] private double? _busyPercent;
    [ObservableProperty] private string? _tokenStatus;
    [ObservableProperty] private bool _tokenStatusIsError;

    /// <summary>"267 discos guardados", "Vacía" o, justo después de vaciarla, cuántos se han borrado.</summary>
    [ObservableProperty] private string _releaseCacheText = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearReleaseCacheCommand))]
    private int _releaseCacheCount;

    partial void OnDiscogsTokenChanged(string value)
    {
        var trimmed = value.Trim();
        _services.Settings.EncryptedDiscogsToken = trimmed.Length == 0 ? null : _services.Protector.Protect(trimmed);
        _services.Save();
        TokenChanged = true;
        TokenStatus = null;
    }

    partial void OnOutputRootChanged(string value)
    {
        _services.Settings.OutputRoot = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _services.Save();
    }

    partial void OnYtDlpPathChanged(string value)
    {
        _services.Settings.YtDlpPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _services.Save();
        RefreshDetected();
    }

    partial void OnFfmpegPathChanged(string value)
    {
        _services.Settings.FfmpegPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _services.Save();
        RefreshDetected();
    }

    private void RefreshSession()
    {
        var store = _services.YouTubeSession;
        HasSession = store.Exists;
        SessionStatusIsError = store.Exists && store.Load() is null;
        SessionStatus = !store.Exists ? "No hay ninguna: descargas y escuchas van sin tu cuenta."
            : SessionStatusIsError ? "✖ La sesión guardada no se puede usar (de otro usuario de Windows o dañada): impórtala otra vez."
            : $"✔ Guardada y cifrada (importada el {store.ImportedAt:dd/MM/yyyy HH:mm}). Descargas y escuchas van con tu cuenta.";
    }

    /// <summary>Importa el cookies.txt elegido: lo guarda cifrado y borra el original.</summary>
    public void ImportSession(string cookiesTxt)
    {
        var (error, notDeleted) = _services.YouTubeSession.Import(cookiesTxt);
        RefreshSession();
        if (error is not null)
        {
            SessionStatusIsError = true;
            SessionStatus = "✖ " + error;
        }
        else
        {
            SessionStatus += notDeleted is null ? " El archivo original se ha borrado." : " " + notDeleted;
        }
    }

    private bool CanRemoveSession() => HasSession;

    [RelayCommand(CanExecute = nameof(CanRemoveSession))]
    private void RemoveSession()
    {
        try { _services.YouTubeSession.Remove(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SessionStatusIsError = true;
            SessionStatus = $"✖ No se ha podido borrar: {ex.Message}";
            return;
        }
        RefreshSession();
    }

    partial void OnAudioQualityChanged(AudioQualityOption value)
    {
        _services.Settings.AudioQuality = value.Value;
        _services.Save();
    }

    private void RefreshDetected()
    {
        DetectedYtDlp = _services.Locator.FindYtDlp(_services.Settings.YtDlpPath);
        DetectedFfmpeg = _services.Locator.FindFfmpeg(_services.Settings.FfmpegPath);
        DetectedDeno = _services.Locator.FindDeno();

        var missing = MissingTools().Select(ToolInstaller.DisplayName).ToList();
        AnyToolMissing = missing.Count > 0;
        ToolsSummary = missing.Count == 0 ? "✔ Está todo instalado." : "Falta: " + string.Join(", ", missing) + ".";
    }

    private IEnumerable<Tool> MissingTools()
    {
        if (DetectedYtDlp is null) yield return Tool.YtDlp;
        if (DetectedFfmpeg is null) yield return Tool.Ffmpeg;
        if (DetectedDeno is null) yield return Tool.Deno;
    }

    private void RefreshReleaseCache()
    {
        var releases = _services.Releases.Count;
        var discographies = _services.SourceCache.Count;
        ReleaseCacheCount = releases + discographies;
        ReleaseCacheText = ReleaseCacheCount == 0 ? "Vacía" : Describe(releases, discographies) + (ReleaseCacheCount == 1 ? " guardado" : " guardados");
    }

    /// <summary>"3 discos", "1 sello o artista", "3 discos y 2 sellos, artistas o listas"…</summary>
    private static string Describe(int releases, int discographies)
    {
        var parts = new List<string>();
        if (releases > 0) parts.Add(releases == 1 ? "1 disco" : $"{releases} discos");
        if (discographies > 0) parts.Add(discographies == 1 ? "1 sello, artista o lista" : $"{discographies} sellos, artistas o listas");
        return string.Join(" y ", parts);
    }

    private bool CanClearReleaseCache() => ReleaseCacheCount > 0;

    /// <summary>
    /// Borra la caché de discos y la de sellos, artistas y listas: la próxima vez que se necesite cada cosa se
    /// pedirá de nuevo a Discogs.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClearReleaseCache))]
    private void ClearReleaseCache()
    {
        var releases = _services.Releases.Clear();
        var discographies = _services.SourceCache.Clear();
        RefreshReleaseCache();
        ReleaseCacheText = releases + discographies == 0 ? "✔ Vaciada" : $"✔ Vaciada ({Describe(releases, discographies)})";
    }

    [RelayCommand]
    private async Task TestTokenAsync()
    {
        if (string.IsNullOrWhiteSpace(DiscogsToken))
        {
            TokenStatus = "Introduce un token.";
            TokenStatusIsError = true;
            return;
        }

        IsBusy = true; BusyText = "Comprobando token…"; BusyPercent = null;
        try
        {
            var client = new DiscogsClient(_http, DiscogsToken);
            var me = await client.GetIdentityAsync();
            TokenStatus = $"✔ Conectado como {me.Username}";
            TokenStatusIsError = false;
        }
        catch (DiscogsException ex)
        {
            TokenStatus = "✖ " + ex.Message;
            TokenStatusIsError = true;
        }
        finally
        {
            IsBusy = false; BusyText = null;
        }
    }

    /// <summary>Botones «Descargar / actualizar» de cada herramienta: baja su última versión a tools/.</summary>
    [RelayCommand]
    private Task InstallToolAsync(Tool tool) => InstallAsync([tool]);

    private bool CanInstallMissing() => AnyToolMissing;

    /// <summary>Descarga, una tras otra, las herramientas que no se encuentran.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallMissing))]
    private Task InstallMissingAsync() => InstallAsync(MissingTools().ToList());

    [ObservableProperty] private string? _toolsError;

    private async Task InstallAsync(IReadOnlyList<Tool> tools)
    {
        if (IsBusy || tools.Count == 0) return;
        ToolsError = null;
        var installer = new ToolInstaller(_http, _services.Locator);
        IsBusy = true;
        try
        {
            for (var i = 0; i < tools.Count; i++)
            {
                var name = ToolInstaller.DisplayName(tools[i]);
                var step = tools.Count > 1 ? $" ({i + 1} de {tools.Count})" : string.Empty;
                BusyText = $"Descargando {name}{step}…"; BusyPercent = null;
                var progress = new Progress<DownloadProgress>(p =>
                {
                    BusyPercent = p.Percent;
                    BusyText = $"Descargando {name}{step}… {p.BytesReceived / 1_048_576.0:0.0} MB" +
                               (p.TotalBytes is { } t ? $" de {t / 1_048_576.0:0.0} MB" : string.Empty);
                });
                try
                {
                    var path = await installer.InstallAsync(tools[i], progress);
                    // Si había una ruta manual, se vacía para que se use la recién descargada.
                    if (tools[i] == Tool.YtDlp && !string.IsNullOrWhiteSpace(YtDlpPath) && !string.Equals(YtDlpPath, path, StringComparison.OrdinalIgnoreCase))
                        YtDlpPath = string.Empty;
                    if (tools[i] == Tool.Ffmpeg && !string.IsNullOrWhiteSpace(FfmpegPath) && !string.Equals(FfmpegPath, path, StringComparison.OrdinalIgnoreCase))
                        FfmpegPath = string.Empty;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    ToolsError = $"✖ No se pudo descargar {name}: {ex.Message}";
                }
            }
        }
        finally
        {
            IsBusy = false; BusyText = null; BusyPercent = null;
            RefreshDetected();
        }
    }
}
