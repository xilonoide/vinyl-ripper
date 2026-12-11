namespace VinylRipper.Configuration;

/// <summary>Carga y guarda <see cref="AppSettings"/> en <c>settings.json</c> (ver <see cref="JsonFileStore{T}"/>).</summary>
public sealed class SettingsStore
{
    private readonly AppPaths _paths;
    private readonly JsonFileStore<AppSettings> _file;

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
        _file = new JsonFileStore<AppSettings>(paths.SettingsFile);
    }

    public string FilePath => _file.FilePath;

    public AppSettings Load() => _file.Load();

    /// <summary>Guarda y, de paso, deja creadas las carpetas de la app (tools, temp).</summary>
    public void Save(AppSettings settings)
    {
        _paths.EnsureCreated();
        _file.Save(settings);
    }

    /// <summary>Intentos de guardado antes de rendirse (~1,5 s en total en el peor caso).</summary>
    internal const int SaveAttempts = JsonFileStore<AppSettings>.SaveAttempts;

    /// <summary>25, 50, 100, 200, 400, 400… ms.</summary>
    internal static TimeSpan RetryDelay(int attempt) => JsonFileStore<AppSettings>.RetryDelay(attempt);
}
