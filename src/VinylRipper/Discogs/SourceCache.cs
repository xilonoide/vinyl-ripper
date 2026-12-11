using System.Text.Json;

namespace VinylRipper.Discogs;

/// <summary>Qué discografía se guarda: la de un sello o la de un artista.</summary>
public enum DiscographyKind
{
    Label,
    Artist,
}

/// <summary>
/// Un elemento de una lista de Discogs ya resuelto: un disco (<see cref="Release"/>, los masters ya
/// convertidos en su edición principal) o un sello o artista cuyos discos están en su propia discografía.
/// La API de listas no da el año de los discos: <see cref="YearSearched"/> dice si ya se consultó
/// (aunque Discogs tampoco lo supiera), para no volver a preguntarlo.
/// </summary>
public sealed record ListPart(DiscographyKind? Kind, long Id, string Name, ReleaseSummary? Release = null, bool YearSearched = false)
{
    public bool NeedsYear => Release is { Year: null } && !YearSearched;
}

/// <summary>
/// Caché persistente de lo que cuesta cargar de los sellos y las listas, que son decenas de páginas de la
/// API (y Discogs sólo deja unas 60 peticiones por minuto). En <c>cache/sources</c>:
/// <list type="bullet">
/// <item><c>label-{id}.json</c> / <c>artist-{id}.json</c>: los discos de un sello o artista.</item>
/// <item><c>list-{id}.json</c>: de qué está hecha una lista (sus discos, y qué sellos y artistas tiene).</item>
/// </list>
/// No caduca sola: se vuelve a pedir con el botón de recargar o al vaciar la caché, y lo de un sello o
/// lista se borra al quitarlo (<see cref="Forget"/>). Si no se puede leer o escribir, se pide a la API.
/// </summary>
public sealed class SourceCache
{
    /// <summary>Sube si cambia <see cref="ReleaseSummary"/> o <see cref="ListPart"/> y lo guardado deja de valer.</summary>
    internal const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public SourceCache(string directory)
    {
        Directory = directory;
    }

    public string Directory { get; }

    internal string PathFor(DiscographyKind kind, long id) =>
        Path.Combine(Directory, $"{(kind == DiscographyKind.Label ? "label" : "artist")}-{id}.json");

    internal string ListPathFor(long listId) => Path.Combine(Directory, $"list-{listId}.json");

    // ---------------------------------------------------------------- discografías

    /// <summary>Discos guardados de ese sello o artista, o false si hay que pedirlos.</summary>
    public bool TryGet(DiscographyKind kind, long id, out IReadOnlyList<ReleaseSummary> releases)
    {
        var entry = Read<Entry<ReleaseSummary>>(PathFor(kind, id));
        releases = entry?.Items ?? [];
        return entry is not null;
    }

    public void Store(DiscographyKind kind, long id, IReadOnlyList<ReleaseSummary> releases) =>
        Write(PathFor(kind, id), new Entry<ReleaseSummary>(FormatVersion, DateTimeOffset.UtcNow, releases.ToList()));

    // ---------------------------------------------------------------- listas

    /// <summary>De qué está hecha una lista ya cargada, o false si hay que pedirla.</summary>
    public bool TryGetList(long listId, out IReadOnlyList<ListPart> parts)
    {
        var entry = Read<Entry<ListPart>>(ListPathFor(listId));
        parts = entry?.Items ?? [];
        return entry is not null;
    }

    public void StoreList(long listId, IReadOnlyList<ListPart> parts) =>
        Write(ListPathFor(listId), new Entry<ListPart>(FormatVersion, DateTimeOffset.UtcNow, parts.ToList()));

    /// <summary>Los discos sueltos de una lista ya cargada cuyo año aún no se ha buscado.</summary>
    public IReadOnlyList<ReleaseSummary> ReleasesWithoutYear(long listId) =>
        TryGetList(listId, out var parts) ? parts.Where(p => p.NeedsYear).Select(p => p.Release!).ToList() : [];

    /// <summary>
    /// Apunta en la lista los años encontrados (null = Discogs tampoco lo sabe): esos discos ya no se
    /// vuelven a buscar.
    /// </summary>
    public void SetYears(long listId, IReadOnlyDictionary<long, int?> years)
    {
        if (years.Count == 0 || !TryGetList(listId, out var parts)) return;
        StoreList(listId, parts.Select(p => p.Release is { } r && years.TryGetValue(r.ReleaseId, out var year)
            ? p with { Release = r with { Year = r.Year ?? year }, YearSearched = true }
            : p).ToList());
    }

    /// <summary>Al volver a pedir una lista a Discogs, los años ya buscados de sus discos se conservan.</summary>
    public static IReadOnlyList<ListPart> KeepYears(IReadOnlyList<ListPart> fresh, IReadOnlyList<ListPart> old)
    {
        var known = old.Where(p => p.Release is not null && (p.YearSearched || p.Release.Year is not null))
            .GroupBy(p => p.Release!.ReleaseId).ToDictionary(g => g.Key, g => g.First());
        return fresh.Select(p => p.Release is { Year: null } r && known.TryGetValue(r.ReleaseId, out var k)
            ? p with { Release = r with { Year = k.Release!.Year }, YearSearched = true }
            : p).ToList();
    }

    // ---------------------------------------------------------------- borrar

    /// <summary>
    /// Borra lo guardado de un sello o de una lista que se ha quitado: su discografía, o la composición de
    /// la lista y las discografías de sus sellos y artistas. Lo que sigue usando otra fuente
    /// (<paramref name="otherLabels"/>, <paramref name="otherLists"/>) se conserva.
    /// </summary>
    /// <returns>
    /// Los discos que sólo estaban en lo borrado, para borrar también su detalle guardado
    /// (<see cref="ReleaseDetailsCache.Remove"/>).
    /// </returns>
    public IReadOnlySet<long> Forget(DiscogsListKind kind, long id, IEnumerable<long> otherLabels, IEnumerable<long> otherLists)
    {
        // Lo que siguen usando las demás fuentes guardadas.
        var keptParts = otherLabels.Select(l => (DiscographyKind.Label, l)).ToHashSet();
        var keptReleases = new HashSet<long>();
        foreach (var listId in otherLists)
        {
            if (!TryGetList(listId, out var parts)) continue;
            foreach (var part in parts)
            {
                if (part.Release is { } r) keptReleases.Add(r.ReleaseId);
                else if (part.Kind is { } k) keptParts.Add((k, part.Id));
            }
        }
        foreach (var (k, partId) in keptParts)
            if (TryGet(k, partId, out var releases))
                keptReleases.UnionWith(releases.Select(r => r.ReleaseId));

        // Lo que tenía la fuente quitada.
        var removed = new HashSet<long>();
        var targets = new List<(DiscographyKind Kind, long Id)>();
        if (kind == DiscogsListKind.Label)
        {
            targets.Add((DiscographyKind.Label, id));
        }
        else if (kind == DiscogsListKind.UserList && TryGetList(id, out var parts))
        {
            foreach (var part in parts)
            {
                if (part.Release is { } r) removed.Add(r.ReleaseId);
                else if (part.Kind is { } k) targets.Add((k, part.Id));
            }
            Delete(ListPathFor(id));
        }

        foreach (var target in targets.Distinct())
        {
            if (keptParts.Contains(target)) continue;
            if (TryGet(target.Kind, target.Id, out var releases)) removed.UnionWith(releases.Select(r => r.ReleaseId));
            Delete(PathFor(target.Kind, target.Id));
        }

        removed.ExceptWith(keptReleases);
        return removed;
    }

    /// <summary>Sellos, artistas y listas guardados.</summary>
    public int Count
    {
        get
        {
            try { return System.IO.Directory.Exists(Directory) ? System.IO.Directory.EnumerateFiles(Directory, "*.json").Count() : 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }
    }

    /// <summary>Olvida todo lo guardado. Un archivo bloqueado se deja; se sobrescribirá.</summary>
    /// <returns>Sellos, artistas y listas borrados.</returns>
    public int Clear()
    {
        List<string> files;
        try
        {
            if (!System.IO.Directory.Exists(Directory)) return 0;
            files = System.IO.Directory.EnumerateFiles(Directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }

        var removed = 0;
        foreach (var file in files)
            if (Delete(file) && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                removed++;
        return removed;
    }

    // ---------------------------------------------------------------- archivos

    private static T? Read<T>(string path) where T : class, IVersioned
    {
        try
        {
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
            return entry is { Version: FormatVersion } && entry.HasItems ? entry : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null; // archivo roto o de otra versión: se vuelve a pedir y se sobrescribe
        }
    }

    private void Write<T>(string path, T entry)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entry, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sin guardar sólo se pierde el ahorro la próxima vez.
        }
    }

    private static bool Delete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private interface IVersioned
    {
        int Version { get; }
        bool HasItems { get; }
    }

    private sealed record Entry<T>(int Version, DateTimeOffset FetchedUtc, List<T>? Items) : IVersioned
    {
        public bool HasItems => Items is not null;
    }
}
