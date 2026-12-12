using System.Net;
using System.Text;
using VinylRipper.Discogs;
using VinylRipper.Ripping;
using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public class DiscogsServerErrorRetryTests
{
    private sealed class SequenceHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var status = statuses[Math.Min(Calls, statuses.Length - 1)];
            Calls++;
            var body = request.RequestUri!.Host.StartsWith("i.") ? (HttpContent)new ByteArrayContent([0xFF, 0xD8, 0xFF])
                : new StringContent("""{ "id": 1, "username": "u" }""", Encoding.UTF8, "application/json");
            return Task.FromResult(new HttpResponseMessage(status) { Content = body });
        }
    }

    private static DiscogsClient Client(SequenceHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(DiscogsClient.BaseUrl) }, "tok") { ServerErrorDelay = TimeSpan.Zero };

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_passing_server_error_is_retried(HttpStatusCode error)
    {
        var handler = new SequenceHandler(error, error, HttpStatusCode.OK);

        var me = await Client(handler).GetIdentityAsync();

        Assert.Equal("u", me.Username);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task A_persistent_server_error_gives_up_with_a_clear_message()
    {
        var handler = new SequenceHandler(HttpStatusCode.InternalServerError);

        var ex = await Assert.ThrowsAsync<DiscogsException>(() => Client(handler).GetIdentityAsync());

        Assert.Equal(1 + DiscogsClient.ServerErrorRetries, handler.Calls);
        Assert.Equal(500, ex.StatusCode);
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task Client_errors_are_not_retried()
    {
        var handler = new SequenceHandler(HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DiscogsException>(() => Client(handler).GetIdentityAsync());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Cover_download_also_retries_server_errors()
    {
        var handler = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);

        var bytes = await Client(handler).DownloadImageAsync("https://i.discogs.com/x.jpg");

        Assert.Equal([0xFF, 0xD8, 0xFF], bytes);
        Assert.Equal(2, handler.Calls);
    }
}

public sealed class RipServiceRetryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vr-rip-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>
    /// Descargador falso (seguro con varias descargas a la vez): falla las pistas indicadas las primeras N
    /// veces, apunta cada llamada y cuántas hay en marcha a la vez. Con <see cref="Mp3Template"/> deja un
    /// MP3 de verdad en su sitio (para que ffmpeg pueda incrustarle la portada).
    /// </summary>
    private sealed class FakeDownloader : IAudioDownloader
    {
        private readonly object _gate = new();
        private int _running;

        public Dictionary<string, int> FailuresLeft { get; } = new();
        /// <summary>Fuentes que fallan siempre, con el error que da yt-dlp (vídeo borrado, privado…).</summary>
        public Dictionary<string, string> BrokenSources { get; } = new();
        public List<(string Source, string Directory, string FileName)> Calls { get; } = [];
        public int MaxConcurrent { get; private set; }
        public TimeSpan Duration { get; init; } = TimeSpan.Zero;
        public string? Mp3Template { get; init; }
        public Action<string>? OnDownload { get; init; }
        /// <summary>Sin <see cref="Mp3Template"/>, deja un "MP3" cuyo contenido es la fuente de la que salió.</summary>
        public bool WriteSource { get; init; }
        /// <summary>Pistas cuya descarga no acaba nunca (un directo de YouTube): sólo para si se cancela.</summary>
        public HashSet<string> Hanging { get; } = [];
        /// <summary>Las primeras N llamadas fallan como cuando YouTube bloquea ("no eres un bot").</summary>
        public int ThrottledCalls { get; set; }

        public async Task<string> DownloadMp3Async(string urlOrSearch, string outputDirectory, string fileNameWithoutExtension,
            IProgress<YtDlpProgress>? progress = null, CancellationToken ct = default)
        {
            bool fail;
            lock (_gate)
            {
                Calls.Add((urlOrSearch, outputDirectory, fileNameWithoutExtension));
                MaxConcurrent = Math.Max(MaxConcurrent, ++_running);
                fail = FailuresLeft.TryGetValue(fileNameWithoutExtension, out var left) && left > 0;
                if (fail) FailuresLeft[fileNameWithoutExtension] = left - 1;
            }
            bool throttled;
            lock (_gate) throttled = ThrottledCalls-- > 0;
            if (throttled)
            {
                lock (_gate) _running--;
                throw new YtDlpException("ERROR: [youtube] abc: Sign in to confirm you're not a bot. Use --cookies-from-browser");
            }
            if (BrokenSources.TryGetValue(urlOrSearch, out var broken))
            {
                lock (_gate) _running--;
                throw new YtDlpException(broken);
            }
            try
            {
                OnDownload?.Invoke(fileNameWithoutExtension);
                if (Hanging.Contains(fileNameWithoutExtension)) await Task.Delay(Timeout.Infinite, ct);
                if (Duration > TimeSpan.Zero) await Task.Delay(Duration, ct);
                if (fail) throw new YtDlpException("ERROR: HTTP Error 500: Internal Server Error");

                var path = Path.Combine(outputDirectory, fileNameWithoutExtension + ".mp3");
                if (Mp3Template is not null)
                {
                    Directory.CreateDirectory(outputDirectory);
                    File.Copy(Mp3Template, path, overwrite: true);
                }
                else if (WriteSource)
                {
                    Directory.CreateDirectory(outputDirectory);
                    File.WriteAllText(path, urlOrSearch);
                }
                return path;
            }
            finally
            {
                lock (_gate) _running--;
            }
        }

        public int CallsFor(string fileName)
        {
            lock (_gate) return Calls.Count(c => c.FileName == fileName);
        }
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static readonly ReleaseSummary Animals = new(99, "Pink Floyd", "Animals", 1977, null, null);

    private static IReadOnlyList<TrackSelection> Tracks(params (string Position, string Title)[] tracks) =>
        tracks.Select((t, i) => new TrackSelection(Animals, new Track(t.Position, t.Title, null, null), i + 1, tracks.Length)).ToList();

    private RipService Service(FakeDownloader downloader, TimeSpan? trackTimeout = null)
    {
        // Detalle ya en caché (con el vídeo de "Dogs"): el ripeo no hace ninguna petición HTTP.
        var cache = new ReleaseDetailsCache(Path.Combine(_dir, "cache"));
        cache.Store(new ReleaseDetails(99, "Pink Floyd", "Animals", 1977, [],
            [new Video("https://www.youtube.com/watch?v=dogs", "Pink Floyd - Dogs", 1026)]));
        var discogs = new DiscogsClient(new HttpClient { BaseAddress = new Uri("http://127.0.0.1:9/") }, "tok");
        return new RipService(discogs, downloader, covers: null, releases: cache, retryPause: TimeSpan.Zero, trackTimeout: trackTimeout,
            throttlePause: TimeSpan.Zero);
    }

    private static IReadOnlyList<TrackSelection> ManyTracks(int count) =>
        Tracks(Enumerable.Range(1, count).Select(i => ($"A{i}", $"Song {i}")).ToArray());

    [Fact]
    public async Task When_YouTube_keeps_blocking_it_stops_instead_of_trying_every_track()
    {
        var downloader = new FakeDownloader { ThrottledCalls = int.MaxValue };

        var result = await Service(downloader).RipAsync(ManyTracks(40), _dir);

        Assert.True(result.Blocked);
        Assert.Equal(0, result.Downloaded);
        // Una racha, la pausa y otra racha (más las que ya estaban en marcha), no las 40 ni su reintento.
        Assert.InRange(downloader.Calls.Count, 2 * ThrottleGuard.Threshold, 2 * ThrottleGuard.Threshold + 2 * RipService.MaxParallelDownloads);
        Assert.Equal(40, result.Failures.Count);
        Assert.Equal(40 - downloader.Calls.Count, result.Failures.Count(f => f.Error == RipService.NotTriedMessage));
    }

    [Fact]
    public async Task After_the_pause_it_carries_on_if_YouTube_lets_it()
    {
        var downloader = new FakeDownloader { ThrottledCalls = ThrottleGuard.Threshold };

        var result = await Service(downloader).RipAsync(ManyTracks(20), _dir);

        Assert.False(result.Blocked);
        Assert.Equal(20, result.Downloaded);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task Progress_counts_the_tracks_that_failed()
    {
        var downloader = new FakeDownloader();
        downloader.FailuresLeft["Pink Floyd - Pigs"] = 10;
        var reports = new List<RipProgress>();

        await Service(downloader).RipAsync(Tracks(("A1", "Pigs"), ("B1", "Sheep")), _dir,
            new SyncProgress<RipProgress>(p => { lock (reports) reports.Add(p); }));

        var downloading = reports.Where(p => p.Phase == RipPhase.Downloading).ToList();
        Assert.Equal(1, downloading.Last(p => p.CompletedTracks == 2).FailedTracks);
    }

    [Fact]
    public async Task A_track_that_takes_too_long_is_skipped_as_a_failure_and_not_retried_on_its_own()
    {
        var downloader = new FakeDownloader();
        downloader.Hanging.Add("Pink Floyd - Dogs");

        var result = await Service(downloader, TimeSpan.FromMilliseconds(200))
            .RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep")), _dir);

        Assert.Equal(2, result.Downloaded);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("Dogs", failure.Track);
        Assert.True(failure.TimedOut);
        Assert.Contains("Se ha saltado", failure.Error);
        // Ni las alternativas ni el reintento automático: una sola llamada, la que se cortó.
        Assert.Equal(1, downloader.CallsFor("Pink Floyd - Dogs"));
        Assert.Equal(0, result.RecoveredOnRetry);
    }

    [Fact]
    public async Task Cancelling_is_still_cancelling_not_a_timeout()
    {
        var downloader = new FakeDownloader();
        downloader.Hanging.Add("Pink Floyd - Dogs");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(downloader).RipAsync(Tracks(("A2", "Dogs")), _dir, ct: cts.Token));
    }

    [Fact]
    public async Task Everything_ok_means_one_call_per_track_and_no_failures()
    {
        var downloader = new FakeDownloader();

        var result = await Service(downloader).RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs")), _dir);

        Assert.Equal(2, result.Downloaded);
        Assert.Empty(result.Failures);
        Assert.Equal(0, result.RecoveredOnRetry);
        Assert.Equal(2, downloader.Calls.Count);
        Assert.Equal("https://www.youtube.com/watch?v=dogs", downloader.Calls.Single(c => c.FileName == "Pink Floyd - Dogs").Source);
    }

    [Fact]
    public async Task A_passing_failure_is_retried_at_the_end_with_the_same_source_and_name()
    {
        var downloader = new FakeDownloader();
        downloader.FailuresLeft["Pink Floyd - Dogs"] = 1;
        var phases = new List<RipPhase>();

        var result = await Service(downloader).RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep")), _dir,
            new SyncProgress<RipProgress>(p => phases.Add(p.Phase)));

        Assert.Equal(3, result.Downloaded);
        Assert.Empty(result.Failures);
        Assert.Equal(1, result.RecoveredOnRetry);
        var dogs = downloader.Calls.Where(c => c.FileName == "Pink Floyd - Dogs").ToList();
        Assert.Equal(2, dogs.Count);
        Assert.Equal(dogs[0], dogs[1]);
        // El reintento va después de todas las demás, no justo tras el fallo.
        var lastDogs = downloader.Calls.FindLastIndex(c => c.FileName == "Pink Floyd - Dogs");
        Assert.True(downloader.Calls.FindIndex(c => c.FileName == "Pink Floyd - Sheep") < lastDogs);
        Assert.Equal(downloader.Calls.Count - 1, lastDogs);
        Assert.Contains(RipPhase.Retrying, phases);
    }

    [Fact]
    public async Task Persistent_failures_are_returned_together_and_can_be_retried_later()
    {
        var downloader = new FakeDownloader();
        downloader.FailuresLeft["Pink Floyd - Dogs"] = 2;   // falla a la primera y en el reintento automático
        downloader.FailuresLeft["Pink Floyd - Sheep"] = 2;
        var service = Service(downloader);

        var result = await service.RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep")), _dir);

        Assert.Equal(1, result.Downloaded);
        Assert.Equal(["Dogs", "Sheep"], result.Failures.Select(f => f.Track));
        Assert.All(result.Failures, f => Assert.Contains("500", f.Error));
        Assert.Equal("Pink Floyd - Animals (1977)", result.Failures[0].Release);

        var retry = await service.RetryAsync(result.Failures, _dir);

        Assert.Equal(2, retry.Downloaded);
        Assert.Empty(retry.Failures);
        Assert.Equal(3, downloader.CallsFor("Pink Floyd - Dogs"));
    }

    [Fact]
    public async Task Retrying_keeps_names_that_depend_on_the_whole_release()
    {
        var downloader = new FakeDownloader();
        downloader.FailuresLeft["Pink Floyd - Anonim A2"] = 5;
        var service = Service(downloader);

        var result = await service.RipAsync(Tracks(("A1", "Anonim"), ("A2", "Anonim")), _dir);
        downloader.FailuresLeft.Clear();
        await service.RetryAsync(result.Failures, _dir);

        // Si se recalculase sólo con la pista fallida, se llamaría "Pink Floyd - Anonim" y pisaría a la A1.
        Assert.Equal("Pink Floyd - Anonim A2", downloader.Calls[^1].FileName);
        Assert.Equal(Path.Combine(_dir, "Pink Floyd - Animals (1977)"), downloader.Calls[^1].Directory);
    }

    private const string ManualVideo = "https://www.youtube.com/watch?v=manual";

    [Fact]
    public async Task A_manual_url_replaces_the_fallback_mp3_with_the_same_name()
    {
        var downloader = new FakeDownloader { WriteSource = true };
        downloader.BrokenSources[DogsVideo] = "ERROR: [youtube] dogs: Video unavailable";
        var service = Service(downloader);
        var result = await service.RipAsync(Tracks(("A2", "Dogs")), _dir);
        var item = Assert.Single(result.Fallbacks).Item;
        var mp3 = Path.Combine(item.ReleaseDirectory, "Pink Floyd - Dogs.mp3");
        Assert.NotEqual(ManualVideo, File.ReadAllText(mp3));

        var manual = await service.RipFromSourceAsync(item, ManualVideo, _dir);

        Assert.Equal(1, manual.Downloaded);
        Assert.Empty(manual.Failures);
        Assert.Empty(manual.Fallbacks);
        Assert.Equal(ManualVideo, downloader.Calls[^1].Source);
        Assert.Equal(ManualVideo, File.ReadAllText(mp3));
        Assert.Equal(["Pink Floyd - Dogs.mp3"], Directory.GetFiles(item.ReleaseDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_failing_manual_url_keeps_the_previous_mp3_and_tries_nothing_else()
    {
        var downloader = new FakeDownloader { WriteSource = true };
        downloader.BrokenSources[DogsVideo] = "ERROR: [youtube] dogs: Video unavailable";
        var service = Service(downloader);
        var item = Assert.Single((await service.RipAsync(Tracks(("A2", "Dogs")), _dir)).Fallbacks).Item;
        var mp3 = Path.Combine(item.ReleaseDirectory, "Pink Floyd - Dogs.mp3");
        var before = File.ReadAllText(mp3);
        downloader.BrokenSources[ManualVideo] = "ERROR: [youtube] manual: Sign in to confirm your age";
        var calls = downloader.Calls.Count;

        var manual = await service.RipFromSourceAsync(item, ManualVideo, _dir);

        Assert.Equal(0, manual.Downloaded);
        var failure = Assert.Single(manual.Failures);
        Assert.Same(item, failure.Item);
        Assert.Contains("confirm your age", failure.Error);
        Assert.Equal(calls + 1, downloader.Calls.Count);
        Assert.Equal(before, File.ReadAllText(mp3));
    }

    private const string DogsVideo = "https://www.youtube.com/watch?v=dogs";

    [Fact]
    public async Task A_discogs_video_that_no_longer_exists_falls_back_to_a_search_right_away()
    {
        var downloader = new FakeDownloader();
        downloader.BrokenSources[DogsVideo] = "ERROR: [youtube] dogs: Video unavailable";

        var result = await Service(downloader).RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs")), _dir);

        Assert.Equal(2, result.Downloaded);
        Assert.Empty(result.Failures);
        Assert.Equal(0, result.RecoveredOnRetry);
        Assert.Equal([DogsVideo, "ytsearch1:Pink Floyd Dogs"],
            downloader.Calls.Where(c => c.FileName == "Pink Floyd - Dogs").Select(c => c.Source));
        var fallback = Assert.Single(result.Fallbacks);
        Assert.Equal("Dogs", fallback.Item.Selection.Track.Title);
        Assert.Equal("ytsearch1:Pink Floyd Dogs", fallback.Source);
        Assert.Equal(DogsVideo, Assert.Single(fallback.Failed).Source);
    }

    [Fact]
    public async Task A_search_without_results_tries_again_without_the_brackets()
    {
        var downloader = new FakeDownloader();
        downloader.BrokenSources["ytsearch1:Pink Floyd Pigs (Three Different Ones)"] = "YouTube no ha encontrado ningún vídeo con esa búsqueda.";

        var result = await Service(downloader).RipAsync(Tracks(("B1", "Pigs (Three Different Ones)")), _dir);

        Assert.Equal(1, result.Downloaded);
        Assert.Equal("ytsearch1:Pink Floyd Pigs", Assert.Single(result.Fallbacks).Source);
    }

    [Fact]
    public async Task A_passing_error_does_not_switch_source()
    {
        var downloader = new FakeDownloader();
        downloader.BrokenSources[DogsVideo] = "ERROR: [youtube] dogs: HTTP Error 429: Too Many Requests";

        var result = await Service(downloader).RipAsync(Tracks(("A2", "Dogs")), _dir);

        // A la primera y en el reintento, siempre el vídeo de Discogs: una búsqueda también se toparía con el 429.
        Assert.Equal([DogsVideo, DogsVideo], downloader.Calls.Select(c => c.Source));
        Assert.Contains("429", Assert.Single(result.Failures).Error);
        Assert.Empty(result.Fallbacks);
    }

    [Fact]
    public async Task When_every_source_fails_the_failure_lists_them_all()
    {
        var downloader = new FakeDownloader();
        downloader.BrokenSources[DogsVideo] = "ERROR: [youtube] dogs: Private video";
        downloader.BrokenSources["ytsearch1:Pink Floyd Dogs"] = "YouTube no ha encontrado ningún vídeo con esa búsqueda.";

        var result = await Service(downloader).RipAsync(Tracks(("A2", "Dogs")), _dir);

        var failure = Assert.Single(result.Failures);
        Assert.Equal([DogsVideo, "ytsearch1:Pink Floyd Dogs"], failure.Attempts.Select(a => a.Source));
        Assert.Contains("Private video", failure.Error);
        Assert.Contains("ningún vídeo", failure.Error);
        Assert.Equal(4, downloader.Calls.Count); // las dos fuentes, a la primera y en el reintento
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: Video unavailable", false)]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access to this video", false)]
    [InlineData("yt-dlp terminó sin generar Pink Floyd - Dogs.mp3.", false)]
    [InlineData("YouTube no ha encontrado ningún vídeo con esa búsqueda.", false)]
    [InlineData("ERROR: [youtube] abc: HTTP Error 429: Too Many Requests", true)]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm you're not a bot", true)]
    [InlineData("ERROR: HTTP Error 500: Internal Server Error", true)]
    [InlineData("ERROR: Unable to download webpage: <urlopen error [WinError 10060] ...>", true)]
    public void Tells_passing_errors_from_dead_sources(string message, bool passing) =>
        Assert.Equal(passing, RipService.IsPassingError(message));

    [Fact]
    public async Task Downloads_three_at_a_time_and_no_more()
    {
        var downloader = new FakeDownloader { Duration = TimeSpan.FromMilliseconds(60) };
        var tracks = Tracks(Enumerable.Range(1, 8).Select(i => ($"A{i}", $"Pista {i}")).ToArray());

        var result = await Service(downloader).RipAsync(tracks, _dir);

        Assert.Equal(8, result.Downloaded);
        Assert.Equal(RipService.MaxParallelDownloads, downloader.MaxConcurrent);
    }

    [Fact]
    public async Task Progress_counts_finished_and_running_tracks()
    {
        var downloader = new FakeDownloader { Duration = TimeSpan.FromMilliseconds(40) };
        var reports = new List<RipProgress>();
        var gate = new object();

        await Service(downloader).RipAsync(Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep"), ("B2", "Pigs 2")), _dir,
            new SyncProgress<RipProgress>(p => { lock (gate) reports.Add(p); }));

        var downloading = reports.Where(r => r.Phase == RipPhase.Downloading).ToList();
        Assert.All(downloading, r => Assert.InRange(r.ActiveTracks.Count, 0, RipService.MaxParallelDownloads));
        Assert.Contains(downloading, r => r.ActiveTracks.Count == RipService.MaxParallelDownloads);
        Assert.Equal(4, downloading.Max(r => r.CompletedTracks));
        Assert.Equal(100, reports[^1].OverallPercent);
    }

    [Fact]
    public async Task Cover_is_kept_until_every_track_of_the_release_has_it_in_its_id3()
    {
        var ffmpeg = ToolLocator.FindOnPath(ToolLocator.FfmpegFileName);
        if (ffmpeg is null) return; // sin ffmpeg no se puede incrustar nada

        var temp = Path.Combine(_dir, "temp");
        var mp3 = await RunFfmpegAsync(ffmpeg, Path.Combine(_dir, "silencio.mp3"),
            "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo", "-t", "1", "-c:a", "libmp3lame", "-b:a", "96k");
        var jpeg = await RunFfmpegAsync(ffmpeg, Path.Combine(_dir, "portada.jpg"),
            "-f", "lavfi", "-i", "color=c=red:s=32x32", "-frames:v", "1");
        var coverPath = Path.Combine(temp, "cover-99.jpg");

        // La portada debe seguir ahí en cada descarga: si se borrase antes de tiempo, las pistas
        // posteriores del disco se quedarían sin ella en el ID3.
        var missingCoverAt = new List<string>();
        var downloader = new FakeDownloader
        {
            Duration = TimeSpan.FromMilliseconds(30),
            Mp3Template = mp3,
            OnDownload = name => { if (!File.Exists(coverPath)) lock (missingCoverAt) missingCoverAt.Add(name); },
        };
        var cache = new ReleaseDetailsCache(Path.Combine(_dir, "cache"));
        cache.Store(new ReleaseDetails(99, "Pink Floyd", "Animals", 1977, [], [], "https://i.discogs.com/animals.jpg"));
        var images = new HttpClient(new ImageHandler(File.ReadAllBytes(jpeg))) { BaseAddress = new Uri(DiscogsClient.BaseUrl) };
        var service = new RipService(new DiscogsClient(images, "tok"), downloader, new CoverArtEmbedder(ffmpeg, temp), cache, TimeSpan.Zero);

        var result = await service.RipAsync(Tracks(Enumerable.Range(1, 5).Select(i => ($"A{i}", $"Pista {i}")).ToArray()), _dir);

        Assert.Equal(5, result.Downloaded);
        Assert.Empty(result.ReleasesWithoutCover);
        Assert.Empty(missingCoverAt);
        foreach (var file in Directory.GetFiles(Path.Combine(_dir, "Pink Floyd - Animals (1977)"), "*.mp3"))
            Assert.Contains("APIC", Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        Assert.False(File.Exists(coverPath)); // y al terminar, fuera de temp
    }

    private sealed class ImageHandler(byte[] image) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
    }

    private static async Task<string> RunFfmpegAsync(string ffmpeg, string output, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" }.Concat(args).Append(output)) psi.ArgumentList.Add(a);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var p = System.Diagnostics.Process.Start(psi)!;
        await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.True(File.Exists(output), $"ffmpeg no generó {output}");
        return output;
    }

    [Fact]
    public async Task Continuing_a_cut_download_only_fetches_the_missing_tracks()
    {
        var tracks = Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep"));
        var release = Path.Combine(_dir, "Pink Floyd - Animals (1977)");
        Directory.CreateDirectory(release);
        File.WriteAllText(Path.Combine(release, "Pink Floyd - Pigs.mp3"), "ya bajada");
        Assert.Equal(1, RipService.CountAlreadyThere(tracks, _dir));
        var downloader = new FakeDownloader { WriteSource = true };

        var result = await Service(downloader).RipAsync(tracks, _dir);

        Assert.Equal(2, result.Downloaded);
        Assert.Equal(1, result.AlreadyThere);
        Assert.Equal(0, downloader.CallsFor("Pink Floyd - Pigs"));
        Assert.Equal("ya bajada", File.ReadAllText(Path.Combine(release, "Pink Floyd - Pigs.mp3")));
        // El vídeo de Discogs sigue yendo a su pista aunque las de antes no se bajen.
        Assert.Equal("https://www.youtube.com/watch?v=dogs", downloader.Calls.Single(c => c.FileName == "Pink Floyd - Dogs").Source);
        Assert.Equal(3, RipService.CountAlreadyThere(tracks, _dir));
    }

    [Fact]
    public async Task Two_editions_of_the_same_release_download_each_mp3_once()
    {
        var cd = Animals with { ReleaseId = 100, Format = "CD" };
        var tracks = Tracks(("A1", "Pigs"), ("A2", "Dogs"))
            .Concat([new TrackSelection(cd, new Track("1", "Pigs", null, null), 1, 2)]).ToList();
        var downloader = new FakeDownloader { WriteSource = true };

        var result = await Service(downloader).RipAsync(tracks, _dir);

        Assert.Equal(2, result.Downloaded);
        Assert.Equal(1, result.SameFile);
        Assert.Equal(1, downloader.CallsFor("Pink Floyd - Pigs"));
    }

    [Fact]
    public async Task Continuing_skips_tracks_that_failed_for_a_lasting_reason_but_retries_passing_ones()
    {
        var tracks = Tracks(("A1", "Pigs"), ("A2", "Dogs"), ("B1", "Sheep"));
        var first = new FakeDownloader
        {
            WriteSource = true,
            OnDownload = name =>
            {
                if (name == "Pink Floyd - Pigs") throw new YtDlpException("YouTube no ha encontrado ningún vídeo con esa búsqueda.");
                if (name == "Pink Floyd - Sheep") throw new YtDlpException("ERROR: HTTP Error 500: Internal Server Error");
            },
        };
        var cut = await Service(first).RipAsync(tracks, _dir);
        Assert.Equal(2, cut.Failures.Count);
        Assert.True(File.Exists(Path.Combine(_dir, FailedTracksLog.FileName)));
        Assert.Equal((1, 1), RipService.CountDone(tracks, _dir)); // Dogs bajada; Pigs falló por algo que no cambia

        // Al continuar, Pigs no se intenta (vuelve como fallo, con su motivo) y Sheep, que fue pasajero, sí.
        var again = new FakeDownloader { WriteSource = true };
        var continued = await Service(again).RipAsync(tracks, _dir);
        Assert.Equal(0, again.CallsFor("Pink Floyd - Pigs"));
        Assert.Equal(1, again.CallsFor("Pink Floyd - Sheep"));
        Assert.Equal(1, continued.SkippedFailed);
        Assert.Contains("ningún vídeo", continued.Failures.Single().Error);
        Assert.Equal((2, 1), RipService.CountDone(tracks, _dir));

        // «Reintentar» (o retryFailed) sí la prueba; al salir bien, el registro se queda vacío y se borra.
        var retried = await Service(again).RetryAsync(continued.Failures, _dir);
        Assert.Equal(1, retried.Downloaded);
        Assert.Equal((3, 0), RipService.CountDone(tracks, _dir));
        Assert.False(File.Exists(Path.Combine(_dir, FailedTracksLog.FileName)));
    }

    [Fact]
    public async Task Asking_to_retry_failed_tracks_tries_them_again()
    {
        var tracks = Tracks(("A1", "Pigs"));
        var broken = new FakeDownloader { OnDownload = _ => throw new YtDlpException("ERROR: [youtube] x: Video unavailable") };
        await Service(broken).RipAsync(tracks, _dir);

        var downloader = new FakeDownloader { WriteSource = true };
        var result = await Service(downloader).RipAsync(tracks, _dir, retryFailed: true);

        Assert.Equal(1, downloader.CallsFor("Pink Floyd - Pigs"));
        Assert.Equal(1, result.Downloaded);
        Assert.Equal(0, result.SkippedFailed);
    }

    [Theory]
    [InlineData("ERROR: [youtube] x: Sign in to confirm you're not a bot.", false)]
    [InlineData("ERROR: HTTP Error 429: Too Many Requests", false)]
    [InlineData(RipService.NotTriedMessage, false)]
    [InlineData("YouTube no ha encontrado ningún vídeo con esa búsqueda.", true)]
    [InlineData("ERROR: [youtube] x: Video unavailable", true)]
    public void Only_lasting_errors_are_skipped_next_time(string error, bool lasting)
    {
        Assert.Equal(lasting, FailedTracksLog.IsLasting([new RipAttempt("ytsearch1:x", error)]));
    }

    [Fact]
    public void Nothing_is_already_there_in_a_folder_that_does_not_exist()
    {
        Assert.Equal(0, RipService.CountAlreadyThere(Tracks(("A1", "Pigs")), Path.Combine(_dir, "no-existe")));
    }
}

public class RipEtaTests
{
    [Fact]
    public void Says_nothing_until_there_is_some_history()
    {
        var now = TimeSpan.Zero;
        var eta = new RipEta(() => now);

        now = TimeSpan.FromSeconds(10);
        Assert.Null(eta.Remaining(0.5));
        now = TimeSpan.FromSeconds(30);
        Assert.Null(eta.Remaining(0));
    }

    [Fact]
    public void Extrapolates_the_pace_so_far()
    {
        var now = TimeSpan.Zero;
        var eta = new RipEta(() => now);

        now = TimeSpan.FromMinutes(10);
        Assert.Equal(TimeSpan.FromMinutes(30), eta.Remaining(0.25));   // 10 min por cada 25 %
        Assert.Equal(TimeSpan.Zero, eta.Remaining(1));
    }

    [Fact]
    public void Restart_counts_from_now()
    {
        var now = TimeSpan.Zero;
        var eta = new RipEta(() => now);
        now = TimeSpan.FromMinutes(60);
        eta.Restart();

        now = TimeSpan.FromMinutes(61);
        Assert.Equal(TimeSpan.FromMinutes(1), eta.Remaining(0.5));
    }

    [Theory]
    [InlineData(20, "queda menos de 1 min")]
    [InlineData(60, "quedan ~1 min")]
    [InlineData(61, "quedan ~2 min")]
    [InlineData(47 * 60 + 10, "quedan ~48 min")]
    [InlineData(3600, "quedan ~1 h 00 min")]
    [InlineData(2 * 3600 + 4 * 60 + 1, "quedan ~2 h 05 min")]
    public void Formats_rounding_up(int seconds, string expected) =>
        Assert.Equal(expected, RipEta.Format(TimeSpan.FromSeconds(seconds)));
}
