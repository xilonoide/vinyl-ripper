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
        _yearFrom = services.Settings.YearFrom;
        _yearTo = services.Settings.YearTo;
        _yearFromText = _yearFrom?.ToString() ?? string.Empty;
        _yearToText = _yearTo?.ToString() ?? string.Empty;
        _selectedReleaseOrder = ReleaseOrders.FirstOrDefault(o => o.Value == services.Settings.ReleaseOrder) ?? ReleaseOrders[0];
        ApplyReleaseOrder();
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

    /// <summary>
    /// Aviso con dos opciones (título, mensaje, tipo, acción principal, segunda opción): true con la
    /// principal, false con la segunda, null si se cierra sin elegir.
    /// </summary>
    public Func<string, string, MessageKind, string, string, bool?>? AskChoice { get; set; }

    /// <summary>Elegir el cookies.txt con la sesión de YouTube para importarlo; null si se cancela.</summary>
    public Func<string?>? PickCookiesFile { get; set; }

    /// <summary>Abre el popup de la URL manual (nombre de la pista, descarga que lanza al aceptar).</summary>
    public Action<string, ManualUrlDownload>? AskManualUrl { get; set; }

    /// <summary>
    /// Abre el popup para añadir un sello o una lista (título, explicación y la comprobación, que devuelve
    /// null si se ha añadido o el error que mostrar).
    /// </summary>
    public Action<string, string, Func<string, CancellationToken, Task<string?>>>? AskSourceUrl { get; set; }

    // ------------------------------------------------------------------ estado

    /// <summary>Nivel 1: árbol Colección/carpetas, Deseados, Inventario, Listas, Sellos.</summary>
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

    /// <summary>Carga de los discos de la fuente elegida, con su propio aviso en la columna «Discos».</summary>
    [ObservableProperty] private bool _isLoadingReleases;
    [ObservableProperty] private string? _releasesLoadingText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReleasesLoadingIndeterminate))]
    private double? _releasesLoadingPercent;

    public bool IsReleasesLoadingIndeterminate => ReleasesLoadingPercent is null;
    [ObservableProperty] private string _searchFilter;

    /// <summary>Texto de los campos «Desde» y «Hasta»; cuentan cuando están vacíos o tienen un año de 4 cifras.</summary>
    [ObservableProperty] private string _yearFromText;
    [ObservableProperty] private string _yearToText;
    private int? _yearFrom;
    private int? _yearTo;

    /// <summary>
    /// Pistas de la última descarga que no fueron del todo bien, por <see cref="TrackSelection.Key"/>:
    /// en las listas salen en amarillo (bajadas de otra fuente) o en rojo (sin bajar); en verde, las que
    /// se han bajado luego de una URL manual.
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<string, TrackMark> _downloadMarks = new Dictionary<string, TrackMark>();

    /// <summary>Lo decidido en la última descarga (carpeta, nombre…) para cada pista marcada: con la URL manual se reutiliza.</summary>
    private Dictionary<string, RipItem> _markedItems = new();
    private string? _markedFolder;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSourcesCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddReleasesCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddSideACommand))]
    [NotifyCanExecuteChangedFor(nameof(AddTracksCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveFromSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadFromManualUrlCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddSourceCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveSourceCommand))]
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

    partial void OnYearFromTextChanged(string value) => ApplyYear(value, isFrom: true);

    partial void OnYearToTextChanged(string value) => ApplyYear(value, isFrom: false);

    /// <summary>
    /// Aplica un campo de año: vacío quita el límite, y un año de 4 cifras lo pone. Mientras se escribe
    /// (1, 2 o 3 cifras) se deja el filtro como estaba, para que la lista no se vacíe a cada tecla.
    /// </summary>
    private void ApplyYear(string text, bool isFrom)
    {
        var trimmed = text.Trim();
        int? year;
        if (trimmed.Length == 0) year = null;
        else if (trimmed.Length == 4 && int.TryParse(trimmed, out var y)) year = y;
        else return;

        if (isFrom)
        {
            if (_yearFrom == year) return;
            _yearFrom = _services.Settings.YearFrom = year;
        }
        else
        {
            if (_yearTo == year) return;
            _yearTo = _services.Settings.YearTo = year;
        }
        _services.Save();
        ReleasesView.Refresh();
        UpdateStatus();
    }

    /// <summary>Las formas de ordenar la lista de discos, como salen en el desplegable.</summary>
    public IReadOnlyList<ReleaseOrderOption> ReleaseOrders { get; } =
    [
        new(ReleaseOrder.Original, "Como en Discogs"),
        new(ReleaseOrder.YearNewestFirst, "Año: más reciente primero"),
        new(ReleaseOrder.YearOldestFirst, "Año: más antiguo primero"),
        new(ReleaseOrder.NameAscending, "Nombre: A → Z"),
        new(ReleaseOrder.NameDescending, "Nombre: Z → A"),
    ];

    [ObservableProperty] private ReleaseOrderOption _selectedReleaseOrder;

    partial void OnSelectedReleaseOrderChanged(ReleaseOrderOption value)
    {
        _services.Settings.ReleaseOrder = value.Value;
        _services.Save();
        ApplyReleaseOrder();
    }

    private bool SortsByYear => SelectedReleaseOrder.Value is ReleaseOrder.YearNewestFirst or ReleaseOrder.YearOldestFirst;

    /// <summary>Ordena la vista (no la colección: así "Como en Discogs" vuelve al orden de origen).</summary>
    private void ApplyReleaseOrder()
    {
        if (ReleasesView is not ListCollectionView view) return;
        view.CustomSort = SelectedReleaseOrder.Value == ReleaseOrder.Original
            ? null
            : new ReleaseOrderComparer(SelectedReleaseOrder.Value, YearOf);
    }

    private bool FilterRelease(object o)
    {
        if (o is not ReleaseSummary r) return false;
        if (!YearFilter.Matches(YearOf(r), _yearFrom, _yearTo)) return false;
        if (string.IsNullOrWhiteSpace(SearchFilter)) return true;
        var f = SearchFilter.Trim();
        return r.Artist.Contains(f, StringComparison.CurrentCultureIgnoreCase)
            || r.Title.Contains(f, StringComparison.CurrentCultureIgnoreCase)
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
        await LoadSourcesAsync();
    }

    // ------------------------------------------------------------------ nivel 1: fuentes

    private bool CanRefreshSources() => !IsBusy && HasToken;

    /// <summary>
    /// Botón de recargar: el árbol y la fuente abierta se vuelven a pedir a Discogs, también los discos de
    /// sus sellos y artistas aunque estén en la caché.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefreshSources))]
    private async Task RefreshSourcesAsync()
    {
        _refreshDiscographies = true;
        try { await LoadSourcesAsync(); }
        finally { _refreshDiscographies = false; }
    }

    /// <summary>Lo pide el botón de recargar y lo consume la siguiente carga de discos.</summary>
    private bool _refreshDiscographies;

    private async Task LoadSourcesAsync()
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
            foreach (var node in BuildTree(lists, _services.Lists, _services.Labels)) Sources.Add(node);
            RefreshMissingYears();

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
            // Si al elegir la fuente ha empezado a cargar sus discos, el aviso de "Cargando…" es suyo.
            IsBusy = false; BusyText = null;
        }
    }

    /// <summary>De qué fuente son los discos que se ven (o se están cargando) en «Discos».</summary>
    private string? _shownListKey;

    private static IEnumerable<SourceNode> BuildTree(IReadOnlyList<DiscogsListDescriptor> lists,
        IReadOnlyList<SavedSource> addedLists, IReadOnlyList<SavedSource> addedLabels)
    {
        var collection = new SourceNode("Colección", "📚") { IsExpanded = true };
        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.CollectionFolder))
            collection.Children.Add(new SourceNode(l.Name, l.Id == 0 ? "🗂" : "📁", l));
        yield return collection;

        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.Wantlist))
            yield return new SourceNode(l.Name, "♥", l);

        foreach (var l in lists.Where(l => l.Kind == DiscogsListKind.Inventory))
            yield return new SourceNode(l.Name, "🏷", l);

        // Listas: las del usuario y, detrás, las públicas que ha añadido por URL (si una es suya, sale sólo una vez).
        var listsGroup = new SourceNode("Listas", "📝") { IsExpanded = true, AddKind = DiscogsListKind.UserList };
        var userLists = lists.Where(l => l.Kind == DiscogsListKind.UserList).ToList();
        foreach (var l in userLists) listsGroup.Children.Add(new SourceNode(l.Name, "📄", l));
        foreach (var saved in addedLists.Where(s => userLists.All(l => l.Id != s.Id)))
            listsGroup.Children.Add(AddedNode(DiscogsListKind.UserList, saved));
        yield return listsGroup;

        var labelsGroup = new SourceNode("Sellos", "💿") { IsExpanded = true, AddKind = DiscogsListKind.Label };
        foreach (var saved in addedLabels) labelsGroup.Children.Add(AddedNode(DiscogsListKind.Label, saved));
        yield return labelsGroup;
    }

    private static SourceNode AddedNode(DiscogsListKind kind, SavedSource saved) =>
        new(saved.Name, kind == DiscogsListKind.Label ? "🏢" : "📄", new DiscogsListDescriptor(kind, saved.Id, saved.Name, saved.Count))
        {
            IsRemovable = true,
        };

    /// <summary>Lo añadido a mano de ese tipo: sellos (labels.json) o listas (lists.json).</summary>
    private List<SavedSource> SavedSources(DiscogsListKind kind) =>
        kind == DiscogsListKind.Label ? _services.Labels : _services.Lists;

    private void SaveSources(DiscogsListKind kind)
    {
        if (kind == DiscogsListKind.Label) _services.SaveLabels();
        else _services.SaveLists();
    }

    private bool CanEditSources(SourceNode? node) => !IsBusy && HasToken && node is not null;

    /// <summary>Pide la URL de un sello o una lista, lo añade a su grupo (ordenado por nombre) y lo abre.</summary>
    [RelayCommand(CanExecute = nameof(CanEditSources))]
    private void AddSource(SourceNode? group)
    {
        if (group?.AddKind is not { } kind) return;
        var isLabel = kind == DiscogsListKind.Label;
        var title = isLabel ? "Añadir sello" : "Añadir lista";
        var hint = isLabel
            ? "Pega la URL del sello en Discogs, p. ej. https://www.discogs.com/es/label/2971-Time-Unlimited. Se cargarán todos sus discos para que puedas añadirlos."
            : "Pega la URL de la lista en Discogs, p. ej. https://www.discogs.com/es/lists/Favourite-Hard-Trance-Labels-Artists/23026. Se cargarán sus discos y, si tiene sellos o artistas, también todos los discos de cada uno.";

        AskSourceUrl?.Invoke(title, hint, async (text, ct) =>
        {
            var ok = isLabel ? DiscogsUrl.TryParseLabelId(text, out var id) : DiscogsUrl.TryParseListId(text, out id);
            if (!ok)
                return isLabel
                    ? "Eso no parece la URL de un sello de Discogs (debe contener /label/ y su número)."
                    : "Eso no parece la URL de una lista de Discogs (debe contener /lists/ y su número).";

            var existing = group.Children.FirstOrDefault(n => n.List!.Kind == kind && n.List.Id == id);
            if (existing is null)
            {
                var token = _services.DiscogsToken;
                if (token is null) return "Falta el token de Discogs.";

                DiscogsListDescriptor descriptor;
                try
                {
                    var client = new DiscogsClient(_http, token);
                    descriptor = isLabel ? await client.GetLabelAsync(id, ct) : await client.GetListAsync(id, ct);
                }
                catch (DiscogsException ex) when (ex.StatusCode == 404)
                {
                    return isLabel ? "No existe ningún sello con ese número en Discogs." : "No existe esa lista en Discogs, o es privada.";
                }
                catch (DiscogsException ex)
                {
                    return ex.Message;
                }

                var saved = new SavedSource { Id = descriptor.Id, Name = descriptor.Name, Count = descriptor.Count };
                SavedSources(kind).Add(saved);
                SaveSources(kind);

                existing = AddedNode(kind, saved);
                if (!isLabel) _askYearsForKey = descriptor.Key; // al cargarla, se ofrece buscar los años que falten
                var at = 0;
                while (at < group.Children.Count
                       && (!group.Children[at].IsRemovable
                           || string.Compare(group.Children[at].Name, existing.Name, StringComparison.CurrentCultureIgnoreCase) <= 0))
                    at++;
                group.Children.Insert(at, existing);
            }

            group.IsExpanded = true;
            existing.IsSelected = true;
            SelectedSource = existing;
            return null;
        });
    }

    /// <summary>
    /// Quita del árbol un sello o una lista añadidos a mano (tras confirmarlo) y borra lo guardado de ellos:
    /// su entrada en labels.json o lists.json, sus discografías y el detalle de sus discos. Lo que comparte
    /// con otra fuente del árbol, o con una pista de Seleccionados, se conserva.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEditSources))]
    private async Task RemoveSourceAsync(SourceNode? node)
    {
        if (node is not { IsRemovable: true, List: { } list }) return;
        var what = list.Kind == DiscogsListKind.Label ? "el sello" : "la lista";
        if (AskAction?.Invoke("Quitar", $"¿Quitar {what} «{node.Name}» de la lista de fuentes?\n\nPodrás volver a añadirlo con su URL.",
                MessageKind.Warning, "Quitar") != true)
            return;

        StopFindingYears(node);
        SavedSources(list.Kind).RemoveAll(s => s.Id == list.Id);
        SaveSources(list.Kind);

        // Antes de tocar el árbol: al quitar el nodo, el árbol selecciona otro y ya no se sabría cuál se veía.
        var wasShown = _shownListKey == list.Key || ReferenceEquals(SelectedSource, node);

        var parent = Sources.SelectMany(n => n.Flatten()).FirstOrDefault(n => n.Children.Contains(node));
        parent?.Children.Remove(node);

        if (wasShown)
        {
            // Los discos que se veían eran de lo quitado: la lista se vacía (y su carga, si seguía, se para).
            _loadCts?.Cancel();
            _shownListKey = null;
            if (ReferenceEquals(SelectedSource, node)) SelectedSource = null;
            Releases.Clear();
            FoundYears = new Dictionary<long, int>();
            FocusedRelease = null;
            UpdateStatus();
        }

        var leaves = Sources.SelectMany(n => n.Flatten()).Where(n => n.IsLeaf).Select(n => n.List!).ToList();
        var otherLabels = leaves.Where(l => l.Kind == DiscogsListKind.Label).Select(l => l.Id).ToList();
        var otherLists = leaves.Where(l => l.Kind == DiscogsListKind.UserList).Select(l => l.Id).ToList();
        var selected = Selected.Select(s => s.Release.ReleaseId).ToHashSet();
        try
        {
            // Pueden ser miles de archivos: fuera del hilo de la interfaz.
            await Task.Run(() =>
            {
                var orphans = _services.SourceCache.Forget(list.Kind, list.Id, otherLabels, otherLists);
                _services.Releases.Remove(orphans.Where(id => !selected.Contains(id)));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Lo que no se haya podido borrar se queda: no molesta y se sobrescribe si se vuelve a añadir.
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
        _shownListKey = list.Key;
        Releases.Clear();
        FoundYears = new Dictionary<long, int>(); // los de la nueva fuente ya vienen en sus discos
        FocusedRelease = null;
        UpdateStatus();

        var token = _services.DiscogsToken;
        if (token is null) return;

        var cts = _loadCts = new CancellationTokenSource();
        var refresh = _refreshDiscographies;
        _refreshDiscographies = false;
        // Su propio aviso, en la columna «Discos»: no el de abajo, que es de la descarga y no se debe tapar ni
        // quitar mientras sigue (ni dejar «Descargar MP3» activo a mitad).
        IsLoadingReleases = true; ReleasesLoadingText = $"Cargando {list.Name}…"; ReleasesLoadingPercent = null;
        try
        {
            var client = NewClient(token, refresh);
            var progress = new Progress<PageProgress>(p =>
            {
                if (cts.IsCancellationRequested) return;
                // En una lista se cuentan elementos; si es un sello o artista de la lista, se dice cuál y su página.
                ReleasesLoadingText = list.Kind == DiscogsListKind.UserList
                    ? $"Cargando {list.Name}… elemento {p.Page} de {p.Pages}" + (p.Detail is null ? string.Empty : $"\n{p.Detail}")
                    : $"Cargando {list.Name}… página {p.Page} de {p.Pages}";
                ReleasesLoadingPercent = p.Pages > 1 ? 100.0 * p.Page / p.Pages : null;
            });
            var releases = await client.GetListReleasesAsync(list, progress, cts.Token);
            if (cts.IsCancellationRequested) return;

            foreach (var r in releases) Releases.Add(r);
            UpdateStatus();
            UpdateAddedCount(list, releases.Count);
            if (Sources.SelectMany(n => n.Flatten()).FirstOrDefault(n => n.List?.Key == list.Key) is { } loaded && IsList(loaded))
                OnListLoaded(loaded);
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
                IsLoadingReleases = false; ReleasesLoadingText = null; ReleasesLoadingPercent = null;
            }
        }
    }

    /// <summary>
    /// Pone al día el número de discos de una lista o sello al cargarlo (una lista con sellos o artistas
    /// tiene muchos más discos que elementos). Los añadidos a mano lo guardan para la próxima vez.
    /// </summary>
    private void UpdateAddedCount(DiscogsListDescriptor list, int count)
    {
        if (list.Kind is not (DiscogsListKind.UserList or DiscogsListKind.Label)) return;
        var node = Sources.SelectMany(n => n.Flatten()).FirstOrDefault(n => n.List?.Key == list.Key);
        if (node is null) return;
        node.Count = count;
        if (!node.IsRemovable) return;
        var saved = SavedSources(list.Kind).FirstOrDefault(s => s.Id == list.Id);
        if (saved is not null && saved.Count != count)
        {
            saved.Count = count;
            SaveSources(list.Kind);
        }
    }

    /// <summary>Cliente que guarda y reutiliza los discos de cada sello y artista (salvo al recargar).</summary>
    private DiscogsClient NewClient(string token, bool refreshDiscographies = false) =>
        new(_http, token) { Sources = _services.SourceCache, RefreshSources = refreshDiscographies };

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
    private Task AddReleasesAsync(IList? items) => AddFromReleasesAsync(items, all => all, "Añadir discos completos");

    /// <summary>
    /// Como «Añadir discos completos», pero sólo el primer corte de la cara A de cada disco marcado
    /// (A1; si el disco no tiene cara A, su primera pista).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task AddSideAAsync(IList? items) => AddFromReleasesAsync(items, all =>
    {
        var list = all.ToList();
        var first = SideA.FirstTrackIndex(list.Select(t => t.Track).ToList());
        return first < 0 ? [] : [list[first]];
    }, "Añadir sólo A1");

    /// <summary>
    /// Lee el tracklist de los discos marcados y añade las pistas que elige <paramref name="pick"/> (de todas
    /// las del disco). Un disco que falla no interrumpe a los demás: al final se reintentan una vez y, si
    /// alguno sigue fallando, se avisa de todos a la vez, con un botón para volver a intentarlo.
    /// </summary>
    private async Task AddFromReleasesAsync(IList? items, Func<IEnumerable<TrackSelection>, IEnumerable<TrackSelection>> pick,
        string buttonName)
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
                failed = await ReadReleasesAsync(pending, "Leyendo pistas", pick);
                if (failed.Count > 0)
                {
                    BusyText = $"Reintentando {Plural(failed.Count, "disco que ha fallado", "discos que han fallado")}…";
                    BusyPercent = null;
                    await Task.Delay(RetryPause);
                    failed = await ReadReleasesAsync(failed.Select(f => f.Release).ToList(), "Reintentando", pick);
                }
            }
            finally
            {
                IsBusy = false; BusyText = null; BusyPercent = null;
                ApplyKnownYearsToShownList(); // los discos leídos ya saben su año
            }

            if (failed.Count == 0) return;
            var message = $"No se han podido leer las pistas de {Plural(failed.Count, "disco", "discos")}, ni al reintentarlo:\n\n" +
                          FormatFailures(failed.Select(f => (f.Release.DisplayName, f.Error)).ToList()) +
                          $"\n\nPuedes reintentarlo ahora o, más tarde, volver a marcarlos y pulsar «{buttonName}».";
            if (AskAction?.Invoke("Discogs", message, MessageKind.Warning, "Reintentar") != true) return;
            pending = failed.Select(f => f.Release).ToList();
        }
    }

    /// <summary>Lee el tracklist de cada disco y añade las pistas elegidas; devuelve los que han fallado, sin avisar.</summary>
    private async Task<List<(ReleaseSummary Release, string Error)>> ReadReleasesAsync(IReadOnlyList<ReleaseSummary> releases, string verb,
        Func<IEnumerable<TrackSelection>, IEnumerable<TrackSelection>> pick)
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
                AddUnique(pick(ToSelections(r, details)));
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
            StopFindingYears();
            // El detalle de los discos (caché en disco) no depende de la cuenta: se conserva.
            if (nowHasToken)
                await LoadSourcesAsync();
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

            // 3. Carpeta de salida: la de la última descarga si se quiere completar (se cortó a medias), o una nueva numerada.
            var tracks = Selected.ToList();
            if (await ChooseOutputFolderAsync(tracks) is not var (folder, retryFailed)) return;
            LastOutputFolder = folder;
            _services.Settings.LastOutputFolder = folder;
            _services.Save();

            // Con la sesión de YouTube guardada siempre que haya una que valga. Si no la hay y
            // YouTube bloquea, se ofrece importarla y el resto de la descarga va con ella.
            var cookies = SavedCookies();
            var rip = CreateRipService(token, ytDlp, ffmpeg, cookies: cookies);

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
            _markedItems = new();
            _markedFolder = folder;
            var startedAt = DateTime.Now;
            var clock = Stopwatch.StartNew();
            var result = await rip.RipAsync(tracks, folder, progress, cts.Token, retryFailed);
            var skippedFailed = result.SkippedFailed;
            var alreadyThere = result.AlreadyThere;
            var sameFile = result.SameFile;
            var downloaded = result.Downloaded;
            var recovered = result.RecoveredOnRetry;
            var withoutCover = result.ReleasesWithoutCover.ToList();
            var fallbacks = result.Fallbacks.ToList();
            string? logPath = null;
            while (true)
            {
                clock.Stop();
                DownloadMarks = BuildDownloadMarks(fallbacks, result.Failures);
                _markedItems = fallbacks.Select(f => f.Item).Concat(result.Failures.Select(f => f.Item))
                    .ToDictionary(i => i.Selection.Key);
                // Informe en el escritorio si algo no ha ido del todo bien; una vez creado, se mantiene al día.
                string? logNote = null;
                if (result.Failures.Count > 0 || fallbacks.Count > 0 || logPath is not null)
                    logNote = WriteRipLog(new RipLogData(startedAt, clock.Elapsed, folder, downloaded, result.Failures, fallbacks), ref logPath);

                var summary = BuildDownloadSummary(folder, downloaded, alreadyThere, sameFile, recovered, result.Failures, fallbacks.Count, withoutCover, logNote, result.Blocked, withSession: cookies is not null, skippedFailed: skippedFailed);
                if (result.Failures.Count == 0)
                {
                    ShowMessage?.Invoke("Descarga terminada", summary, MessageKind.Success);
                    break;
                }
                var title = result.Blocked ? "Descarga parada: YouTube está bloqueando" : "Descarga terminada";
                // Con la sesión guardada caducada (el navegador renovó las cookies), se ofrece importar otra.
                var rotated = cookies is not null &&
                              result.Failures.Any(f => f.Error.StartsWith(YouTubeCookies.RotatedMessage, StringComparison.Ordinal));
                if ((result.Blocked && cookies is null) || rotated)
                {
                    var choice = rotated
                        ? AskChoice?.Invoke(title, $"{YouTubeCookies.RotatedMessage}\n\n{summary}", MessageKind.Warning, "Importar otra vez", "Reintentar")
                        : AskChoice?.Invoke(title, summary, MessageKind.Warning, "Seguir con mi sesión", "Reintentar sin sesión");
                    if (choice is null) break;
                    if (choice == true)
                    {
                        var imported = rotated ? PickAndImportCookies() : ImportCookies();
                        if (imported is null) continue; // sin sesión nueva, de vuelta al aviso
                        cookies = imported;
                        rip = CreateRipService(token, ytDlp, ffmpeg, cookies: cookies);
                    }
                }
                else if (AskAction?.Invoke(title, summary, MessageKind.Warning, "Reintentar") != true) break;

                clock.Start();
                result = await rip.RetryAsync(result.Failures, folder, progress, cts.Token);
                skippedFailed = 0;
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
            ApplyKnownYearsToShownList(); // lo leído de Discogs para las etiquetas ID3 trae el año
        }
    }

    /// <summary>
    /// Si la carpeta de la última descarga ya tiene parte de las pistas seleccionadas (se cortó: un reinicio
    /// de Windows, la app cerrada…), pregunta si continuarla bajando sólo las que faltan o empezar en una
    /// carpeta nueva. Devuelve la carpeta elegida, o null si se cierra el aviso sin elegir.
    /// </summary>
    /// <returns>
    /// La carpeta y si reintentar ahí las pistas que ya fallaron por algo que no cambia (<see cref="FailedTracksLog"/>),
    /// que si no se saltan; null si se cierra el aviso sin elegir.
    /// </returns>
    private async Task<(string Folder, bool RetryFailed)?> ChooseOutputFolderAsync(IReadOnlyList<TrackSelection> tracks)
    {
        var last = LastOutputFolder;
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last))
        {
            BusyText = "Comprobando la última descarga…";
            var (already, failed) = await Task.Run(() => RipService.CountDone(tracks, last));
            BusyText = null;
            const string Lasting = "por algo que no cambia reintentando (no están en YouTube, el vídeo es demasiado largo o no está disponible)";
            if (already == tracks.Count)
            {
                var again = $"Las {tracks.Count} pistas seleccionadas ya están en la carpeta de la última descarga:\n{last}\n\n" +
                            "¿Bajarlas otra vez en una carpeta nueva?";
                if (AskAction?.Invoke("Descargar", again, MessageKind.Info, "Carpeta nueva") != true) return null;
            }
            else if (failed > 0 && already + failed == tracks.Count)
            {
                var message = $"La carpeta de la última descarga ya tiene {already} de las {tracks.Count} pistas seleccionadas:\n{last}\n\n" +
                              $"{(failed == 1 ? "La que falta ya falló" : $"Las {failed} que faltan ya fallaron")} ahí {Lasting}.\n\n" +
                              "«Reintentar» las vuelve a probar ahí.\n«Carpeta nueva» las baja todas otra vez.";
                var choice = AskChoice?.Invoke("Continuar la descarga", message, MessageKind.Info, "Reintentar", "Carpeta nueva");
                if (choice is null) return null;
                if (choice == true) return (last, true);
            }
            else if (already > 0 || failed > 0)
            {
                var message = $"La carpeta de la última descarga ya tiene {already} de las {tracks.Count} pistas seleccionadas:\n{last}\n\n" +
                              $"«Continuar» baja ahí sólo las {tracks.Count - already - failed} que faltan.";
                if (failed > 0)
                    message += $" Se salta{(failed == 1 ? " 1 que ya falló" : $"n {failed} que ya fallaron")} ahí {Lasting}: " +
                               "saldrán en rojo, y «Reintentar», al final, las prueba también.";
                message += "\n«Carpeta nueva» las baja todas otra vez.";
                var choice = AskChoice?.Invoke("Continuar la descarga", message, MessageKind.Info, "Continuar", "Carpeta nueva");
                if (choice is null) return null;
                if (choice == true) return (last, false);
            }
        }
        return (OutputFolders.CreateNext(_services.OutputRoot), false);
    }

    /// <summary>La sesión de YouTube guardada (cifrada) en claro, si la hay y vale; descargas y escuchas la usan siempre.</summary>
    private string? SavedCookies() => _services.YouTubeSession.Load();

    /// <summary>
    /// Sin sesión de YouTube guardada (o ya no vale), y YouTube bloqueando: explica cómo exportar el cookies.txt
    /// y deja elegirlo; lo importa (cifrado, borrando el original) y devuelve su contenido. null si no se
    /// importa ninguno que valga.
    /// </summary>
    private string? ImportCookies()
    {
        var store = _services.YouTubeSession;
        if (store.Load() is { } saved) return saved;

        var intro = (store.Exists ? "La sesión de YouTube que tenías guardada ya no se puede usar.\n\n" : "") +
                    "Con tu cuenta de YouTube iniciada, el «confirma que no eres un bot» casi siempre desaparece. " +
                    "Brave, Chrome y Edge no dejan a yt-dlp leer su sesión directamente, así que hay que exportarla a un archivo:\n\n" +
                    YouTubeCookies.HowToExport;
        if (AskAction?.Invoke("Seguir con tu sesión de YouTube", intro, MessageKind.Info, "Importar archivo…") != true) return null;
        return PickAndImportCookies();
    }

    /// <summary>Elige un cookies.txt y lo importa (cifrado, borrando el original); su contenido, o null si no se importa ninguno.</summary>
    private string? PickAndImportCookies()
    {
        var store = _services.YouTubeSession;
        while (true)
        {
            var path = PickCookiesFile?.Invoke();
            if (path is null) return null;
            var (error, notDeleted) = store.Import(path);
            if (error is null)
            {
                if (notDeleted is not null) ShowMessage?.Invoke("Sesión de YouTube", $"Sesión guardada y cifrada, pero: {notDeleted}", MessageKind.Warning);
                return store.Load();
            }
            if (AskAction?.Invoke("Archivo de cookies", error, MessageKind.Warning, "Elegir otro…") != true) return null;
        }
    }

    /// <param name="cookiesFromBrowser">Sesión de navegador para yt-dlp (<see cref="BrowserSession.Argument"/>); null = sin sesión.</param>
    /// <param name="cookies">Sesión de YouTube en claro (<see cref="YtDlpOptions.Cookies"/>); null = sin ella.</param>
    private RipService CreateRipService(string token, string ytDlp, string ffmpeg, string? cookiesFromBrowser = null, string? cookies = null) =>
        new(new DiscogsClient(_http, token),
            new YtDlpDownloader(new YtDlpOptions(ytDlp, ffmpeg, _services.Settings.AudioQuality, _services.Paths.TempDirectory)
            {
                CookiesFromBrowser = cookiesFromBrowser,
                Cookies = cookies,
                DenoPath = _services.Locator.FindDeno(),
            }),
            new CoverArtEmbedder(ffmpeg, _services.Paths.TempDirectory),
            _services.Releases);

    /// <summary>
    /// La pista salió en amarillo o rojo en la última descarga (o ya está en verde, para cambiar la URL):
    /// se puede bajar de una URL manual.
    /// </summary>
    public bool CanDownloadFromManualUrl(TrackSelection track) =>
        DownloadMarks.ContainsKey(track.Key) && _markedItems.ContainsKey(track.Key);

    /// <summary>
    /// Doble clic en una pista marcada de Seleccionados: abre el popup de la URL manual, que baja la pista
    /// con <see cref="DownloadFromUrlsAsync"/> sin cerrarse (si falla, el error sale en él).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private void DownloadFromManualUrl(TrackSelection? track)
    {
        if (track is null || !CanDownloadFromManualUrl(track) || _markedFolder is null) return;
        var name = $"{track.Release.Artist} — {track.Track.Title}";
        AskManualUrl?.Invoke(name, (urls, progress, confirmSession, ct) =>
            DownloadFromUrlsAsync(track, name, urls.ToList(), progress, confirmSession, ct));
    }

    /// <summary>
    /// Baja la pista de la primera de <paramref name="urls"/> (YouTube, SoundCloud, Bandcamp…) que funcione,
    /// probándolas por orden, a la misma carpeta y con el mismo nombre; si ya había un MP3 bajado de otra
    /// fuente, lo sustituye. Todas se prueban primero sin sesión. Si ninguna sale y alguna pide iniciarla
    /// (edad, "no eres un bot"…), y sólo tras confirmarlo una vez, ésas se reintentan con la sesión de cada
    /// navegador instalado. Si sale bien, la pista queda en verde.
    /// </summary>
    /// <returns>null si ha salido bien; si no, los errores para mostrarlos en el popup.</returns>
    private async Task<string?> DownloadFromUrlsAsync(TrackSelection track, string name, List<string> urls,
        IProgress<ManualUrlProgress> progress, Func<string, bool> confirmSession, CancellationToken ct)
    {
        var token = _services.DiscogsToken;
        if (token is null) return "Configura primero tu token de Discogs en ⚙.";
        var ffmpeg = _services.Locator.FindFfmpeg(_services.Settings.FfmpegPath);
        if (ffmpeg is null)
            return "yt-dlp necesita ffmpeg para convertir el audio y no está instalado: en ⚙ → Herramientas, «Instalar lo que falta» lo descarga.";
        var item = _markedItems[track.Key];

        IsBusy = true;
        try
        {
            var ytDlp = await EnsureYtDlpAsync(p => progress.Report(new ManualUrlProgress("Descargando yt-dlp…", p)), ct);

            async Task<string?> TryAsync(string url, BrowserSession? session)
            {
                var text = urls.Count == 1 ? "Descargando" : $"Probando la URL {urls.IndexOf(url) + 1} de {urls.Count}";
                text += session is null ? "…" : $" con tu sesión de {session.Name}…";
                progress.Report(new ManualUrlProgress(text, null));
                var ripProgress = new Progress<RipProgress>(p => progress.Report(new ManualUrlProgress(text, p.OverallPercent)));
                var result = await CreateRipService(token, ytDlp, ffmpeg, session?.Argument)
                    .RipFromSourceAsync(item, url, _markedFolder!, ripProgress, ct);
                if (result.Failures is [var failure, ..]) return failure.Error;
                MarkManual(track, url, session, withoutCover: result.ReleasesWithoutCover.Count > 0);
                return null;
            }
            string Describe(string url, string error) => urls.Count == 1 ? error : $"• {url}\n   → {error}";

            var errors = new List<string>();
            var needSignIn = new List<string>();
            foreach (var url in urls)
            {
                var error = await TryAsync(url, null);
                if (error is null) return null;
                errors.Add(Describe(url, error));
                if (YtDlpDownloader.NeedsSignIn(error)) needSignIn.Add(url);
            }
            var report = string.Join("\n\n", errors);
            if (needSignIn.Count == 0) return report;

            var sessions = BrowserSessions.FindInstalled();
            if (sessions.Count == 0)
                return $"{report}\n\nHace falta iniciar sesión, pero no he encontrado ningún navegador del que tomar la tuya.";
            var which = urls.Count == 1 ? "Esta URL pide iniciar sesión para bajarla."
                : needSignIn.Count == 1 ? $"Esta URL pide iniciar sesión para bajarla:\n{needSignIn[0]}"
                : $"Estas URLs piden iniciar sesión para bajarla:\n{string.Join("\n", needSignIn)}";
            var confirmed = confirmSession(
                $"{name}\n\n{which}\n\n" +
                $"¿Uso tu cuenta? Probaré con la sesión que tengas abierta en: {string.Join(", ", sessions.Select(s => s.Name))}. " +
                "Sólo para esta pista.\n\nPara no usarla, cierra este aviso.");
            if (!confirmed) return $"{report}\n\nNo se ha usado tu cuenta.";

            var sessionErrors = new List<string>();
            foreach (var url in needSignIn)
                foreach (var session in sessions)
                {
                    var sessionError = await TryAsync(url, session);
                    if (sessionError is null) return null;
                    sessionErrors.Add(urls.Count == 1 ? $"• {session.Name}: {sessionError}" : $"• {url} con {session.Name}\n   → {sessionError}");
                }
            return $"{report}\n\nY con tu sesión, tampoco:\n\n{string.Join("\n\n", sessionErrors)}";
        }
        catch (OperationCanceledException)
        {
            return "Descarga cancelada.";
        }
        catch (Exception ex) when (ex is DiscogsException or YtDlpException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Deja la pista en verde; la escucha usa la misma URL (y la misma sesión, si hizo falta).</summary>
    private void MarkManual(TrackSelection track, string url, BrowserSession? session, bool withoutCover)
    {
        var detail = $"URL:\n{url}";
        if (session is not null) detail += $"\n\nCon tu sesión de {session.Name}.";
        if (withoutCover) detail += "\n\nSin portada (Discogs no la tiene o no se pudo incrustar).";
        detail += "\n\nDoble clic en Seleccionados para bajarla de otra URL.";
        DownloadMarks = new Dictionary<string, TrackMark>(DownloadMarks)
        {
            [track.Key] = new TrackMark(TrackMarkKind.Manual, detail, url, session?.Argument),
        };
    }

    /// <summary>
    /// "Descargando 12/956 · 3 fallidas · quedan ~48 min · Dogs · Sheep · Pigs"; en pausa,
    /// "YouTube está bloqueando · 12/956 · 8 fallidas · se reanuda en 1:45".
    /// </summary>
    private static string DownloadStatus(string verb, RipProgress p, RipEta eta)
    {
        var failed = p.FailedTracks > 0 ? $" · {Plural(p.FailedTracks, "fallida", "fallidas")}" : "";
        if (p.PausedUntil is { } until)
        {
            var left = until - DateTimeOffset.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            return $"YouTube está bloqueando · {p.CompletedTracks}/{p.TotalTracks}{failed} · en pausa, se reanuda en {(int)left.TotalMinutes}:{left.Seconds:00}";
        }
        var text = $"{verb} {p.CompletedTracks}/{p.TotalTracks}{failed}";
        if (eta.Remaining(p.OverallPercent / 100) is { } remaining) text += " · " + RipEta.Format(remaining);
        if (p.ActiveTracks.Count > 0) text += " · " + string.Join(" · ", p.ActiveTracks);
        return text;
    }

    private static Dictionary<string, TrackMark> BuildDownloadMarks(IEnumerable<RipFallback> fallbacks, IEnumerable<RipFailure> failures)
    {
        var marks = new Dictionary<string, TrackMark>();
        foreach (var f in fallbacks)
            marks[f.Item.Selection.Key] = new TrackMark(TrackMarkKind.Fallback,
                $"Se ha bajado de:\n{RipLog.DescribeSource(f.Source)}\n\nAntes falló:\n" +
                DescribeAttempts(f.Failed) + ManualUrlHint, f.Source);
        foreach (var f in failures)
            marks[f.Item.Selection.Key] = new TrackMark(TrackMarkKind.Failed,
                "Fuentes probadas:\n" + DescribeAttempts(f.Attempts) + ManualUrlHint);
        return marks;
    }

    private const string ManualUrlHint = "\n\nDoble clic en Seleccionados para bajarla de una URL (YouTube, SoundCloud, Bandcamp…).";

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

    /// <param name="blocked">Se ha parado porque YouTube seguía bloqueando (<see cref="RipResult.Blocked"/>).</param>
    /// <param name="withSession">La pasada ya iba con la sesión de YouTube del usuario (cookies.txt).</param>
    /// <param name="skippedFailed">De <paramref name="failures"/>, las que no se han intentado porque ya fallaron antes en esa carpeta.</param>
    private static string BuildDownloadSummary(string folder, int downloaded, int alreadyThere, int sameFile, int recovered,
        IReadOnlyList<RipFailure> failures, int fallbacks, IReadOnlyList<string> withoutCover, string? logNote, bool blocked = false,
        bool withSession = false, int skippedFailed = 0)
    {
        var summary = "";
        // Las que no se llegaron a intentar no se listan una a una: sólo se cuentan.
        var notTried = failures.Count(f => f.Error == RipService.NotTriedMessage);
        failures = failures.Where(f => f.Error != RipService.NotTriedMessage).ToList();
        if (blocked)
            summary += $"YouTube ha rechazado {ThrottleGuard.Threshold} pistas seguidas («confirma que no eres un bot»), " +
                       $"ha seguido igual tras esperar {ThrottleGuard.DefaultPause.TotalMinutes:0} min, y se ha parado para no empeorarlo." +
                       (notTried > 0 ? $" {Plural(notTried, "pista se ha quedado sin intentar", "pistas se han quedado sin intentar")}." : "") +
                       (withSession
                           ? "\n\nHa pasado incluso con tu sesión de YouTube. Puede que las cookies hayan caducado: expórtalas otra vez " +
                             "e impórtalas en ⚙ → Sesión de YouTube. Si no, espera (mejor una hora o más) y pulsa «Reintentar», o más tarde " +
                             "vuelve a «Descargar» y elige «Continuar», que baja sólo las que faltan.\n\n"
                           : "\n\n«Seguir con mi sesión» lo reintenta ya con tu cuenta de YouTube (un archivo cookies.txt exportado " +
                             "de tu navegador), que casi siempre se salta el bloqueo. Se guarda cifrada y desde entonces " +
                             "escuchas y descargas van siempre con ella.\n\nSin sesión, el bloqueo suele durar un rato: " +
                             "espera (mejor una hora o más) y pulsa «Reintentar sin sesión», o más tarde vuelve a «Descargar» y elige " +
                             "«Continuar», que baja sólo las que faltan.\n\n");
        summary += $"{Plural(downloaded, "pista descargada", "pistas descargadas")} en\n{folder}";
        if (alreadyThere > 0)
            summary += $"\n\n{Plural(alreadyThere, "ya estaba de antes y no se ha vuelto a bajar", "ya estaban de antes y no se han vuelto a bajar")}.";
        if (skippedFailed > 0)
            summary += $"\n\n{Plural(skippedFailed, "no se ha intentado porque ya falló", "no se han intentado porque ya fallaron")} " +
                       "en esta carpeta por algo que no cambia reintentando (no están en YouTube, el vídeo es demasiado largo o no está " +
                       "disponible). Salen en rojo con su motivo; «Reintentar» las prueba también, o con doble clic se baja una de su URL.";
        if (sameFile > 0)
            summary += $"\n\n{Plural(sameFile, "es la misma pista en otra edición del disco", "son la misma pista en otra edición del disco")}: " +
                       "se ha bajado una sola vez.";
        if (recovered > 0)
            summary += $"\n\n{Plural(recovered, "falló a la primera y salió bien", "fallaron a la primera y salieron bien")} al reintentarlo.";
        if (fallbacks > 0)
            summary += $"\n\n{Plural(fallbacks, "se ha bajado de otra fuente", "se han bajado de otra fuente")} porque la suya " +
                       "no funcionaba (p. ej. el vídeo de Discogs ya no existe). Escúchalas por si son otra versión: " +
                       "salen en amarillo en la lista.";
        if (logNote is not null)
            summary += $"\n\n{logNote}";
        if (failures.Count > 0)
            summary += $"\n\n{Plural(failures.Count, "pista ha fallado", "pistas han fallado")}{(blocked || skippedFailed > 0 ? "" : " tras reintentarlo")}:\n" +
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
        // Si se está actualizando, se espera a la versión nueva (y no se usa el exe mientras se sustituye).
        if (_ytDlpUpdate is { IsCompleted: false } update)
        {
            try { await update.WaitAsync(ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* falló: se sigue con la que había */ }
        }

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
                "yt-dlp necesita ffmpeg para convertir el audio y no está instalado.\n\n" +
                "En ⚙ Configuración → Herramientas, «Instalar lo que falta» lo descarga (o indica ahí su ruta).", MessageKind.Warning);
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
        var withSession = false;

        try
        {
            var ytDlp = await EnsureYtDlpAsync(null, cts.Token);
            var ffmpeg = FindFfmpegOrWarn();
            if (ffmpeg is null)
            {
                if (StillCurrent()) Player.Stop();
                return;
            }

            // Una pista bajada de una URL manual con la sesión de un navegador se escucha con esa misma sesión;
            // si no, con la sesión de YouTube guardada, si la hay.
            DownloadMarks.TryGetValue(track.Key, out var mark);
            var cookies = SavedCookies();
            withSession = mark?.CookiesFromBrowser is not null || cookies is not null;
            var previews = new TrackPreviewService(
                new YtDlpDownloader(new YtDlpOptions(ytDlp, ffmpeg, TempDirectory: _services.Paths.TempDirectory)
                {
                    CookiesFromBrowser = mark?.CookiesFromBrowser,
                    Cookies = cookies,
                    DenoPath = _services.Locator.FindDeno(),
                }),
                Path.Combine(_services.Paths.TempDirectory, "previews"));

            string path;
            if (mark?.Source is { } downloadedFrom)
            {
                // Bajada de otra fuente o de una URL manual: suena justo esa, la que hay en el MP3.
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
            var blocked = RipService.IsPassingError(ex.Message);
            if (ex is YtDlpException && (blocked || YtDlpDownloader.NeedsSignIn(ex.Message)))
            {
                // YouTube frenando (429, "no eres un bot"), que pasa solo, sobre todo si hay una descarga en
                // marcha; o un vídeo que pide iniciar sesión (edad…). Con la sesión del usuario suele salir.
                var why = !blocked
                    ? "Este vídeo pide iniciar sesión en YouTube (p. ej. por la edad)."
                    : IsBusy
                        ? "YouTube está frenando las peticiones: la descarga en marcha ya le hace varias a la vez. Para escuchar, prueba en un rato o cuando termine. En la barra de la descarga verás si a ella también le afecta (pistas fallidas o pausa)."
                        : "YouTube está frenando las peticiones. Suele pasarse solo: prueba otra vez en un rato.";
                var message = $"{track.Track.Title}\n\n{why}";
                if (withSession && ex.Message.StartsWith(YouTubeCookies.RotatedMessage, StringComparison.Ordinal))
                {
                    // Las cookies importadas ya no valen: se ofrece importar otras y volver a probar.
                    if (AskAction?.Invoke("No se pudo reproducir", $"{track.Track.Title}\n\n{YouTubeCookies.RotatedMessage}\n\n{YouTubeCookies.HowToExport}",
                            MessageKind.Warning, "Importar otra vez…") == true && PickAndImportCookies() is not null)
                        _ = TogglePreviewAsync(track);
                    return;
                }
                if (withSession)
                {
                    message += "\n\nHa pasado incluso con tu sesión de YouTube. Si sigue, puede que las cookies hayan caducado: " +
                               "expórtalas otra vez e impórtalas en ⚙ → Sesión de YouTube.";
                    if (AskAction?.Invoke("No se pudo reproducir", $"{message}\n\n({ex.Message})", MessageKind.Warning, "Reintentar") == true)
                        _ = TogglePreviewAsync(track);
                    return;
                }
                message += "\n\n«Escuchar con mi sesión» lo prueba ya con tu cuenta de YouTube (un archivo cookies.txt exportado de tu " +
                           "navegador). Se guarda cifrada y desde entonces escuchas y descargas van siempre con ella.";
                var choice = AskChoice?.Invoke("No se pudo reproducir", $"{message}\n\n({ex.Message})", MessageKind.Warning,
                    "Escuchar con mi sesión", "Reintentar sin sesión");
                if (choice == true && ImportCookies() is null) return;
                if (choice is not null) _ = TogglePreviewAsync(track);
                return;
            }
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
