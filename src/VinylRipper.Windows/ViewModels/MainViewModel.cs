using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VinylRipper.Configuration;
using VinylRipper.Discogs;
using VinylRipper.Preview;
using VinylRipper.Ripping;
using VinylRipper.Windows.Dialogs;
using VinylRipper.YouTube;

namespace VinylRipper.Windows.ViewModels;

/// <summary>
/// Ventana principal. Tres niveles de navegación (fuente → discos → pistas) y una lista de
/// pistas seleccionadas, agrupadas por disco, que se descargan a MP3.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly HttpClient _http = DiscogsClient.CreateHttpClient();

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _tracksCts;
    private CancellationTokenSource? _downloadCts;
    private bool _restoringState;
    /// <summary>Mientras se añaden o quitan pistas en bloque, se guarda una sola vez al final.</summary>
    private bool _batchingSelection;

    public MainViewModel(AppServices services)
    {
        _services = services;

        ReleasesView = CollectionViewSource.GetDefaultView(Releases);
        ReleasesView.Filter = FilterRelease;

        var selectedView = new ListCollectionView(Selected);
        selectedView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TrackSelection.Release) + "." + nameof(ReleaseSummary.DisplayName)));
        SelectedView = selectedView;

        _searchFilter = services.Settings.SearchFilter;
        _lastOutputFolder = services.Settings.LastOutputFolder;
        _hasToken = services.DiscogsToken is not null;

        foreach (var t in services.Settings.SelectedTracks)
        {
            var release = new ReleaseSummary(t.ReleaseId, t.Artist, t.ReleaseTitle, t.Year, t.Format, t.Thumb);
            Selected.Add(new TrackSelection(release, new Track(t.Position, t.TrackTitle, t.TrackArtist, t.Duration), t.Index, t.TotalTracks));
        }
        Selected.CollectionChanged += Selected_CollectionChanged;
        Player.PlaybackFailed += (title, reason) =>
            ShowMessage?.Invoke("No se pudo reproducir", $"{title}\n\n{reason}", MessageKind.Error);

        UpdateStatus();
    }

    // ------------------------------------------------------------------ callbacks de la ventana

    /// <summary>Abre la ventana de configuración (modal) y devuelve si cambió el token.</summary>
    public Func<bool>? RequestSettings { get; set; }

    public Action<string, string, MessageKind>? ShowMessage { get; set; }

    /// <summary>Aviso con un botón de acción (título, mensaje, tipo, texto del botón); true si se pulsa.</summary>
    public Func<string, string, MessageKind, string, bool>? AskAction { get; set; }

    // ------------------------------------------------------------------ estado

    /// <summary>Nivel 1: árbol Colección/carpetas, Deseados, Inventario, Listas.</summary>
    public ObservableCollection<SourceNode> Sources { get; } = [];

    /// <summary>Nivel 2: discos de la fuente elegida.</summary>
    public ObservableCollection<ReleaseSummary> Releases { get; } = [];
    public ICollectionView ReleasesView { get; }

    /// <summary>Nivel 3: pistas del disco enfocado.</summary>
    public ObservableCollection<TrackSelection> Tracks { get; } = [];

    /// <summary>Pistas acumuladas para descargar.</summary>
    public ObservableCollection<TrackSelection> Selected { get; } = [];
    public ICollectionView SelectedView { get; }

    [ObservableProperty] private SourceNode? _selectedSource;
    [ObservableProperty] private ReleaseSummary? _focusedRelease;
    [ObservableProperty] private bool _isLoadingTracks;
    [ObservableProperty] private string _searchFilter;

    /// <summary>
    /// Pistas de la última descarga que no fueron del todo bien, por <see cref="TrackSelection.Key"/>:
    /// en las listas salen en amarillo (bajadas de otra fuente) o en rojo (sin bajar).
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<string, TrackMark> _downloadMarks = new Dictionary<string, TrackMark>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSourcesCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddReleasesCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddTracksCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveFromSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSelectedCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private string? _busyText;
    [ObservableProperty] private double? _busyPercent;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _hasToken;
    [ObservableProperty] private string? _lastOutputFolder;
    [ObservableProperty] private int _visibleReleaseCount;

    public bool IsProgressIndeterminate => BusyPercent is null;

    public string TracksHeader => FocusedRelease is null ? "Pistas" : $"Pistas · {FocusedRelease.Artist} – {FocusedRelease.Title}";

    partial void OnBusyPercentChanged(double? value) => OnPropertyChanged(nameof(IsProgressIndeterminate));

    partial void OnFocusedReleaseChanged(ReleaseSummary? value)
    {
        OnPropertyChanged(nameof(TracksHeader));
        _ = LoadTracksAsync(value);
    }

    partial void OnSearchFilterChanged(string value)
    {
        _services.Settings.SearchFilter = value;
        _services.Save();
        ReleasesView.Refresh();
        UpdateStatus();
    }

    partial void OnSelectedSourceChanged(SourceNode? value)
    {
        if (value is null) return;
        if (!value.IsLeaf)
        {
            // Los grupos sólo se expanden; el contenido lo cargan las hojas.
            value.IsExpanded = true;
            return;
        }
        if (!_restoringState)
        {
            _services.Settings.SelectedListKey = value.List!.Key;
            _services.Save();
        }
        _ = LoadReleasesAsync(value.List!);
    }

    private void Selected_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_batchingSelection) OnSelectionChanged();
    }

    /// <summary>Persiste la selección entera y refresca botones y estado.</summary>
    private void OnSelectionChanged()
    {
        _services.Settings.SelectedTracks = Selected.Select(s => new SavedTrack
        {
            ReleaseId = s.Release.ReleaseId, Artist = s.Release.Artist, ReleaseTitle = s.Release.Title,
            Year = s.Release.Year, Format = s.Release.Format, Thumb = s.Release.Thumb,
            Index = s.Index, TotalTracks = s.TotalTracks, Position = s.Track.Position,
            TrackTitle = s.Track.Title, TrackArtist = s.Track.Artist, Duration = s.Track.Duration,
        }).ToList();
        _services.Save();
        DownloadCommand.NotifyCanExecuteChanged();
        ClearSelectedCommand.NotifyCanExecuteChanged();
        UpdateStatus();
    }

    private bool FilterRelease(object o)
    {
        if (string.IsNullOrWhiteSpace(SearchFilter)) return true;
        if (o is not ReleaseSummary r) return false;
        var f = SearchFilter.Trim();
        return r.Artist.Contains(f, StringComparison.CurrentCultureIgnoreCase)
            || r.Title.Contains(f, StringComparison.CurrentCultureIgnoreCase)
            || (r.Year?.ToString().Contains(f, StringComparison.Ordinal) ?? false)
            || (r.Format?.Contains(f, StringComparison.CurrentCultureIgnoreCase) ?? false);
    }

    private void UpdateStatus()
    {
        VisibleReleaseCount = ReleasesView.Cast<object>().Count();
        var total = Releases.Count;
        var discos = VisibleReleaseCount == total ? $"{total} discos" : $"{VisibleReleaseCount} de {total} discos";
        var releases = Selected.Select(s => s.Release.ReleaseId).Distinct().Count();
        StatusText = $"{discos} · {Selected.Count} pistas de {releases} discos seleccionadas";
    }

    // ------------------------------------------------------------------ arranque

    public async Task InitializeAsync()
    {
        if (!HasToken)
        {
            StatusText = "Configura tu token de Discogs en ⚙ para empezar.";
            return;
        }
        await RefreshSourcesAsync();
    }

    // ------------------------------------------------------------------ nivel 1: fuentes

    private bool CanRefreshSources() => !IsBusy && HasToken;

    [RelayCommand(CanExecute = nameof(CanRefreshSources))]
    private async Task RefreshSourcesAsync()
    {
        var token = _services.DiscogsToken;
        if (token is null) { HasToken = false; return; }

        var wantedKey = SelectedSource?.List?.Key ?? _services.Settings.SelectedListKey;

        IsBusy = true; BusyText = "Cargando listas de Discogs…"; BusyPercent = null;
        try
        {
            var client = new DiscogsClient(_http, token);
            var lists = await client.GetAvailableListsAsync();

            _restoringState = true;
            Sources.Clear();
            foreach (var node in BuildTree(lists)) Sources.Add(node);

            var leaves = Sources.SelectMany(n => n.Flatten()).Where(n => n.IsLeaf).ToList();
            var wanted = leaves.FirstOrDefault(n => n.List!.Key == wantedKey) ?? leaves.FirstOrDefault();
            if (wanted is not null)
            {
                ExpandAncestors(wanted);
                wanted.IsSelected = true;
                SelectedSource = wanted;
            }
            _restoringState = false;

            if (wanted is not null && wanted.List!.Key != _services.Settings.SelectedListKey)
            {
                _services.Settings.SelectedListKey = wanted.List.Key;
                _services.Save();
            }
        }
        catch (DiscogsException ex)
        {
            ShowMessage?.Invoke("Discogs", ex.Message, MessageKind.Error);
        }
        finally
        {
            _restoringState = false;
            IsBusy = false; BusyText = null;
        }
    }

    private static IEnumerable<SourceNode> BuildTree(IReadOnlyList<DiscogsListDescriptor> lists)
    {
        var collection = new SourceNode("Colección", "📚") { IsExpanded = true };
        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.CollectionFolder))
            collection.Children.Add(new SourceNode(l.Name, l.Id == 0 ? "🗂" : "📁", l));
        yield return collection;

        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.Wantlist))
            yield return new SourceNode(l.Name, "♥", l);

        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.Inventory))
            yield return new SourceNode(l.Name, "🏷", l);

        var userLists = lists.Where(l => l.Kind == DiscogsListKind.UserList).ToList();
        if (userLists.Count > 0)
        {
            var group = new SourceNode("Listas", "📝") { IsExpanded = true };
            foreach (var l in userLists) group.Children.Add(new SourceNode(l.Name, "📄", l));
            yield return group;
        }
    }

    private void ExpandAncestors(SourceNode target)
    {
        foreach (var root in Sources)
            if (root != target && root.Flatten().Contains(target))
                root.IsExpanded = true;
    }

    // ------------------------------------------------------------------ nivel 2: discos

    private async Task LoadReleasesAsync(DiscogsListDescriptor list)
    {
        _loadCts?.Cancel();
        Releases.Clear();
        FocusedRelease = null;
        UpdateStatus();

        var token = _services.DiscogsToken;
        if (token is null) return;

        var cts = _loadCts = new CancellationTokenSource();
        IsBusy = true; BusyText = $"Cargando {list.Name}…"; BusyPercent = null;
        try
        {
            var client = new DiscogsClient(_http, token);
            var progress = new Progress<PageProgress>(p =>
            {
                if (cts.IsCancellationRequested) return;
                BusyText = $"Cargando {list.Name}… página {p.Page} de {p.Pages}";
                BusyPercent = p.Pages > 1 ? 100.0 * p.Page / p.Pages : null;
            });
            var releases = await client.GetListReleasesAsync(list, progress, cts.Token);
            if (cts.IsCancellationRequested) return;

            foreach (var r in releases) Releases.Add(r);
            UpdateStatus();
        }
        catch (OperationCanceledException) { }
        catch (DiscogsException ex)
        {
            if (!cts.IsCancellationRequested)
                ShowMessage?.Invoke("Discogs", ex.Message, MessageKind.Error);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsBusy = false; BusyText = null; BusyPercent = null;
            }
        }
    }

    // ------------------------------------------------------------------ nivel 3: pistas

    private async Task LoadTracksAsync(ReleaseSummary? release)
    {
        _tracksCts?.Cancel();
        Tracks.Clear();
        if (release is null) { IsLoadingTracks = false; return; }

        var cts = _tracksCts = new CancellationTokenSource();
        IsLoadingTracks = true;
        try
        {
            var details = await GetDetailsAsync(release.ReleaseId, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var t in ToSelections(release, details)) Tracks.Add(t);
        }
        catch (OperationCanceledException) { }
        catch (DiscogsException ex)
        {
            if (!cts.IsCancellationRequested)
                ShowMessage?.Invoke("Discogs", ex.Message, MessageKind.Error);
        }
        finally
        {
            if (ReferenceEquals(_tracksCts, cts)) IsLoadingTracks = false;
        }
    }

    /// <summary>Detalle del disco: de la caché en disco si ya se pidió alguna vez; si no, de la API.</summary>
    private Task<ReleaseDetails> GetDetailsAsync(long releaseId, CancellationToken ct) =>
        _services.Releases.GetOrFetchAsync(releaseId, fetchCt =>
        {
            var token = _services.DiscogsToken ?? throw new DiscogsException("Falta el token de Discogs.");
            return new DiscogsClient(_http, token).GetReleaseAsync(releaseId, fetchCt);
        }, ct);

    /// <summary>
    /// Discos que ya están enteros en Seleccionados (se guardan en settings.json con su número total de
    /// pistas): añadirlos otra vez no aporta nada, así que ni se pide su tracklist.
    /// </summary>
    private HashSet<long> ReleasesFullySelected() =>
        Selected.GroupBy(s => s.Release.ReleaseId)
            .Where(g => g.First().TotalTracks > 0 && g.Select(s => s.Index).Distinct().Count() >= g.First().TotalTracks)
            .Select(g => g.Key)
            .ToHashSet();

    private static IEnumerable<TrackSelection> ToSelections(ReleaseSummary release, ReleaseDetails details)
    {
        // Completamos año/artista si la lista no los traía (p. ej. listas personalizadas).
        var full = release with
        {
            Artist = string.IsNullOrEmpty(release.Artist) ? details.Artist : release.Artist,
            Year = release.Year ?? details.Year,
        };
        var total = details.Tracks.Count;
        return details.Tracks.Select((t, i) => new TrackSelection(full, t, i + 1, total));
    }

    // ------------------------------------------------------------------ selección

    private bool CanAct() => !IsBusy;

    /// <summary>Pausa antes de reintentar los discos o pistas que han fallado: un error de Discogs o YouTube suele ser pasajero.</summary>
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Añade todas las pistas de los discos marcados (lee su tracklist si hace falta). Un disco que falla
    /// no interrumpe a los demás: al final se reintentan una vez y, si alguno sigue fallando, se avisa de
    /// todos a la vez, con un botón para volver a intentarlo.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task AddReleasesAsync(IList? items)
    {
        if (items is null) return;
        var complete = ReleasesFullySelected();
        var pending = items.OfType<ReleaseSummary>().Where(r => !complete.Contains(r.ReleaseId)).ToList();

        while (pending.Count > 0)
        {
            List<(ReleaseSummary Release, string Error)> failed;
            IsBusy = true;
            try
            {
                failed = await ReadReleasesAsync(pending, "Leyendo pistas");
                if (failed.Count > 0)
                {
                    BusyText = $"Reintentando {Plural(failed.Count, "disco que ha fallado", "discos que han fallado")}…";
                    BusyPercent = null;
                    await Task.Delay(RetryPause);
                    failed = await ReadReleasesAsync(failed.Select(f => f.Release).ToList(), "Reintentando");
                }
            }
            finally
            {
                IsBusy = false; BusyText = null; BusyPercent = null;
            }

            if (failed.Count == 0) return;
            var message = $"No se han podido leer las pistas de {Plural(failed.Count, "disco", "discos")}, ni al reintentarlo:\n\n" +
                          FormatFailures(failed.Select(f => (f.Release.DisplayName, f.Error)).ToList()) +
                          "\n\nPuedes reintentarlo ahora o, más tarde, volver a marcarlos y pulsar «Añadir discos completos».";
            if (AskAction?.Invoke("Discogs", message, MessageKind.Warning, "Reintentar") != true) return;
            pending = failed.Select(f => f.Release).ToList();
        }
    }

    /// <summary>Lee el tracklist de cada disco y añade sus pistas; devuelve los que han fallado, sin avisar.</summary>
    private async Task<List<(ReleaseSummary Release, string Error)>> ReadReleasesAsync(IReadOnlyList<ReleaseSummary> releases, string verb)
    {
        var failed = new List<(ReleaseSummary, string)>();
        for (var i = 0; i < releases.Count; i++)
        {
            var r = releases[i];
            BusyText = $"{verb} {i + 1}/{releases.Count} · {r.DisplayName}";
            BusyPercent = releases.Count > 1 ? 100.0 * i / releases.Count : null;
            try
            {
                var details = await GetDetailsAsync(r.ReleaseId, CancellationToken.None);
                AddUnique(ToSelections(r, details));
            }
            catch (DiscogsException ex)
            {
                failed.Add((r, ex.Message));
            }
        }
        return failed;
    }

    /// <summary>
    /// Lista de fallos para un aviso: "• qué" por línea y, si todos comparten motivo, el motivo una sola
    /// vez al final (si no, cada uno en su línea). Como mucho <paramref name="max"/> líneas.
    /// </summary>
    private static string FormatFailures(IReadOnlyList<(string What, string Error)> failures, int max = 25)
    {
        var sameError = failures.Select(f => f.Error).Distinct().Count() == 1;
        var lines = failures.Take(max).Select(f => sameError ? $"• {f.What}" : $"• {f.What}: {f.Error}");
        var text = string.Join("\n", lines);
        if (failures.Count > max) text += $"\n… y {failures.Count - max} más.";
        if (sameError) text += $"\n\nMotivo: {failures[0].Error}";
        return text;
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AddTracks(IList? items)
    {
        if (items is null) return;
        AddUnique(items.OfType<TrackSelection>().ToList());
    }

    private void AddUnique(IEnumerable<TrackSelection> tracks)
    {
        var known = Selected.Select(s => s.Key).ToHashSet();
        var changed = false;
        _batchingSelection = true;
        try
        {
            foreach (var t in tracks)
                if (known.Add(t.Key))
                {
                    Selected.Add(t);
                    changed = true;
                }
        }
        finally { _batchingSelection = false; }
        if (changed) OnSelectionChanged();
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void RemoveFromSelected(IList? items)
    {
        if (items is null) return;
        var changed = false;
        _batchingSelection = true;
        try
        {
            foreach (var t in items.OfType<TrackSelection>().ToList())
                changed |= Selected.Remove(t);
        }
        finally { _batchingSelection = false; }
        if (changed) OnSelectionChanged();
    }

    private bool CanClearSelected() => !IsBusy && Selected.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearSelected))]
    private void ClearSelected() => Selected.Clear();

    // ------------------------------------------------------------------ configuración

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task OpenSettingsAsync()
    {
        var tokenChanged = RequestSettings?.Invoke() ?? false;
        var nowHasToken = _services.DiscogsToken is not null;
        HasToken = nowHasToken;
        RefreshSourcesCommand.NotifyCanExecuteChanged();

        if (tokenChanged)
        {
            // El detalle de los discos (caché en disco) no depende de la cuenta: se conserva.
            if (nowHasToken)
                await RefreshSourcesAsync();
            else
            {
                Sources.Clear();
                Releases.Clear();
                Tracks.Clear();
                SelectedSource = null;
                StatusText = "Configura tu token de Discogs en ⚙ para empezar.";
            }
        }
    }

    // ------------------------------------------------------------------ descarga

    private bool CanDownload() => !IsBusy && Selected.Count > 0;

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        var token = _services.DiscogsToken;
        if (token is null)
        {
            ShowMessage?.Invoke("Discogs", "Configura primero tu token de Discogs.", MessageKind.Warning);
            return;
        }

        var cts = _downloadCts = new CancellationTokenSource();
        IsBusy = true; IsDownloading = true; BusyPercent = null;
        try
        {
            // 1. yt-dlp: si no está, se descarga a Documentos/vinyl-ripper/tools.
            var ytDlp = await EnsureYtDlpAsync(p => { BusyText = "Descargando yt-dlp…"; BusyPercent = p; }, cts.Token);
            BusyPercent = null;

            // 2. ffmpeg: imprescindible para MP3; no lo descargamos nosotros.
            var ffmpeg = FindFfmpegOrWarn();
            if (ffmpeg is null) return;

            // 3. Carpeta de salida numerada.
            var folder = OutputFolders.CreateNext(_services.OutputRoot);
            LastOutputFolder = folder;
            _services.Settings.LastOutputFolder = folder;
            _services.Save();

            var rip = new RipService(
                new DiscogsClient(_http, token),
                new YtDlpDownloader(new YtDlpOptions(ytDlp, ffmpeg, _services.Settings.AudioQuality, _services.Paths.TempDirectory)),
                new CoverArtEmbedder(ffmpeg, _services.Paths.TempDirectory),
                _services.Releases);

            // El tiempo estimado se cuenta por pasada: la de descarga y, aparte, cada una de reintento.
            var eta = new RipEta();
            RipPhase? lastPhase = null;
            var progress = new Progress<RipProgress>(p =>
            {
                if (p.Phase != lastPhase) { eta.Restart(); lastPhase = p.Phase; }
                BusyPercent = p.OverallPercent;
                BusyText = p.Phase switch
                {
                    RipPhase.Resolving => $"Buscando vídeos · {p.CurrentRelease}",
                    RipPhase.Downloading => DownloadStatus("Descargando", p, eta),
                    RipPhase.Retrying when p.CompletedTracks == 0 && p.ActiveTracks.Count == 0 =>
                        $"Reintentando {Plural(p.TotalTracks, "pista que ha fallado", "pistas que han fallado")}…",
                    RipPhase.Retrying => DownloadStatus("Reintentando", p, eta),
                    _ => "Terminando…",
                };
            });

            // Las pistas que fallan no interrumpen: RipService las reintenta una vez al final. Si aún
            // quedan, se avisa de todas juntas y se ofrece reintentarlas tantas veces como se quiera.
            // El reloj sólo corre mientras se descarga, no mientras el aviso espera respuesta.
            DownloadMarks = new Dictionary<string, TrackMark>();
            var startedAt = DateTime.Now;
            var clock = Stopwatch.StartNew();
            var result = await rip.RipAsync(Selected.ToList(), folder, progress, cts.Token);
            var downloaded = result.Downloaded;
            var recovered = result.RecoveredOnRetry;
            var withoutCover = result.ReleasesWithoutCover.ToList();
            var fallbacks = result.Fallbacks.ToList();
            string? logPath = null;
            while (true)
            {
                clock.Stop();
                DownloadMarks = BuildDownloadMarks(fallbacks, result.Failures);
                // Informe en el escritorio si algo no ha ido del todo bien; una vez creado, se mantiene al día.
                string? logNote = null;
                if (result.Failures.Count > 0 || fallbacks.Count > 0 || logPath is not null)
                    logNote = WriteRipLog(new RipLogData(startedAt, clock.Elapsed, folder, downloaded, result.Failures, fallbacks), ref logPath);

                var summary = BuildDownloadSummary(folder, downloaded, recovered, result.Failures, fallbacks.Count, withoutCover, logNote);
                if (result.Failures.Count == 0)
                {
                    ShowMessage?.Invoke("Descarga terminada", summary, MessageKind.Success);
                    break;
                }
                if (AskAction?.Invoke("Descarga terminada", summary, MessageKind.Warning, "Reintentar") != true) break;

                clock.Start();
                result = await rip.RetryAsync(result.Failures, folder, progress, cts.Token);
                downloaded += result.Downloaded;
                recovered += result.RecoveredOnRetry;
                withoutCover = withoutCover.Union(result.ReleasesWithoutCover).ToList();
                fallbacks.AddRange(result.Fallbacks);
            }
        }
        catch (OperationCanceledException)
        {
            ShowMessage?.Invoke("Descarga cancelada", "Se ha detenido la descarga. Lo ya bajado sigue en la carpeta de salida.", MessageKind.Info);
        }
        catch (Exception ex) when (ex is DiscogsException or YtDlpException or HttpRequestException or IOException)
        {
            ShowMessage?.Invoke("Error en la descarga", ex.Message, MessageKind.Error);
        }
        finally
        {
            IsBusy = false; IsDownloading = false; BusyText = null; BusyPercent = null;
            _downloadCts = null;
            cts.Dispose();
        }
    }

    /// <summary>"Descargando 12/956 · quedan ~48 min · Dogs · Sheep · Pigs".</summary>
    private static string DownloadStatus(string verb, RipProgress p, RipEta eta)
    {
        var text = $"{verb} {p.CompletedTracks}/{p.TotalTracks}";
        if (eta.Remaining(p.OverallPercent / 100) is { } remaining) text += " · " + RipEta.Format(remaining);
        if (p.ActiveTracks.Count > 0) text += " · " + string.Join(" · ", p.ActiveTracks);
        return text;
    }

    private static Dictionary<string, TrackMark> BuildDownloadMarks(IEnumerable<RipFallback> fallbacks, IEnumerable<RipFailure> failures)
    {
        var marks = new Dictionary<string, TrackMark>();
        foreach (var f in fallbacks)
            marks[f.Item.Selection.Key] = new TrackMark(TrackMarkKind.Fallback,
                $"Descargada de otra fuente (puede ser otra versión):\n{RipLog.DescribeSource(f.Source)}\n\n" +
                DescribeAttempts(f.Failed), f.Source);
        foreach (var f in failures)
            marks[f.Item.Selection.Key] = new TrackMark(TrackMarkKind.Failed,
                "No se ha podido descargar:\n\n" + DescribeAttempts(f.Attempts));
        return marks;
    }

    private static string DescribeAttempts(IEnumerable<RipAttempt> attempts) =>
        string.Join("\n", attempts.Select(a => $"{RipLog.DescribeSource(a.Source)}\n→ {a.Error}"));

    /// <summary>
    /// Escribe el informe de la descarga en el escritorio (o, si no hay, en la carpeta de salida) y
    /// devuelve la línea para el aviso. Si no se puede escribir, lo dice en vez de romper la descarga.
    /// </summary>
    private static string WriteRipLog(RipLogData data, ref string? path)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var directory = string.IsNullOrEmpty(desktop) ? data.OutputFolder : desktop;
        try
        {
            path = RipLog.Write(directory, data);
            return $"Informe guardado en:\n{path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"No se ha podido guardar el informe en {directory}: {ex.Message}";
        }
    }

    private static string BuildDownloadSummary(string folder, int downloaded, int recovered,
        IReadOnlyList<RipFailure> failures, int fallbacks, IReadOnlyList<string> withoutCover, string? logNote)
    {
        var summary = $"{Plural(downloaded, "pista descargada", "pistas descargadas")} en\n{folder}";
        if (recovered > 0)
            summary += $"\n\n{Plural(recovered, "falló a la primera y salió bien", "fallaron a la primera y salieron bien")} al reintentarlo.";
        if (fallbacks > 0)
            summary += $"\n\n{Plural(fallbacks, "se ha bajado de otra fuente", "se han bajado de otra fuente")} porque la suya " +
                       "no funcionaba (p. ej. el vídeo de Discogs ya no existe). Escúchalas por si son otra versión: " +
                       "salen en amarillo en la lista.";
        if (logNote is not null)
            summary += $"\n\n{logNote}";
        if (failures.Count > 0)
            summary += $"\n\n{Plural(failures.Count, "pista sigue fallando", "pistas siguen fallando")} tras reintentarlo:\n" +
                       FormatFailures(failures.Select(f => ($"{f.Release} — {f.Track}", f.Error)).ToList());
        if (withoutCover.Count > 0)
        {
            summary += "\n\nSin portada (Discogs no la tiene o no se pudo incrustar):\n" +
                       string.Join("\n", withoutCover.Take(10).Select(r => $"• {r}"));
            if (withoutCover.Count > 10) summary += $"\n… y {withoutCover.Count - 10} más.";
        }
        return summary;
    }

    /// <summary>Cancela la descarga, tras confirmarlo: pulsarlo sin querer en mitad de cientos de pistas duele.</summary>
    [RelayCommand]
    private void CancelDownload()
    {
        if (_downloadCts is null) return;
        var confirmed = AskAction?.Invoke("Cancelar la descarga",
            "¿Seguro que quieres cancelar la descarga?\n\n" +
            "Lo ya descargado se queda en la carpeta de salida. Para seguir descargando, cierra este aviso.",
            MessageKind.Warning, "Cancelar descarga") == true;
        if (confirmed) _downloadCts?.Cancel();
    }

    // ------------------------------------------------------------------ herramientas

    /// <summary>Instalación de yt-dlp en curso, compartida entre la descarga y la escucha.</summary>
    private Task<string>? _ytDlpInstall;

    /// <summary>Ruta de yt-dlp; si no está, lo descarga a Documentos/vinyl-ripper/tools.</summary>
    private async Task<string> EnsureYtDlpAsync(Action<double?>? onInstallProgress, CancellationToken ct)
    {
        var found = _services.Locator.FindYtDlp(_services.Settings.YtDlpPath);
        if (found is not null) return found;

        if (_ytDlpInstall is null)
        {
            onInstallProgress?.Invoke(null);
            var installer = new YtDlpInstaller(_http, _services.Locator);
            _ytDlpInstall = installer.InstallAsync(new Progress<DownloadProgress>(p => onInstallProgress?.Invoke(p.Percent)), CancellationToken.None);
        }
        try
        {
            return await _ytDlpInstall.WaitAsync(ct);
        }
        catch (Exception) when (_ytDlpInstall is { IsFaulted: true })
        {
            _ytDlpInstall = null; // que el siguiente intento vuelva a probar
            throw;
        }
    }

    /// <summary>Ruta de ffmpeg, o null tras avisar de cómo instalarlo.</summary>
    private string? FindFfmpegOrWarn()
    {
        var ffmpeg = _services.Locator.FindFfmpeg(_services.Settings.FfmpegPath);
        if (ffmpeg is null)
        {
            ShowMessage?.Invoke("Falta ffmpeg",
                "yt-dlp necesita ffmpeg para convertir el audio y no lo encuentro en el PATH.\n\n" +
                "Instálalo con:\n    winget install Gyan.FFmpeg\n\n" +
                "o indica su ruta en ⚙ Configuración.", MessageKind.Warning);
        }
        return ffmpeg;
    }

    // ------------------------------------------------------------------ escucha previa

    public PreviewPlayer Player { get; } = new();

    private CancellationTokenSource? _previewCts;

    /// <summary>
    /// ▶ / ■ de una pista. Si es la que suena (o se está preparando), la para; si no, para lo que
    /// sonara, baja la pista a temp/previews (spinner mientras tanto) y la reproduce. No depende de
    /// <see cref="IsBusy"/>: se puede escuchar mientras se descarga.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TogglePreviewAsync(TrackSelection? track)
    {
        if (track is null) return;

        var wasCurrent = Player.IsActive && Player.IsCurrent(track);
        _previewCts?.Cancel();
        _previewCts = null;
        Player.Stop();
        if (wasCurrent) return;

        var cts = _previewCts = new CancellationTokenSource();
        Player.BeginLoading(track);
        bool StillCurrent() => !cts.IsCancellationRequested && Player.IsCurrent(track);

        try
        {
            var ytDlp = await EnsureYtDlpAsync(null, cts.Token);
            var ffmpeg = FindFfmpegOrWarn();
            if (ffmpeg is null)
            {
                if (StillCurrent()) Player.Stop();
                return;
            }

            var previews = new TrackPreviewService(
                new YtDlpDownloader(new YtDlpOptions(ytDlp, ffmpeg, TempDirectory: _services.Paths.TempDirectory)),
                Path.Combine(_services.Paths.TempDirectory, "previews"));

            string path;
            if (DownloadMarks.TryGetValue(track.Key, out var mark) && mark.Source is { } downloadedFrom)
            {
                // Bajada de otra fuente en la última descarga: suena justo esa, la que hay en el MP3.
                path = await previews.GetFromSourceAsync(track, downloadedFrom, ct: cts.Token);
            }
            else
            {
                // Los mismos vídeos de Discogs que usaría la descarga; sin ellos, búsqueda en YouTube.
                IReadOnlyList<Video> videos = [];
                try { videos = (await GetDetailsAsync(track.Release.ReleaseId, cts.Token)).Videos; }
                catch (DiscogsException) { }
                path = await previews.GetAsync(track, videos, ct: cts.Token);
            }

            if (StillCurrent()) Player.Play(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is YtDlpException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            if (!StillCurrent()) return;
            Player.Stop();
            ShowMessage?.Invoke("No se pudo reproducir", $"{track.Track.Title}\n\n{ex.Message}", MessageKind.Error);
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts)) _previewCts = null;
        }
    }

    /// <summary>Para la escucha o cancela la que se está preparando (■ de la tira y cierre de la ventana).</summary>
    [RelayCommand]
    public void StopPreview()
    {
        _previewCts?.Cancel();
        _previewCts = null;
        Player.Stop();
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        var folder = !string.IsNullOrEmpty(LastOutputFolder) && Directory.Exists(LastOutputFolder) ? LastOutputFolder : _services.OutputRoot;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
