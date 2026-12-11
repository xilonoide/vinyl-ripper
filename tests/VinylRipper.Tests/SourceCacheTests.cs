using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public sealed class SourceCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vinyl-ripper-tests", Guid.NewGuid().ToString("N"));
    private readonly SourceCache _cache;

    public SourceCacheTests()
    {
        _cache = new SourceCache(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ReleaseSummary R(long id) => new(id, "A", $"T{id}", 2000, null, null);

    [Fact]
    public void List_parts_roundtrip()
    {
        _cache.StoreList(5, [new ListPart(null, 1, "A - T1", R(1)), new ListPart(DiscographyKind.Label, 2971, "Time Unlimited")]);

        Assert.True(_cache.TryGetList(5, out var parts));
        Assert.Equal(2, parts.Count);
        Assert.Equal(R(1), parts[0].Release);
        Assert.Equal((DiscographyKind?)DiscographyKind.Label, parts[1].Kind);
        Assert.False(_cache.TryGetList(6, out _));
    }

    [Fact]
    public void Forgetting_a_label_deletes_its_discography_and_returns_its_releases()
    {
        _cache.Store(DiscographyKind.Label, 2971, [R(1), R(2)]);

        var orphans = _cache.Forget(DiscogsListKind.Label, 2971, otherLabels: [], otherLists: []);

        Assert.Equal([1L, 2L], orphans.Order());
        Assert.False(_cache.TryGet(DiscographyKind.Label, 2971, out _));
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public void Forgetting_a_list_keeps_what_other_sources_still_use()
    {
        // La lista 5: un disco suelto (1), el sello 2971 (que también está en «Sellos») y el artista 77.
        _cache.StoreList(5, [
            new ListPart(null, 1, "A - T1", R(1)),
            new ListPart(DiscographyKind.Label, 2971, "Time Unlimited"),
            new ListPart(DiscographyKind.Artist, 77, "Hardfloor"),
        ]);
        _cache.Store(DiscographyKind.Label, 2971, [R(10), R(11)]);
        _cache.Store(DiscographyKind.Artist, 77, [R(11), R(20)]);
        // La lista 6 sigue teniendo el disco 1.
        _cache.StoreList(6, [new ListPart(null, 1, "A - T1", R(1))]);

        var orphans = _cache.Forget(DiscogsListKind.UserList, 5, otherLabels: [2971], otherLists: [6]);

        // Sólo el 20: el 1 sigue en la lista 6 y el 11 en el sello 2971.
        Assert.Equal([20L], orphans);
        Assert.False(_cache.TryGetList(5, out _));
        Assert.False(_cache.TryGet(DiscographyKind.Artist, 77, out _));
        Assert.True(_cache.TryGet(DiscographyKind.Label, 2971, out _));
        Assert.True(_cache.TryGetList(6, out _));
    }

    [Fact]
    public void Release_details_of_removed_releases_are_deleted()
    {
        var releases = new ReleaseDetailsCache(Path.Combine(_dir, "releases"));
        releases.Store(new ReleaseDetails(1, "A", "T1", 2000, [], []));
        releases.Store(new ReleaseDetails(2, "A", "T2", 2000, [], []));

        Assert.Equal(1, releases.Remove([1L, 99L]));

        Assert.False(releases.TryGet(1, out _));
        Assert.True(releases.TryGet(2, out _));
    }

    private static ReleaseSummary NoYear(long id) => new(id, "A", $"T{id}", null, null, null);

    [Fact]
    public void Years_found_are_saved_and_not_searched_again()
    {
        _cache.StoreList(5, [
            new ListPart(null, 1, "A - T1", NoYear(1)),
            new ListPart(null, 2, "A - T2", NoYear(2)),
            new ListPart(null, 3, "A - T3", R(3)),                 // ya tiene año
            new ListPart(DiscographyKind.Label, 2971, "Sello"),
        ]);
        Assert.Equal([1L, 2L], _cache.ReleasesWithoutYear(5).Select(r => r.ReleaseId));

        // El 1 tiene año en Discogs; el 2 tampoco lo tiene allí: se apunta igual, para no volver a buscarlo.
        _cache.SetYears(5, new Dictionary<long, int?> { [1] = 1996, [2] = null });

        Assert.Empty(_cache.ReleasesWithoutYear(5));
        Assert.True(_cache.TryGetList(5, out var parts));
        Assert.Equal(1996, parts[0].Release!.Year);
        Assert.Null(parts[1].Release!.Year);
        Assert.True(parts[1].YearSearched);
        Assert.Empty(_cache.ReleasesWithoutYear(99));               // lista no cargada
    }

    [Fact]
    public void Reloading_a_list_keeps_the_years_already_found()
    {
        IReadOnlyList<ListPart> old = [
            new ListPart(null, 1, "A - T1", NoYear(1) with { Year = 1996 }, YearSearched: true),
            new ListPart(null, 2, "A - T2", NoYear(2), YearSearched: true),
        ];
        IReadOnlyList<ListPart> fresh = [
            new ListPart(null, 1, "A - T1", NoYear(1)),
            new ListPart(null, 2, "A - T2", NoYear(2)),
            new ListPart(null, 4, "A - T4", NoYear(4)),             // nuevo en la lista
        ];

        var merged = SourceCache.KeepYears(fresh, old);

        Assert.Equal(1996, merged[0].Release!.Year);
        Assert.False(merged[1].NeedsYear);
        Assert.True(merged[2].NeedsYear);
    }

    [Theory]
    [InlineData(0, "menos de un minuto")]
    [InlineData(30, "menos de un minuto")]
    [InlineData(60, "un minuto")]
    [InlineData(61, "unos 2 minutos")]
    [InlineData(300, "unos 5 minutos")]
    [InlineData(3500, "unos 59 minutos")]
    [InlineData(3600, "unas 1 h")]
    [InlineData(4200, "unas 1 h 10 min")]
    public void Time_estimate_is_one_second_per_disc(int discs, string expected)
    {
        Assert.Equal(expected, YearSearchEstimate.Describe(YearSearchEstimate.For(discs)));
    }
}
