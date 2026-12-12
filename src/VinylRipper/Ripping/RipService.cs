using VinylRipper.Discogs;
using VinylRipper.YouTube;

namespace VinylRipper.Ripping;

/// <summary>
/// Fase del ripeo: preparando un disco, bajando sus pistas, o reintentando al final las que fallaron.
/// </summary>
public enum RipPhase { Resolving, Downloading, Retrying, Done }

/// <summary>Estado de un ripeo en curso, pensado para alimentar una barra de progreso.</summary>
/// <param name="CompletedTracks">Pistas terminadas en esta pasada (la normal o la de reintento).</param>
/// <param name="TotalTracks">Pistas de esta pasada.</param>
/// <param name="CurrentRelease">Disco que se está preparando (fase <see cref="RipPhase.Resolving"/>).</param>
/// <param name="ActiveTracks">Pistas que se están bajando ahora mismo (hasta <see cref="RipService.MaxParallelDownloads"/>).</param>
/// <param name="ActiveFraction">Suma de lo que llevan las pistas en marcha, cada una de 0 a 1.</param>
/// <param name="FailedTracks">De las terminadas en esta pasada, las que han fallado.</param>
/// <param name="PausedUntil">YouTube está bloqueando y la pasada espera hasta entonces (<see cref="ThrottleGuard"/>).</param>
public sealed record RipProgress(
    RipPhase Phase,
    int CompletedTracks,
    int TotalTracks,
    string CurrentRelease,
    IReadOnlyList<string> ActiveTracks,
    double ActiveFraction,
    int FailedTracks = 0,
    DateTimeOffset? PausedUntil = null)
{
    /// <summary>Porcentaje global 0..100.</summary>
    public double OverallPercent => TotalTracks > 0
        ? Math.Clamp(100.0 * (CompletedTracks + ActiveFraction) / TotalTracks, 0, 100)
        : 0;
}

/// <summary>
/// Una pista lista para bajar, con todo decidido: de dónde (vídeo de Discogs o búsqueda), a qué carpeta
/// y con qué nombre. Reintentarla usa exactamente lo mismo, incluidos los nombres que dependen del disco
/// entero ("Artista - Anonim A1").
/// </summary>
/// <param name="Source">Vídeo de Discogs o, si no hay, búsqueda en YouTube.</param>
/// <param name="Alternatives">Búsquedas que se prueban, por orden, si <paramref name="Source"/> falla por algo
/// que no se arregla reintentando (vídeo borrado o privado, búsqueda sin resultados…).</param>
public sealed record RipItem(
    TrackSelection Selection,
    string ReleaseName,
    string ReleaseDirectory,
    string FileName,
    string Source,
    IReadOnlyList<string> Alternatives,
    string? CoverUrl,
    ReleaseDetails? Details = null)
{
    /// <summary>Las etiquetas ID3 de la pista, con los datos de Discogs.</summary>
    public Mp3Tags Tags => Mp3Tags.From(Selection, Details);

    public IEnumerable<string> Sources => Alternatives.Prepend(Source);
}

/// <summary>Una fuente que se probó para una pista y por qué no salió.</summary>
/// <param name="TimedOut">Se cortó por tardar más de lo que se deja a una pista (<see cref="RipService.DefaultTrackTimeout"/>).</param>
public sealed record RipAttempt(string Source, string Error, bool TimedOut = false);

/// <param name="Attempts">Fuentes probadas en el último intento, por orden, con su error.</param>
public sealed record RipFailure(RipItem Item, IReadOnlyList<RipAttempt> Attempts)
{
    public string Release => Item.ReleaseName;
    public string Track => Item.Selection.Track.Title;

    /// <summary>El motivo; si se probaron varias fuentes y fallaron de forma distinta, todos.</summary>
    public string Error => string.Join(" · ", Attempts.Select(a => a.Error).Distinct());

    /// <summary>Se saltó por tardar demasiado: no se reintenta sola, sólo si el usuario lo pide.</summary>
    public bool TimedOut => Attempts.Any(a => a.TimedOut);
}

/// <summary>
/// Pista bajada de una fuente alternativa porque la suya falló (p. ej. el vídeo de Discogs ya no existe):
/// conviene escucharla, porque puede ser otra versión.
/// </summary>
/// <param name="Source">De dónde se ha bajado al final.</param>
/// <param name="Failed">Fuentes que fallaron antes, con su error.</param>
public sealed record RipFallback(RipItem Item, string Source, IReadOnlyList<RipAttempt> Failed);

/// <param name="Downloaded">MP3 generados, contando los que salieron bien al reintentar.</param>
/// <param name="Failures">Pistas que siguen fallando tras el reintento; se pueden pasar a <see cref="RipService.RetryAsync"/>.</param>
/// <param name="ReleasesWithoutCover">Discos con alguna pista descargada que se ha quedado sin portada.</param>
/// <param name="Fallbacks">Pistas descargadas, pero de una fuente alternativa.</param>
/// <param name="RecoveredOnRetry">Pistas que fallaron a la primera y salieron bien al reintentarlas.</param>
/// <param name="AlreadyThere">Pistas que no se han bajado porque su MP3 ya estaba (descarga anterior que se cortó).</param>
/// <param name="SameFile">Pistas de otra edición del mismo disco que irían al mismo MP3 que otra de la selección:
/// se baja una sola vez.</param>
/// <param name="Blocked">Se ha parado porque YouTube seguía bloqueando tras la pausa (<see cref="ThrottleGuard"/>):
/// las pistas que no se llegaron a intentar están en <see cref="Failures"/>.</param>
/// <param name="SkippedFailed">De <see cref="Failures"/>, las que no se han intentado porque ya fallaron en esta carpeta
/// por algo que no cambia (<see cref="FailedTracksLog"/>); con «Reintentar» se prueban también.</param>
public sealed record RipResult(string OutputFolder, int Downloaded, IReadOnlyList<RipFailure> Failures,
    IReadOnlyList<string> ReleasesWithoutCover, IReadOnlyList<RipFallback> Fallbacks, int RecoveredOnRetry = 0,
    int AlreadyThere = 0, int SameFile = 0, bool Blocked = false, int SkippedFailed = 0);

/// <summary>
/// Orquesta el ripeo de un conjunto de pistas: por cada disco implicado obtiene sus vídeos de Discogs
/// (de la <see cref="ReleaseDetailsCache"/> si ya se pidieron), empareja cada pista con uno (o recurre a
/// una búsqueda en YouTube) y la baja a MP3 en <c>&lt;salida&gt;/Artista - Título (Año)/Artista - Canción.mp3</c>.
/// Si hay <see cref="CoverArtEmbedder"/>, a cada MP3 recién generado se le incrusta la portada del disco
/// en Discogs (la misma en todas sus pistas) y se le ponen las etiquetas ID3 de Discogs (<see cref="Mp3Tags"/>).
/// <para>
/// Las pistas que fallan no interrumpen nada: al terminar se reintentan una vez (un error de YouTube o de
/// red suele ser pasajero) y las que sigan fallando se devuelven juntas en <see cref="RipResult.Failures"/>.
/// Si YouTube bloquea muchas seguidas, la pasada se pone en pausa y, si sigue, se para (<see cref="ThrottleGuard"/>).
/// </para>
/// </summary>
public sealed class RipService
{
    private readonly DiscogsClient _discogs;
    private readonly IAudioDownloader _downloader;
    private readonly CoverArtEmbedder? _covers;
    private readonly ReleaseDetailsCache? _releases;
    private readonly TimeSpan _retryPause;
    private readonly TimeSpan _trackTimeout;
    private readonly TimeSpan _throttlePause;

    /// <summary>
    /// Lo más que puede tardar en bajarse una pista, contando todas sus fuentes. Una canción normal tarda
    /// segundos; si pasa de aquí algo va mal (un directo que no acaba, una descarga atascada) y se salta.
    /// </summary>
    public static readonly TimeSpan DefaultTrackTimeout = TimeSpan.FromMinutes(5);

    /// <param name="releases">Si se indica, el detalle de los discos ya pedidos no se vuelve a pedir a la API.</param>
    /// <param name="retryPause">Espera antes de reintentar las pistas que fallaron (3 s si no se indica).</param>
    /// <param name="trackTimeout">Lo más que puede tardar una pista (<see cref="DefaultTrackTimeout"/> si no se indica).</param>
    /// <param name="throttlePause">Pausa cuando YouTube bloquea muchas seguidas (<see cref="ThrottleGuard.DefaultPause"/> si no se indica).</param>
    public RipService(DiscogsClient discogs, IAudioDownloader downloader, CoverArtEmbedder? covers = null,
        ReleaseDetailsCache? releases = null, TimeSpan? retryPause = null, TimeSpan? trackTimeout = null,
        TimeSpan? throttlePause = null)
    {
        _discogs = discogs;
        _downloader = downloader;
        _covers = covers;
        _releases = releases;
        _retryPause = retryPause ?? TimeSpan.FromSeconds(3);
        _trackTimeout = trackTimeout ?? DefaultTrackTimeout;
        _throttlePause = throttlePause ?? ThrottleGuard.DefaultPause;
    }

    /// <summary>
    /// Baja las pistas y, al final, reintenta una vez las que hayan fallado. Las que ya tienen su MP3 en
    /// <paramref name="outputFolder"/> (de una descarga anterior que se cortó) no se vuelven a bajar, ni las
    /// que ya fallaron ahí por algo que no cambia (<see cref="FailedTracksLog"/>), salvo con
    /// <paramref name="retryFailed"/>: ésas vuelven como fallos sin intentarlas.
    /// </summary>
    /// <param name="outputFolder">Carpeta ya creada (normalmente <see cref="OutputFolders.CreateNext"/>) o la de
    /// una descarga anterior que se quiere completar.</param>
    public async Task<RipResult> RipAsync(IReadOnlyList<TrackSelection> tracks, string outputFolder,
        IProgress<RipProgress>? progress = null, CancellationToken ct = default, bool retryFailed = false)
    {
        Directory.CreateDirectory(outputFolder);
        var log = new FailedTracksLog(outputFolder);
        var (items, skipped, sameFile, known) = await PlanAsync(tracks, outputFolder, retryFailed ? null : log, progress, ct);
        var first = await DownloadAsync(items, RipPhase.Downloading, progress, ct, log);

        // Las que se saltaron por tardar demasiado no se reintentan solas: volverían a tenerlo todo parado.
        // Y si YouTube ha bloqueado la pasada, reintentar ahora sería lo mismo.
        var result = first;
        var toRetry = first.Failures.Where(f => !f.TimedOut).ToList();
        if (toRetry.Count > 0 && !first.Blocked)
        {
            progress?.Report(new RipProgress(RipPhase.Retrying, 0, toRetry.Count, string.Empty, [], 0));
            await Task.Delay(_retryPause, ct);
            var retry = await DownloadAsync(toRetry.Select(f => f.Item).ToList(), RipPhase.Retrying, progress, ct, log);
            var order = items.Select((item, index) => (item, index)).ToDictionary(x => x.item, x => x.index);
            var failures = first.Failures.Where(f => f.TimedOut).Concat(retry.Failures).OrderBy(f => order[f.Item]).ToList();
            result = new Pass(first.Downloaded + retry.Downloaded, failures,
                first.WithoutCover.Union(retry.WithoutCover).ToList(), [.. first.Fallbacks, .. retry.Fallbacks], retry.Blocked);
        }

        progress?.Report(new RipProgress(RipPhase.Done, items.Count, items.Count, string.Empty, [], 0));
        return new RipResult(outputFolder, result.Downloaded, [.. result.Failures, .. known], result.WithoutCover, result.Fallbacks,
            RecoveredOnRetry: first.Failures.Count - result.Failures.Count, AlreadyThere: skipped, SameFile: sameFile,
            Blocked: result.Blocked, SkippedFailed: known.Count);
    }

    /// <summary>
    /// Cuántas de <paramref name="tracks"/> tienen ya su MP3 en <paramref name="outputFolder"/>: las que
    /// <see cref="RipAsync"/> se saltaría al continuar ahí una descarga que se cortó.
    /// </summary>
    public static int CountAlreadyThere(IReadOnlyList<TrackSelection> tracks, string outputFolder) =>
        CountDone(tracks, outputFolder).AlreadyThere;

    /// <summary>
    /// De <paramref name="tracks"/>, cuántas tienen ya su MP3 en <paramref name="outputFolder"/> y cuántas, sin él,
    /// ya fallaron ahí por algo que no cambia: las que <see cref="RipAsync"/> se saltaría al continuar ahí.
    /// </summary>
    public static (int AlreadyThere, int Failed) CountDone(IReadOnlyList<TrackSelection> tracks, string outputFolder)
    {
        if (!Directory.Exists(outputFolder)) return (0, 0);
        var log = new FailedTracksLog(outputFolder);
        int already = 0, failed = 0;
        foreach (var track in PlanNames(tracks, outputFolder).SelectMany(r => r.Tracks))
        {
            if (File.Exists(track.Mp3Path)) already++;
            else if (log.LastingFailure(track.Mp3Path) is not null) failed++;
        }
        return (already, failed);
    }

    /// <summary>Vuelve a intentar pistas que fallaron (p. ej. cuando el usuario pulsa "Reintentar").</summary>
    public async Task<RipResult> RetryAsync(IReadOnlyList<RipFailure> failures, string outputFolder,
        IProgress<RipProgress>? progress = null, CancellationToken ct = default)
    {
        var pass = await DownloadAsync(failures.Select(f => f.Item).ToList(), RipPhase.Retrying, progress, ct, new FailedTracksLog(outputFolder));
        progress?.Report(new RipProgress(RipPhase.Done, failures.Count, failures.Count, string.Empty, [], 0));
        return new RipResult(outputFolder, pass.Downloaded, pass.Failures, pass.WithoutCover, pass.Fallbacks,
            RecoveredOnRetry: pass.Downloaded, Blocked: pass.Blocked);
    }

    /// <summary>
    /// Baja una pista de la fuente que indica el usuario (una URL de YouTube, SoundCloud, Bandcamp… pegada a mano), sin
    /// alternativas, con la misma carpeta y nombre que ya tenía. Si ya había un MP3 (bajado de otra
    /// fuente), sólo se sustituye cuando el nuevo ha salido bien.
    /// </summary>
    public async Task<RipResult> RipFromSourceAsync(RipItem item, string source, string outputFolder,
        IProgress<RipProgress>? progress = null, CancellationToken ct = default)
    {
        var staging = item with { Source = source, Alternatives = [], FileName = item.FileName + ".nuevo" };
        var pass = await DownloadAsync([staging], RipPhase.Downloading, progress, ct);
        var staged = Path.Combine(item.ReleaseDirectory, staging.FileName + ".mp3");
        if (pass.Downloaded > 0 && File.Exists(staged))
        {
            var mp3 = Path.Combine(item.ReleaseDirectory, item.FileName + ".mp3");
            File.Move(staged, mp3, overwrite: true);
            new FailedTracksLog(outputFolder).Succeeded(mp3);
        }

        progress?.Report(new RipProgress(RipPhase.Done, 1, 1, string.Empty, [], 0));
        var failures = pass.Failures.Select(f => new RipFailure(item, f.Attempts)).ToList();
        return new RipResult(outputFolder, pass.Downloaded, failures, pass.WithoutCover, []);
    }

    private sealed record Pass(int Downloaded, IReadOnlyList<RipFailure> Failures, IReadOnlyList<string> WithoutCover,
        IReadOnlyList<RipFallback> Fallbacks, bool Blocked = false);

    /// <summary>Cómo ha ido una pista: de qué fuente salió (null si de ninguna) y qué falló por el camino.</summary>
    private sealed record Outcome(string? Source, IReadOnlyList<RipAttempt> Failed);

    /// <summary>Un disco de la selección, con su carpeta y el nombre del MP3 de cada pista elegida.</summary>
    private sealed record PlannedRelease(ReleaseSummary Release, string Name, string Directory, IReadOnlyList<PlannedTrack> Tracks);

    private sealed record PlannedTrack(TrackSelection Selection, string FileName, string Mp3Path);

    /// <summary>
    /// Carpeta y nombres de cada disco. Sólo dependen de la selección (no de Discogs), así que con la misma
    /// selección salen los mismos y se puede saber qué pistas de una descarga anterior ya están bajadas.
    /// </summary>
    private static IEnumerable<PlannedRelease> PlanNames(IReadOnlyList<TrackSelection> tracks, string outputFolder)
    {
        foreach (var group in tracks.GroupBy(t => t.Release.ReleaseId))
        {
            var release = group.First().Release;
            var name = BuildReleaseFolderName(release);
            var directory = Path.Combine(outputFolder, name);
            var ordered = group.OrderBy(t => t.Index).ToList();
            var fileNames = BuildTrackFileNames(release.Artist, ordered.Select(t => t.Track).ToList());
            yield return new PlannedRelease(release, name, directory,
                ordered.Select((t, i) => new PlannedTrack(t, fileNames[i], Path.Combine(directory, fileNames[i] + ".mp3"))).ToList());
        }
    }

    /// <summary>
    /// Decide, disco a disco, la fuente, la carpeta y el nombre de cada pista. Los vídeos de Discogs son la
    /// mejor fuente (si no hay, se busca en YouTube); la misma respuesta trae la portada a tamaño completo.
    /// Las pistas cuyo MP3 ya existe se cuentan aparte y no se planifican; un disco que ya está entero ni
    /// se pide a Discogs. Las que ya fallaron por algo que no cambia (si hay <paramref name="failedLog"/>) no se
    /// bajan: vuelven en <c>Known</c> como fallos, con su motivo de entonces. Varias ediciones del mismo disco (CD, casete, reedición…) van a la misma carpeta
    /// con los mismos nombres: cada MP3 se baja una sola vez, con la primera que lo pide.
    /// </summary>
    private async Task<(List<RipItem> Items, int Skipped, int SameFile, List<RipFailure> Known)> PlanAsync(
        IReadOnlyList<TrackSelection> tracks, string outputFolder, FailedTracksLog? failedLog,
        IProgress<RipProgress>? progress, CancellationToken ct)
    {
        var items = new List<RipItem>(tracks.Count);
        var known = new List<RipFailure>();
        var skipped = 0;
        var sameFile = 0;
        var plannedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var planned in PlanNames(tracks, outputFolder))
        {
            ct.ThrowIfCancellationRequested();
            var pending = new List<bool>(planned.Tracks.Count);
            var failedBefore = new List<FailedTrack?>(planned.Tracks.Count);
            foreach (var track in planned.Tracks)
            {
                failedBefore.Add(null);
                if (File.Exists(track.Mp3Path)) { skipped++; pending.Add(false); }
                else if (!plannedPaths.Add(track.Mp3Path)) { sameFile++; pending.Add(false); }
                else
                {
                    failedBefore[^1] = failedLog?.LastingFailure(track.Mp3Path);
                    pending.Add(true);
                }
            }
            if (!pending.Contains(true)) continue;

            var release = planned.Release;
            progress?.Report(new RipProgress(RipPhase.Resolving, items.Count + known.Count + skipped + sameFile, tracks.Count, planned.Name, [], 0));

            IReadOnlyList<Video> videos = [];
            var coverUrl = release.Thumb; // si Discogs no responde, vale la miniatura de la lista
            ReleaseDetails? details = null;
            try
            {
                var id = release.ReleaseId;
                details = _releases is null
                    ? await _discogs.GetReleaseAsync(id, ct)
                    : await _releases.GetOrFetchAsync(id, fetchCt => _discogs.GetReleaseAsync(id, fetchCt), ct);
                videos = details.Videos;
                coverUrl = details.CoverUrl ?? coverUrl;
            }
            catch (DiscogsException) { /* seguimos con búsqueda */ }

            // Se emparejan todas, también las ya bajadas, para que cada vídeo vaya a la misma pista que la otra vez.
            var usedVideos = new HashSet<string>();
            for (var i = 0; i < planned.Tracks.Count; i++)
            {
                var track = planned.Tracks[i];
                var (source, video) = TrackMatcher.ResolveSource(release.Artist, track.Selection.Track, videos, usedVideos);
                if (video is not null) usedVideos.Add(video.Uri);
                if (!pending[i]) continue;
                var alternatives = TrackMatcher.SearchSources(release.Artist, track.Selection.Track).Where(s => s != source).ToList();
                var item = new RipItem(track.Selection, planned.Name, planned.Directory, track.FileName,
                    source, alternatives, coverUrl, details);
                // Se planifica igual (con su disco ya pedido a Discogs) para poder reintentarla o bajarla de una URL.
                if (failedBefore[i] is { } before) known.Add(new RipFailure(item, before.Attempts));
                else items.Add(item);
            }
        }
        return (items, skipped, sameFile, known);
    }

    /// <summary>
    /// Pistas que se bajan a la vez. Cada una es una visita de yt-dlp a YouTube: con 2-3 simultáneas no
    /// pasa nada, pero con más YouTube empieza a responder 429/403 o a pedir "confirma que no eres un bot".
    /// </summary>
    public const int MaxParallelDownloads = 3;

    /// <summary>
    /// Baja las pistas (<see cref="MaxParallelDownloads"/> a la vez, en orden de lista) e incrusta la
    /// portada de su disco; los fallos se apuntan y se sigue con las demás.
    /// </summary>
    /// <param name="failedLog">Donde se apunta, pista a pista, lo que falla y lo que sale (null = en ningún sitio).</param>
    private async Task<Pass> DownloadAsync(IReadOnlyList<RipItem> items, RipPhase phase,
        IProgress<RipProgress>? progress, CancellationToken ct, FailedTracksLog? failedLog = null)
    {
        var guard = new ThrottleGuard(_throttlePause);
        var tracker = new PassTracker(phase, items.Count, progress, guard);
        var covers = items.GroupBy(i => i.ReleaseDirectory)
            .ToDictionary(g => g.Key, g => new ReleaseCover(this, g.First(), g.Count()));
        var failures = new List<RipFailure>();
        var fallbacks = new List<RipFallback>();
        var downloaded = 0;
        var gate = new object();

        using var slots = new SemaphoreSlim(MaxParallelDownloads);
        var work = items.Select(async item =>
        {
            await slots.WaitAsync(ct);
            var failed = false;
            var started = false;
            try
            {
                await guard.WaitAsync(tracker.Report, ct);
                if (guard.Blocked)
                {
                    lock (gate) failures.Add(new RipFailure(item, [new RipAttempt(item.Source, NotTriedMessage)]));
                    return;
                }

                started = true;
                var epoch = guard.Started();
                var outcome = await DownloadOneAsync(item, covers[item.ReleaseDirectory], tracker, ct);
                failed = outcome.Source is null;
                guard.Finished(epoch, throttled: failed && outcome.Failed is [.., var last] && IsThrottling(last.Error));
                var mp3Path = Path.Combine(item.ReleaseDirectory, item.FileName + ".mp3");
                if (failed) failedLog?.Failed(mp3Path, outcome.Failed);
                else failedLog?.Succeeded(mp3Path);
                lock (gate)
                {
                    if (failed) failures.Add(new RipFailure(item, outcome.Failed));
                    else
                    {
                        downloaded++;
                        if (outcome.Source != item.Source) fallbacks.Add(new RipFallback(item, outcome.Source, outcome.Failed));
                    }
                }
            }
            finally
            {
                if (started) tracker.Finished(item, failed);
                slots.Release();
            }
        }).ToList();
        await Task.WhenAll(work);

        // Mismo orden que la lista, aunque hayan terminado en otro.
        var order = items.Select((item, index) => (item, index)).ToDictionary(x => x.item, x => x.index);
        var sortedFailures = failures.OrderBy(f => order[f.Item]).ToList();
        var sortedFallbacks = fallbacks.OrderBy(f => order[f.Item]).ToList();
        var withoutCover = covers.Values.Where(c => c.Missing).Select(c => c.ReleaseName).ToList();
        return new Pass(downloaded, sortedFailures, withoutCover, sortedFallbacks, guard.Blocked);
    }

    /// <summary>Error de las pistas que no se llegaron a intentar porque la pasada se paró (<see cref="RipResult.Blocked"/>).</summary>
    public const string NotTriedMessage = "No se ha intentado: YouTube estaba bloqueando las descargas y se ha parado.";

    /// <summary>
    /// Baja una pista e incrusta la portada. Si la fuente falla por algo que reintentando no se arregla
    /// (el vídeo de Discogs ya no existe o es privado, la búsqueda no da nada…) prueba en el momento con
    /// las alternativas; si es algo pasajero (YouTube limitando, la red) lo deja para el reintento.
    /// </summary>
    private async Task<Outcome> DownloadOneAsync(RipItem item, ReleaseCover cover, PassTracker tracker, CancellationToken ct)
    {
        tracker.Started(item);
        try
        {
            var coverPath = await cover.GetPathAsync(ct);
            var trackProgress = new Progress<YtDlpProgress>(p => tracker.Update(item, p.Percent));

            string? mp3 = null, used = null;
            var attempts = new List<RipAttempt>();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_trackTimeout);
            foreach (var source in item.Sources)
            {
                try
                {
                    mp3 = await _downloader.DownloadMp3Async(source, item.ReleaseDirectory, item.FileName, trackProgress, limit.Token);
                    used = source;
                    break;
                }
                catch (YtDlpException ex)
                {
                    attempts.Add(new RipAttempt(source, ex.Message));
                    if (IsPassingError(ex.Message)) break;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Ha vencido el plazo de la pista, no lo ha cancelado el usuario: se salta y se sigue con las demás.
                    attempts.Add(new RipAttempt(source, TimeoutMessage(_trackTimeout), TimedOut: true));
                    break;
                }
            }
            if (mp3 is null) return new Outcome(null, attempts);

            // Portada y etiquetas de Discogs. No son imprescindibles: si la portada no entra, se prueba sólo con
            // las etiquetas; y si tampoco, el MP3 se queda tal cual.
            if (_covers is not null)
            {
                if (coverPath is null) cover.Missing = true;
                try { await _covers.EmbedAsync(mp3, coverPath, item.Tags, ct); }
                catch (Exception ex) when (ex is CoverArtException or IOException or UnauthorizedAccessException)
                {
                    if (coverPath is not null)
                    {
                        cover.Missing = true;
                        try { await _covers.EmbedAsync(mp3, null, item.Tags, ct); }
                        catch (Exception again) when (again is CoverArtException or IOException or UnauthorizedAccessException) { }
                    }
                }
            }
            return new Outcome(used, attempts);
        }
        finally
        {
            cover.TrackDone();
        }
    }

    internal static string TimeoutMessage(TimeSpan limit) =>
        $"Se ha saltado: llevaba más de {(limit.TotalMinutes >= 1 ? $"{limit.TotalMinutes:0.#} min" : $"{limit.TotalSeconds:0.#} s")} bajándose.";

    /// <summary>
    /// Errores de yt-dlp que suelen arreglarse solos (YouTube limitando, la red, un fallo del servidor):
    /// con ellos otra fuente fallaría igual, así que se deja la pista para el reintento con la misma.
    /// El resto (vídeo no disponible, privado, borrado, búsqueda vacía…) no mejora insistiendo.
    /// </summary>
    public static bool IsPassingError(string message) =>
        PassingErrorMarkers.Any(m => message.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>YouTube está bloqueando (429, 403, "confirma que no eres un bot"): ver <see cref="ThrottleGuard"/>.</summary>
    public static bool IsThrottling(string message) =>
        ThrottlingMarkers.Any(m => message.Contains(m, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ThrottlingMarkers = ["HTTP Error 429", "HTTP Error 403", "not a bot"];

    private static readonly string[] PassingErrorMarkers =
    [
        "HTTP Error 429", "HTTP Error 403", "HTTP Error 5", "not a bot", "timed out", "urlopen error",
        "WinError", "getaddrinfo", "Connection", "Temporary failure", "No se pudo ejecutar yt-dlp", "ffmpeg",
    ];

    /// <summary>
    /// Portada de un disco durante una pasada: se baja una sola vez, la primera pista que la necesita, y
    /// se borra de temp cuando termina la última pista del disco.
    /// </summary>
    private sealed class ReleaseCover(RipService owner, RipItem first, int tracks)
    {
        private readonly object _gate = new();
        private Task<string?>? _download;
        private int _remaining = tracks;

        public string ReleaseName { get; } = first.ReleaseName;

        /// <summary>Alguna pista descargada se ha quedado sin portada.</summary>
        public bool Missing { get; set; }

        public Task<string?> GetPathAsync(CancellationToken ct)
        {
            lock (_gate)
                return _download ??= owner.DownloadCoverAsync(first.Selection.Release.ReleaseId, first.CoverUrl, ct);
        }

        public void TrackDone()
        {
            if (Interlocked.Decrement(ref _remaining) != 0) return;
            if (_download is { IsCompletedSuccessfully: true, Result: { } path })
                try { File.Delete(path); } catch (IOException) { /* temp se vacía al cerrar la app */ }
        }
    }

    /// <summary>Lleva la cuenta de una pasada (terminadas, en marcha y cuánto llevan) y la va informando.</summary>
    private sealed class PassTracker(RipPhase phase, int total, IProgress<RipProgress>? progress, ThrottleGuard guard)
    {
        private readonly object _gate = new();
        private readonly List<(RipItem Item, double Fraction)> _active = [];
        private int _completed;
        private int _failed;

        public void Started(RipItem item)
        {
            lock (_gate) _active.Add((item, 0));
            Report();
        }

        public void Update(RipItem item, double percent)
        {
            lock (_gate)
            {
                var i = _active.FindIndex(a => ReferenceEquals(a.Item, item));
                if (i >= 0) _active[i] = (item, Math.Clamp(percent / 100.0, 0, 1));
            }
            Report();
        }

        public void Finished(RipItem item, bool failed)
        {
            lock (_gate)
            {
                _active.RemoveAll(a => ReferenceEquals(a.Item, item));
                _completed++;
                if (failed) _failed++;
            }
            Report();
        }

        public void Report()
        {
            if (progress is null) return;
            RipProgress snapshot;
            lock (_gate)
            {
                snapshot = new RipProgress(phase, _completed, total, string.Empty,
                    _active.Select(a => a.Item.Selection.Track.Title).ToList(), _active.Sum(a => a.Fraction),
                    _failed, guard.PausedUntil);
            }
            progress.Report(snapshot);
        }
    }

    /// <summary>Baja la portada una vez por disco a la carpeta temporal; null si no hay o falla.</summary>
    private async Task<string?> DownloadCoverAsync(long releaseId, string? url, CancellationToken ct)
    {
        if (_covers is null || string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var image = await _discogs.DownloadImageAsync(url, ct);
            return _covers.SaveCover(image, $"cover-{releaseId}");
        }
        catch (Exception ex) when (ex is DiscogsException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string BuildReleaseFolderName(ReleaseSummary release)
    {
        var name = string.IsNullOrWhiteSpace(release.Artist) ? release.Title : $"{release.Artist} - {release.Title}";
        if (release.Year is { } y and > 0) name += $" ({y})";
        return FileNameSanitizer.Sanitize(name, fallback: release.ReleaseId.ToString());
    }

    /// <summary>
    /// Nombre del MP3: "Artista - Canción". El artista es el de la pista si Discogs lo indica y, si no,
    /// el del disco. En recopilatorios ("Various") sin artista por pista queda sólo la canción.
    /// </summary>
    internal static string BuildTrackFileName(string releaseArtist, Track track)
    {
        // El título se sanea aparte: si se queda vacío ("..."), cae en la posición del vinilo.
        var title = FileNameSanitizer.Sanitize(track.Title, fallback: string.IsNullOrEmpty(track.Position) ? "pista" : track.Position);
        var artist = FileArtist(releaseArtist, track);
        return artist is null ? title : FileNameSanitizer.Sanitize($"{artist} - {title}", fallback: title);
    }

    private static string? FileArtist(string releaseArtist, Track track)
    {
        var artist = (string.IsNullOrWhiteSpace(track.Artist) ? releaseArtist : track.Artist)?.Trim();
        return string.IsNullOrEmpty(artist) || artist.Equals("Various", StringComparison.OrdinalIgnoreCase) ? null : artist;
    }

    /// <summary>
    /// Nombres de archivo para las pistas de un disco, en el mismo orden. Si varias comparten nombre
    /// (p. ej. un disco con todos los cortes llamados "Anonim") se distinguen con su posición en el
    /// vinilo: "Artista - Anonim A1", "Artista - Anonim A2"… Sin posición, o si aun así coinciden, se añade " (2)", " (3)"…
    /// </summary>
    internal static IReadOnlyList<string> BuildTrackFileNames(string releaseArtist, IReadOnlyList<Track> tracks)
    {
        var baseNames = tracks.Select(t => BuildTrackFileName(releaseArtist, t)).ToList();
        var repeated = baseNames
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            var name = baseNames[i];
            var position = tracks[i].Position.Trim();
            if (repeated.Contains(name) && position.Length > 0)
                name = FileNameSanitizer.Sanitize($"{name} {position}", fallback: position);
            result.Add(UniqueName(name, used));
        }
        return result;
    }

    /// <summary>Último recurso contra colisiones: "Intro", "Intro (2)", "Intro (3)"…</summary>
    internal static string UniqueName(string name, ISet<string> used)
    {
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
            candidate = $"{name} ({n})";
        return candidate;
    }
}
