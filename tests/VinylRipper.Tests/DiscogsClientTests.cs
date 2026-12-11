using System.Net;
using System.Text;
using System.Text.Json;
using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public class DiscogsParsingTests
{
    [Fact]
    public void ParseBasicInformation_maps_fields_and_joins_artists()
    {
        var json = """
        {
          "id": 1234,
          "title": "Animals",
          "year": 1977,
          "thumb": "https://i.discogs.com/thumb.jpg",
          "formats": [ { "name": "Vinyl", "descriptions": ["LP", "Album"] }, { "name": "Vinyl" } ],
          "artists": [ { "name": "Pink Floyd (2)", "anv": "", "join": "" } ]
        }
        """;
        using var doc = JsonDocument.Parse(json);

        var r = DiscogsClient.ParseBasicInformation(doc.RootElement);

        Assert.Equal(1234, r.ReleaseId);
        Assert.Equal("Pink Floyd", r.Artist);
        Assert.Equal("Animals", r.Title);
        Assert.Equal(1977, r.Year);
        Assert.Equal("Vinyl", r.Format);
        Assert.Equal("https://i.discogs.com/thumb.jpg", r.Thumb);
        Assert.Equal("Pink Floyd – Animals (1977)", r.DisplayName);
    }

    [Fact]
    public void ParseBasicInformation_treats_year_zero_as_unknown()
    {
        using var doc = JsonDocument.Parse("""{ "id": 1, "title": "X", "year": 0, "artists": [] }""");
        var r = DiscogsClient.ParseBasicInformation(doc.RootElement);
        Assert.Null(r.Year);
        Assert.Null(r.Format);
        Assert.Equal(" – X", r.DisplayName);
    }

    [Fact]
    public void JoinArtists_respects_join_field()
    {
        var json = """
        { "artists": [
            { "name": "Simon", "join": "&" },
            { "name": "Garfunkel (3)", "join": "Feat." },
            { "name": "Alguien", "anv": "Someone", "join": "" }
        ] }
        """;
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Simon & Garfunkel Feat. Someone", DiscogsClient.JoinArtists(doc.RootElement));
    }

    [Theory]
    [InlineData("Nirvana (2)", "Nirvana")]
    [InlineData("Nirvana", "Nirvana")]
    [InlineData("Blink (182)", "Blink")]
    [InlineData("  Tool (2)  ", "Tool")]
    public void CleanArtist_removes_disambiguation_suffix(string input, string expected) =>
        Assert.Equal(expected, DiscogsClient.CleanArtist(input));

    [Fact]
    public void SplitDisplayTitle()
    {
        Assert.Equal(("Pink Floyd", "Animals"), DiscogsClient.SplitDisplayTitle("Pink Floyd (2) - Animals"));
        Assert.Equal(("", "Sin guion"), DiscogsClient.SplitDisplayTitle("Sin guion"));
        Assert.Equal(("A", "B - C"), DiscogsClient.SplitDisplayTitle("A - B - C"));
    }

    [Fact]
    public void Label_catalog_and_styles_for_id3()
    {
        using var doc = JsonDocument.Parse("""
            { "labels": [ { "name": "Time Unlimited (2)", "catno": "TU 012" }, { "name": "Otro", "catno": "X" } ],
              "genres": ["Electronic"], "styles": ["Hard Trance", "Acid", "Hard Trance"] }
            """);
        Assert.Equal(("Time Unlimited", "TU 012"), DiscogsClient.ParseLabel(doc.RootElement));
        Assert.Equal(["Hard Trance", "Acid"], DiscogsClient.ParseStyles(doc.RootElement));

        using var bare = JsonDocument.Parse("""{ "labels": [ { "name": "White", "catno": "none" } ], "genres": ["Electronic"] }""");
        Assert.Equal(("White", (string?)null), DiscogsClient.ParseLabel(bare.RootElement));
        Assert.Equal(["Electronic"], DiscogsClient.ParseStyles(bare.RootElement));
    }

    [Fact]
    public void ListDescriptor_key_is_stable_per_kind_and_id()
    {
        Assert.Equal("CollectionFolder:123", new DiscogsListDescriptor(DiscogsListKind.CollectionFolder, 123, "Rock", 40).Key);
        Assert.Equal("Wantlist:0", new DiscogsListDescriptor(DiscogsListKind.Wantlist, 0, "Deseados", null).Key);
    }
}

public class DiscogsClientHttpTests
{
    /// <summary>Handler falso: responde según la ruta y registra las peticiones.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var key = request.RequestUri!.PathAndQuery;
            if (Routes.TryGetValue(key, out var factory)) return Task.FromResult(factory());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (DiscogsClient Client, FakeHandler Handler) Create(string token = "tok")
    {
        var handler = new FakeHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri(DiscogsClient.BaseUrl) };
        return (new DiscogsClient(http, token), handler);
    }

    [Fact]
    public async Task Sends_token_header_and_caches_identity()
    {
        var (client, handler) = Create("mi-token");
        handler.Routes["/oauth/identity"] = () => Json("""{ "id": 7, "username": "sergi" }""");

        var me = await client.GetIdentityAsync();
        await client.GetIdentityAsync();

        Assert.Equal("sergi", me.Username);
        var req = Assert.Single(handler.Requests);
        Assert.Equal("Discogs", req.Headers.Authorization!.Scheme);
        Assert.Equal("token=mi-token", req.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task Unauthorized_becomes_DiscogsException()
    {
        var (client, handler) = Create();
        handler.Routes["/oauth/identity"] = () => Json("""{ "message": "bad" }""", HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<DiscogsException>(() => client.GetIdentityAsync());
        Assert.Equal(401, ex.StatusCode);
        Assert.Contains("Token", ex.Message);
    }

    [Fact]
    public async Task Wantlist_follows_pagination_and_reports_progress()
    {
        var (client, handler) = Create();
        handler.Routes["/oauth/identity"] = () => Json("""{ "id": 7, "username": "sergi" }""");
        handler.Routes["/users/sergi/wants?sort=artist&sort_order=asc&page=1&per_page=100"] = () => Json("""
            { "pagination": { "pages": 2 }, "wants": [
                { "basic_information": { "id": 1, "title": "Uno", "year": 1990, "artists": [{ "name": "A" }] } }
            ] }
            """);
        handler.Routes["/users/sergi/wants?sort=artist&sort_order=asc&page=2&per_page=100"] = () => Json("""
            { "pagination": { "pages": 2 }, "wants": [
                { "basic_information": { "id": 2, "title": "Dos", "year": 1991, "artists": [{ "name": "B" }] } }
            ] }
            """);

        var pages = new List<PageProgress>();
        var progress = new SynchronousProgress<PageProgress>(pages.Add);
        var releases = await client.GetListReleasesAsync(new DiscogsListDescriptor(DiscogsListKind.Wantlist, 0, "Deseados", null), progress);

        Assert.Equal([1L, 2L], releases.Select(r => r.ReleaseId));
        Assert.Equal([new PageProgress(1, 2), new PageProgress(2, 2)], pages);
    }

    [Fact]
    public async Task Inventory_dedups_and_splits_title()
    {
        var (client, handler) = Create();
        handler.Routes["/oauth/identity"] = () => Json("""{ "id": 7, "username": "sergi" }""");
        handler.Routes["/users/sergi/inventory?status=All&sort=artist&sort_order=asc&page=1&per_page=100"] = () => Json("""
            { "pagination": { "pages": 1 }, "listings": [
                { "release": { "id": 5, "title": "Pink Floyd - Animals", "artist": "Pink Floyd (2)", "year": 1977, "format": "LP", "thumbnail": "t" } },
                { "release": { "id": 5, "title": "Pink Floyd - Animals", "artist": "Pink Floyd (2)", "year": 1977, "format": "LP", "thumbnail": "t" } }
            ] }
            """);

        var releases = await client.GetListReleasesAsync(new DiscogsListDescriptor(DiscogsListKind.Inventory, 0, "Inventario", null));

        var r = Assert.Single(releases);
        Assert.Equal("Pink Floyd", r.Artist);
        Assert.Equal("Animals", r.Title);
        Assert.Equal("LP", r.Format);
    }

    [Fact]
    public async Task GetRelease_parses_tracks_and_videos_skipping_headings()
    {
        var (client, handler) = Create();
        handler.Routes["/releases/99"] = () => Json("""
            {
              "id": 99, "title": "Animals", "year": 1977,
              "artists": [{ "name": "Pink Floyd (2)" }],
              "tracklist": [
                { "position": "", "type_": "heading", "title": "Side A" },
                { "position": "A1", "type_": "track", "title": "Pigs On The Wing (Part One)", "duration": "1:25" },
                { "position": "A2", "type_": "track", "title": "Dogs", "duration": "17:06", "artists": [{ "name": "Waters" }, { "name": "Gilmour" }] }
              ],
              "videos": [
                { "uri": "https://www.youtube.com/watch?v=x", "title": "Pink Floyd - Dogs", "duration": 1026 },
                { "uri": "", "title": "vacío" }
              ]
            }
            """);

        var details = await client.GetReleaseAsync(99);

        Assert.Equal("Pink Floyd", details.Artist);
        Assert.Equal(1977, details.Year);
        Assert.Equal(2, details.Tracks.Count);
        Assert.Equal("Dogs", details.Tracks[1].Title);
        Assert.Equal("WatersGilmour", details.Tracks[1].Artist);
        Assert.Null(details.Tracks[0].Artist);
        var video = Assert.Single(details.Videos);
        Assert.Equal(1026, video.DurationSeconds);
    }

    [Fact]
    public async Task Label_releases_follow_pagination_and_dedup()
    {
        var (client, handler) = Create();
        handler.Routes["/labels/2971/releases?page=1&per_page=100"] = () => Json("""
            { "pagination": { "pages": 2, "items": 3 }, "releases": [
                { "id": 1, "artist": "Hardfloor (2)", "title": "Acperience", "year": 1992, "format": "12\"", "catno": "TU 001", "thumb": "t1" },
                { "id": 1, "artist": "Hardfloor (2)", "title": "Acperience", "year": 1992, "format": "12\"", "catno": "TU 001R", "thumb": "t1" }
            ] }
            """);
        handler.Routes["/labels/2971/releases?page=2&per_page=100"] = () => Json("""
            { "pagination": { "pages": 2, "items": 3 }, "releases": [
                { "id": 2, "artist": "Varios", "title": "Recopilatorio", "year": 0, "format": "CD", "catno": "TU 002" }
            ] }
            """);

        var releases = await client.GetListReleasesAsync(new DiscogsListDescriptor(DiscogsListKind.Label, 2971, "Time Unlimited", null));

        Assert.Equal([1L, 2L], releases.Select(r => r.ReleaseId));
        Assert.Equal("Hardfloor", releases[0].Artist);
        Assert.Equal(1992, releases[0].Year);
        Assert.Equal("t1", releases[0].Thumb);
        Assert.Null(releases[1].Year);
    }

    [Fact]
    public async Task GetLabel_reads_name_and_release_count()
    {
        var (client, handler) = Create();
        handler.Routes["/labels/2971"] = () => Json("""{ "id": 2971, "name": "Time Unlimited" }""");
        handler.Routes["/labels/2971/releases?page=1&per_page=1"] = () => Json("""{ "pagination": { "pages": 57, "items": 57 }, "releases": [] }""");

        var label = await client.GetLabelAsync(2971);

        Assert.Equal(new DiscogsListDescriptor(DiscogsListKind.Label, 2971, "Time Unlimited", 57), label);
        Assert.Equal("Label:2971", label.Key);
    }

    [Fact]
    public async Task GetList_count_is_unknown_when_it_has_labels_or_artists()
    {
        var (client, handler) = Create();
        handler.Routes["/lists/23026"] = () => Json("""
            { "id": 23026, "name": "Favourite Hard Trance", "items": [
                { "type": "release", "id": 1 }, { "type": "label", "id": 3 }
            ] }
            """);
        handler.Routes["/lists/5"] = () => Json("""
            { "id": 5, "name": "Sólo discos", "items": [ { "type": "release", "id": 1 }, { "type": "master", "id": 2 } ] }
            """);

        Assert.Null((await client.GetListAsync(23026)).Count);
        Assert.Equal(2, (await client.GetListAsync(5)).Count);
    }

    [Fact]
    public async Task List_expands_its_labels_and_artists_into_their_releases()
    {
        var (client, handler) = Create();
        handler.Routes["/lists/23026"] = () => Json("""
            { "id": 23026, "name": "Hard Trance", "items": [
                { "type": "release", "id": 10, "display_title": "E-Razor - Yeti / Mantra" },
                { "type": "label", "id": 2971, "display_title": "Time Unlimited" },
                { "type": "artist", "id": 77, "display_title": "Hardfloor (2)" }
            ] }
            """);
        handler.Routes["/labels/2971/releases?page=1&per_page=100"] = () => Json("""
            { "pagination": { "pages": 1 }, "releases": [
                { "id": 1, "artist": "Hardfloor (2)", "title": "Acperience", "year": 1992 },
                { "id": 10, "artist": "E-Razor", "title": "Yeti / Mantra", "year": 1998 }
            ] }
            """);
        handler.Routes["/artists/77/releases?sort=year&sort_order=asc&page=1&per_page=100"] = () => Json("""
            { "pagination": { "pages": 1 }, "releases": [
                { "id": 500, "type": "master", "main_release": 1, "role": "Main", "artist": "Hardfloor", "title": "Acperience", "year": 1992 },
                { "id": 2, "type": "release", "role": "Main", "artist": "Hardfloor", "title": "Respect", "year": 1994, "format": "2xLP" },
                { "id": 3, "type": "release", "role": "Appearance", "artist": "Various", "title": "Recopilatorio", "year": 1995 },
                { "id": 4, "type": "release", "role": "TrackAppearance", "artist": "Various", "title": "Otro", "year": 1996 },
                { "id": 501, "type": "master", "role": "Main", "artist": "Hardfloor", "title": "Sin edición" }
            ] }
            """);

        var details = new List<string?>();
        var releases = await client.GetListReleasesAsync(new DiscogsListDescriptor(DiscogsListKind.UserList, 23026, "Hard Trance", null),
            new SynchronousProgress<PageProgress>(p => details.Add(p.Detail)));

        // Sin repetidos: el 10 viene de la lista y del sello; el 1, del sello y del master del artista.
        Assert.Equal([10L, 1L, 2L], releases.Select(r => r.ReleaseId));
        Assert.Equal("2xLP", releases[2].Format);
        Assert.Contains("Time Unlimited", details);
        Assert.Contains("Hardfloor", details);
    }

    [Fact]
    public async Task Missing_label_is_a_404_DiscogsException()
    {
        var (client, _) = Create();
        var ex = await Assert.ThrowsAsync<DiscogsException>(() => client.GetLabelAsync(999));
        Assert.Equal(404, ex.StatusCode);
    }

    [Fact]
    public async Task Label_releases_are_cached_and_refresh_asks_again()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vinyl-ripper-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new SourceCache(dir);
            var handler = new FakeHandler();
            var http = new HttpClient(handler) { BaseAddress = new Uri(DiscogsClient.BaseUrl) };
            var calls = 0;
            handler.Routes["/labels/2971/releases?page=1&per_page=100"] = () =>
            {
                calls++;
                return Json("""{ "pagination": { "pages": 1 }, "releases": [ { "id": 1, "artist": "Hardfloor (2)", "title": "Acperience", "year": 1992, "format": "LP", "thumb": "t" } ] }""");
            };
            var label = new DiscogsListDescriptor(DiscogsListKind.Label, 2971, "Time Unlimited", null);

            var first = await new DiscogsClient(http, "tok") { Sources = cache }.GetListReleasesAsync(label);
            var second = await new DiscogsClient(http, "tok") { Sources = cache }.GetListReleasesAsync(label);

            Assert.Equal(1, calls);
            Assert.Equal(first, second);
            Assert.Equal(1, cache.Count);

            await new DiscogsClient(http, "tok") { Sources = cache, RefreshSources = true }.GetListReleasesAsync(label);
            Assert.Equal(2, calls);

            Assert.Equal(1, cache.Clear());
            Assert.Equal(0, cache.Count);
            Assert.False(cache.TryGet(DiscographyKind.Label, 2971, out _));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task List_composition_is_cached_so_reopening_needs_no_requests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vinyl-ripper-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new SourceCache(dir);
            var handler = new FakeHandler();
            var http = new HttpClient(handler) { BaseAddress = new Uri(DiscogsClient.BaseUrl) };
            handler.Routes["/lists/5"] = () => Json("""
                { "items": [ { "type": "master", "id": 500, "display_title": "Hardfloor - Acperience" }, { "type": "label", "id": 2971, "display_title": "Time Unlimited" } ] }
                """);
            handler.Routes["/masters/500"] = () => Json("""{ "main_release": 1 }""");
            handler.Routes["/labels/2971/releases?page=1&per_page=100"] = () => Json("""{ "pagination": { "pages": 1 }, "releases": [ { "id": 2, "artist": "B", "title": "Dos" } ] }""");
            var list = new DiscogsListDescriptor(DiscogsListKind.UserList, 5, "Lista", null);

            var first = await new DiscogsClient(http, "tok") { Sources = cache }.GetListReleasesAsync(list);
            var requests = handler.Requests.Count;
            var second = await new DiscogsClient(http, "tok") { Sources = cache }.GetListReleasesAsync(list);

            Assert.Equal([1L, 2L], first.Select(r => r.ReleaseId));
            Assert.Equal(first, second);
            Assert.Equal(requests, handler.Requests.Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Broken_discography_file_is_ignored()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vinyl-ripper-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new SourceCache(dir);
            Directory.CreateDirectory(dir);
            File.WriteAllText(cache.PathFor(DiscographyKind.Artist, 77), "{ roto");
            Assert.False(cache.TryGet(DiscographyKind.Artist, 77, out _));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Retries_on_429()
    {
        var (client, handler) = Create();
        var calls = 0;
        handler.Routes["/oauth/identity"] = () =>
        {
            calls++;
            if (calls == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return r;
            }
            return Json("""{ "id": 1, "username": "u" }""");
        };

        var me = await client.GetIdentityAsync();

        Assert.Equal("u", me.Username);
        Assert.Equal(2, calls);
    }

    /// <summary>IProgress que invoca en el mismo hilo (Progress&lt;T&gt; usa el SynchronizationContext y es asíncrono).</summary>
    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
