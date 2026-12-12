using VinylRipper.Configuration;
using VinylRipper.Discogs;
using VinylRipper.Security;
using VinylRipper.YouTube;

namespace VinylRipper.Windows;

/// <summary>
/// Servicios compartidos por todas las ventanas. Hay una única instancia de <see cref="Settings"/>
/// en memoria; cada cambio desde la UI se persiste en el acto con <see cref="Save"/>.
/// </summary>
public sealed record AppServices(AppPaths Paths, SettingsStore Store, TokenProtector Protector, ToolLocator Locator)
{
    public AppSettings Settings { get; } = Store.Load();

    /// <summary>Detalle de discos ya pedidos a Discogs (tracklist, vídeos, portada), guardado en disco.</summary>
    public ReleaseDetailsCache Releases { get; } = new(Paths.ReleaseCacheDirectory);

    /// <summary>Sesión de YouTube importada de un cookies.txt, cifrada con DPAPI; descargas y escuchas la usan si la hay.</summary>
    public YouTubeCookieStore YouTubeSession { get; } = new(Paths.YouTubeSessionFile, new DpapiSecretProtector());

    /// <summary>Discos de cada sello y artista, y de qué está hecha cada lista, ya cargados.</summary>
    public SourceCache SourceCache { get; } = new(Paths.SourceCacheDirectory);

    private readonly JsonFileStore<List<SavedSource>> _labelsFile = new(Paths.LabelsFile);
    private readonly JsonFileStore<List<SavedSource>> _listsFile = new(Paths.ListsFile);

    /// <summary>Sellos añadidos por URL (<c>labels.json</c>); se guardan con <see cref="SaveLabels"/>.</summary>
    public List<SavedSource> Labels => _labels ??= _labelsFile.Load();
    private List<SavedSource>? _labels;

    /// <summary>Listas públicas añadidas por URL (<c>lists.json</c>); se guardan con <see cref="SaveLists"/>.</summary>
    public List<SavedSource> Lists => _lists ??= _listsFile.Load();
    private List<SavedSource>? _lists;

    public void SaveLabels() => TrySave(() => _labelsFile.Save(Labels), _labelsFile.FilePath);

    public void SaveLists() => TrySave(() => _listsFile.Save(Lists), _listsFile.FilePath);

    /// <summary>
    /// Guarda la configuración. Si el archivo sigue bloqueado tras los reintentos del almacén, no se
    /// interrumpe lo que estuviera haciendo el usuario: todo el estado vive en memoria y cada guardado
    /// lo escribe entero, así que el siguiente cambio (o el cierre de la ventana) lo vuelve a intentar.
    /// </summary>
    public void Save() => TrySave(() => Store.Save(Settings), Store.FilePath);

    private static void TrySave(Action save, string path)
    {
        try
        {
            save();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"No se pudo guardar {path}: {ex.Message}");
        }
    }

    /// <summary>Token de Discogs en claro, o null si no hay o no se puede descifrar (otra máquina/usuario).</summary>
    public string? DiscogsToken => Protector.TryUnprotect(Settings.EncryptedDiscogsToken);

    /// <summary>Raíz donde se crean las carpetas de descarga numeradas.</summary>
    public string OutputRoot => string.IsNullOrWhiteSpace(Settings.OutputRoot) ? Paths.Root : Settings.OutputRoot;
}
