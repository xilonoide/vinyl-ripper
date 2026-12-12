using VinylRipper.Configuration;

namespace VinylRipper.Ripping;

/// <summary>Una pista que falló en una carpeta de descarga, tal como se guarda en <see cref="FailedTracksLog"/>.</summary>
/// <param name="Path">El MP3 que debía generar, relativo a la carpeta de descarga ("Disco (1999)/Artista - Canción.mp3").</param>
/// <param name="Attempts">Fuentes probadas y su error.</param>
/// <param name="Lasting">Falló por algo que no cambia reintentando (<see cref="FailedTracksLog.IsLasting"/>).</param>
public sealed record FailedTrack(string Path, List<RipAttempt> Attempts, bool Lasting, DateTime At);

/// <summary>
/// Las pistas que han fallado en una carpeta de descarga, en <c>vinyl-ripper-fallidas.json</c> dentro de ella.
/// Así, al continuar una descarga cortada, las que fallaron por algo que no va a cambiar (no están en YouTube,
/// el vídeo es demasiado largo o no está disponible) no se vuelven a intentar cada vez; las que fallaron por
/// algo pasajero (YouTube bloqueando, la red, la app cerrada) sí. Se apunta pista a pista, al momento: la app
/// se puede cerrar a mitad de una descarga de miles de pistas. Una pista que se baja bien se borra de aquí.
/// </summary>
public sealed class FailedTracksLog
{
    public const string FileName = "vinyl-ripper-fallidas.json";

    private readonly object _gate = new();
    private readonly string _folder;
    private readonly JsonFileStore<List<FailedTrack>> _store;
    private readonly Dictionary<string, FailedTrack> _tracks;

    public FailedTracksLog(string outputFolder)
    {
        _folder = outputFolder;
        _store = new JsonFileStore<List<FailedTrack>>(Path.Combine(outputFolder, FileName));
        _tracks = (File.Exists(_store.FilePath) ? _store.Load() : [])
            .Where(t => !string.IsNullOrEmpty(t.Path))
            .GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Falló por algo que no se arregla reintentando: ni YouTube bloqueando, ni la red, ni la app cerrada o la
    /// pasada parada antes de intentarla. Las que se saltaron por tardar demasiado cuentan como que no cambian
    /// (un vídeo larguísimo); el usuario siempre puede reintentarlas.
    /// </summary>
    public static bool IsLasting(IReadOnlyList<RipAttempt> attempts) =>
        attempts.Count > 0 && attempts.All(a => a.Error != RipService.NotTriedMessage && !RipService.IsPassingError(a.Error));

    /// <summary>Si la pista del MP3 <paramref name="mp3Path"/> falló antes por algo que no cambia, cómo; si no, null.</summary>
    public FailedTrack? LastingFailure(string mp3Path)
    {
        lock (_gate)
            return _tracks.TryGetValue(Relative(mp3Path), out var t) && t.Lasting ? t : null;
    }

    public void Failed(string mp3Path, IReadOnlyList<RipAttempt> attempts)
    {
        // Las que no se llegaron a intentar no aportan nada: si ya había un motivo, se queda.
        if (attempts.All(a => a.Error == RipService.NotTriedMessage)) return;
        lock (_gate)
        {
            var path = Relative(mp3Path);
            _tracks[path] = new FailedTrack(path, attempts.ToList(), IsLasting(attempts), DateTime.Now);
            Save();
        }
    }

    public void Succeeded(string mp3Path)
    {
        lock (_gate)
            if (_tracks.Remove(Relative(mp3Path))) Save();
    }

    /// <summary>Guardar no es imprescindible: si el archivo está bloqueado, la descarga sigue y se reintenta en el siguiente cambio.</summary>
    private void Save()
    {
        try
        {
            if (_tracks.Count == 0) { if (File.Exists(_store.FilePath)) File.Delete(_store.FilePath); }
            else _store.Save(_tracks.Values.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Relative(string mp3Path) => Path.GetRelativePath(_folder, mp3Path);
}
