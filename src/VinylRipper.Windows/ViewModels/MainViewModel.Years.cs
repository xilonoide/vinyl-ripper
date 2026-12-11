using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VinylRipper.Discogs;
using VinylRipper.Windows.Dialogs;

namespace VinylRipper.Windows.ViewModels;

/// <summary>
/// Años de los discos sueltos de las listas: la API de listas de Discogs no los da, así que hay que
/// consultar cada disco (≈ 1 s por disco). Se buscan en segundo plano cuando el usuario lo confirma (al
/// añadir una lista, o con el botón 📅 de la lista), y se guardan en la caché de la lista. Los discos cuyo
/// detalle ya se pidió alguna vez (al abrirlos, añadirlos o descargarlos) toman el año de ahí, gratis.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Búsqueda de años en curso (sólo una a la vez) y su lista.</summary>
    private CancellationTokenSource? _yearsCts;
    private SourceNode? _yearsNode;

    /// <summary>Lista recién añadida: al terminar de cargarla se ofrece buscar los años que le falten.</summary>
    private string? _askYearsForKey;

    /// <summary>Progreso de la búsqueda de años, abajo; null si no hay ninguna.</summary>
    [ObservableProperty] private string? _yearsText;

    /// <summary>
    /// Años encontrados de discos de la lista abierta que no lo traían. Los discos no se sustituyen por una
    /// copia con el año (se perdería lo marcado en la lista y se recargarían las pistas del disco abierto):
    /// la lista y el filtro miran aquí. Cada cambio es un diccionario nuevo, para que la lista se repinte.
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<long, int> _foundYears = new Dictionary<long, int>();

    /// <summary>El año de un disco: el suyo o, si no lo traía, el ya encontrado.</summary>
    private int? YearOf(ReleaseSummary r) =>
        r.Year ?? (FoundYears.TryGetValue(r.ReleaseId, out var y) ? y : null);

    /// <summary>Hay algún límite de año puesto (si no, los años nuevos no cambian qué discos se ven).</summary>
    private bool HasYearFilter => _yearFrom is not null || _yearTo is not null;

    /// <summary>Cuántos discos de las listas del árbol se quedan sin año (lo que muestra su botón 📅).</summary>
    private void RefreshMissingYears()
    {
        foreach (var node in Sources.SelectMany(n => n.Flatten()).Where(IsList))
            ApplyKnownYears(node);
    }

    private static bool IsList(SourceNode node) => node.List?.Kind == DiscogsListKind.UserList;

    /// <summary>
    /// Pone el año a los discos sin año de la lista cuyo detalle ya está en la caché de discos (pedido al
    /// abrirlos, añadirlos o descargarlos), sin consultar a Discogs; y cuenta los que siguen sin él.
    /// </summary>
    private void ApplyKnownYears(SourceNode node)
    {
        if (!IsList(node)) return;
        var listId = node.List!.Id;
        var missing = _services.SourceCache.ReleasesWithoutYear(listId);
        var known = new Dictionary<long, int?>();
        foreach (var r in missing)
            if (_services.Releases.TryGet(r.ReleaseId, out var details))
                known[r.ReleaseId] = details.Year is > 0 ? details.Year : null;

        if (known.Count > 0)
        {
            _services.SourceCache.SetYears(listId, known);
            ShowYears(node, known);
        }
        node.MissingYears = missing.Count - known.Count;
    }

    /// <summary>
    /// Si la lista está abierta, sus discos sin año pasan a mostrarlo. Con <paramref name="refilter"/>, además
    /// se recalcula qué discos deja ver el filtro de años y su orden por año (si están puestos): no a cada
    /// disco, que la lista se rehace entera.
    /// </summary>
    private void ShowYears(SourceNode node, IReadOnlyDictionary<long, int?> years, bool refilter = true)
    {
        if (!ReferenceEquals(SelectedSource, node)) return;
        var added = years.Where(p => p.Value is not null && !FoundYears.ContainsKey(p.Key)).ToList();
        if (added.Count > 0)
        {
            var merged = new Dictionary<long, int>(FoundYears);
            foreach (var (id, year) in added) merged[id] = year!.Value;
            FoundYears = merged;
        }
        if (refilter && (HasYearFilter || SortsByYear))
        {
            ReleasesView.Refresh();
            UpdateStatus();
        }
    }

    /// <summary>Después de una carga o descarga, los años que se hayan conocido entran en la lista abierta.</summary>
    private void ApplyKnownYearsToShownList()
    {
        if (SelectedSource is { } node && IsList(node)) ApplyKnownYears(node);
    }

    /// <summary>Al terminar de cargar una lista: se cuentan sus discos sin año y, si es nueva, se ofrece buscarlos.</summary>
    private void OnListLoaded(SourceNode node)
    {
        ApplyKnownYears(node);
        if (_askYearsForKey != node.List!.Key) return;
        _askYearsForKey = null;
        if (node.MissingYears > 0 && _yearsCts is null) ConfirmAndFindYears(node);
    }

    private bool CanFindYears(SourceNode? node) => HasToken && node is not null && IsList(node);

    /// <summary>
    /// Botón 📅 de una lista: pide confirmación (cuántos discos y cuánto tardará) y busca en segundo plano
    /// los años que faltan. Si ya los está buscando, ofrece pararlo.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFindYears))]
    private void FindYears(SourceNode? node)
    {
        if (node is null) return;
        if (node.IsFindingYears)
        {
            if (AskAction?.Invoke("Buscar años", $"Se están buscando los años de «{node.Name}». ¿Parar?\n\n" +
                    "Lo encontrado hasta ahora se queda guardado; con 📅 se sigue donde se dejó.", MessageKind.Info, "Parar") == true)
                _yearsCts?.Cancel();
            return;
        }
        if (_yearsNode is { } other)
        {
            ShowMessage?.Invoke("Buscar años", $"Ya se están buscando los años de «{other.Name}». " +
                "Espera a que termine o páralo con su 📅.", MessageKind.Info);
            return;
        }
        ApplyKnownYears(node);
        if (node.MissingYears == 0)
        {
            ShowMessage?.Invoke("Buscar años", $"Todos los discos de «{node.Name}» tienen ya su año (o Discogs no lo sabe).", MessageKind.Info);
            return;
        }
        ConfirmAndFindYears(node);
    }

    private void ConfirmAndFindYears(SourceNode node)
    {
        var count = node.MissingYears;
        var time = YearSearchEstimate.Describe(YearSearchEstimate.For(count));
        var message =
            $"«{node.Name}» tiene {Plural(count, "disco sin año", "discos sin año")}: la API de listas de Discogs no lo da " +
            "y hay que consultar cada disco.\n\n" +
            $"Tardará {time}. Discogs deja unas 60 consultas por minuto: 300 discos son unos 5 minutos.\n\n" +
            "Se hace en segundo plano: puedes seguir usando la aplicación. Lo encontrado se va guardando; si lo " +
            "paras o cierras la aplicación, con el botón 📅 de la lista se sigue donde se dejó.";
        if (AskAction?.Invoke("¿Buscar los años?", message, MessageKind.Info, "Buscar años") == true)
            _ = FindYearsAsync(node);
    }

    /// <summary>Lo encontrado se guarda cada tantos discos, para no perderlo si se cierra la aplicación.</summary>
    private const int YearsSaveEvery = 20;

    private async Task FindYearsAsync(SourceNode node)
    {
        var listId = node.List!.Id;
        var pending = _services.SourceCache.ReleasesWithoutYear(listId);
        if (pending.Count == 0) return;

        var cts = _yearsCts = new CancellationTokenSource();
        _yearsNode = node;
        node.IsFindingYears = true;
        var found = new Dictionary<long, int?>();
        var unsaved = new Dictionary<long, int?>();
        var failed = 0;
        string? error = null;
        var minInterval = TimeSpan.FromSeconds(YearSearchEstimate.SecondsPerRequest);

        void Save()
        {
            _services.SourceCache.SetYears(listId, unsaved);
            ShowYears(node, unsaved);
            unsaved.Clear();
            node.MissingYears = pending.Count - found.Count;
        }

        try
        {
            for (var i = 0; i < pending.Count; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var remaining = YearSearchEstimate.Describe(YearSearchEstimate.For(pending.Count - i));
                YearsText = $"Buscando años de «{node.Name}»: {i} de {pending.Count} · quedan {remaining}";

                var id = pending[i].ReleaseId;
                var fromCache = _services.Releases.TryGet(id, out var details);
                var started = DateTime.UtcNow;
                try
                {
                    if (!fromCache) details = await GetDetailsAsync(id, cts.Token);
                    found[id] = unsaved[id] = details!.Year is > 0 ? details.Year : null;
                    ShowYears(node, new Dictionary<long, int?> { [id] = found[id] }, refilter: false); // se ve en el acto
                }
                catch (DiscogsException ex) when (ex.StatusCode == 404)
                {
                    found[id] = unsaved[id] = null; // el disco ya no existe en Discogs: no se vuelve a buscar
                }
                catch (DiscogsException ex)
                {
                    // Discogs fallando o limitando: se deja sin buscar (se puede reintentar con 📅).
                    failed++;
                    error = ex.Message;
                    if (ex.StatusCode is 401 or 403) break;
                }

                if (unsaved.Count >= YearsSaveEvery) Save();
                // Al ritmo que deja Discogs, para no gastar su límite y dejar sitio al resto de la app.
                if (!fromCache && DateTime.UtcNow - started is var spent && spent < minInterval)
                    await Task.Delay(minInterval - spent, cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Save();
            node.IsFindingYears = false;
            _yearsNode = null;
            _yearsCts = null;
            YearsText = null;
            cts.Dispose();
        }

        if (failed > 0)
            ShowMessage?.Invoke("Buscar años",
                $"No se pudo consultar {Plural(failed, "disco", "discos")} de «{node.Name}»: {error}\n\n" +
                "Con el botón 📅 de la lista se vuelven a intentar.", MessageKind.Warning);
    }

    /// <summary>Al quitar una lista o cambiar de cuenta, su búsqueda de años se para.</summary>
    private void StopFindingYears(SourceNode? node = null)
    {
        if (node is null || ReferenceEquals(_yearsNode, node)) _yearsCts?.Cancel();
    }
}
