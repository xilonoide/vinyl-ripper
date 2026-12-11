using System.Text;
using VinylRipper.Discogs;
using VinylRipper.Ripping;

namespace VinylRipper.Tests;

public sealed class RipLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vr-log-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly ReleaseSummary Animals = new(99, "Pink Floyd", "Animals", 1977, null, null);

    private static RipItem Item(string position, string title, string source) =>
        new(new TrackSelection(Animals, new Track(position, title, null, null), 1, 3), "Pink Floyd - Animals (1977)",
            @"C:\salida\Pink Floyd - Animals (1977)", $"Pink Floyd - {title}", source, [], null);

    private static RipLogData Data() => new(
        new DateTime(2026, 9, 25, 18, 42, 0),
        new TimeSpan(1, 5, 7),
        @"C:\salida\639000000000000000",
        910,
        [new RipFailure(Item("A2", "Dogs", "https://www.youtube.com/watch?v=dogs"),
            [new("https://www.youtube.com/watch?v=dogs", "ERROR: [youtube] dogs: Private video"),
             new("ytsearch1:Pink Floyd Dogs", "YouTube no ha encontrado ningún vídeo con esa búsqueda.")])],
        [new RipFallback(Item("B1", "Sheep", "https://www.youtube.com/watch?v=sheep"), "ytsearch1:Pink Floyd Sheep",
            [new("https://www.youtube.com/watch?v=sheep", "ERROR: [youtube] sheep: Video unavailable")])]);

    [Fact]
    public void Lists_failures_and_alternative_sources_with_the_time_it_took()
    {
        var text = RipLog.Build(Data());

        Assert.Contains("Ha tardado:           1 h 05 min 07 s", text);
        Assert.Contains("Descargadas:          910", text);
        Assert.Contains("Sin descargar:        1", text);
        Assert.Contains("https://www.discogs.com/release/99", text);
        Assert.Contains("A2. Dogs", text);
        Assert.Contains("Vídeo de Discogs https://www.youtube.com/watch?v=dogs", text);
        Assert.Contains("→ ERROR: [youtube] dogs: Private video", text);
        Assert.Contains("Búsqueda en YouTube «Pink Floyd Dogs»", text);
        Assert.Contains("https://www.youtube.com/results?search_query=Pink%20Floyd%20Dogs", text);

        var alternatives = text[text.IndexOf("DESCARGADAS DE OTRA FUENTE", StringComparison.Ordinal)..];
        Assert.Contains("B1. Sheep", alternatives);
        Assert.Contains("→ ERROR: [youtube] sheep: Video unavailable", alternatives);
        Assert.Contains("Búsqueda en YouTube «Pink Floyd Sheep»", alternatives);
        Assert.Contains("descargada como «Pink Floyd - Sheep.mp3»", alternatives);
    }

    [Fact]
    public void Ends_with_the_failed_video_links_of_each_undownloaded_track_ready_for_the_manual_url_popup()
    {
        var text = RipLog.Build(Data());

        var manual = text[text.IndexOf("ENLACES PARA «URL MANUAL»", StringComparison.Ordinal)..];
        var lines = manual.Split(Environment.NewLine).ToList();
        var dogs = lines.IndexOf("Pink Floyd - Animals (1977) — A2. Dogs");
        Assert.True(dogs > 0);
        Assert.Equal("https://www.youtube.com/watch?v=dogs", lines[dogs + 1]);
        Assert.Equal("", lines[dogs + 2]);
        Assert.DoesNotContain(lines, l => l.StartsWith("ytsearch1:", StringComparison.Ordinal));
        // Sheep se bajó de otra fuente: ya tiene su MP3, no hace falta aquí.
        Assert.DoesNotContain("Sheep", manual);
    }

    [Fact]
    public void Without_video_links_there_is_no_manual_url_section()
    {
        var onlySearches = Data() with
        {
            Failures = [new RipFailure(Item("A1", "Pigs", "ytsearch1:Pink Floyd Pigs"),
                [new("ytsearch1:Pink Floyd Pigs", "YouTube no ha encontrado ningún vídeo con esa búsqueda.")])],
            Fallbacks = [],
        };

        Assert.DoesNotContain("URL MANUAL", RipLog.Build(onlySearches));
    }

    [Fact]
    public void Writes_one_file_per_download_and_rewrites_it_after_a_retry()
    {
        var path = RipLog.Write(_dir, Data());
        var again = RipLog.Write(_dir, Data() with { Failures = [] });

        Assert.Equal(path, again);
        Assert.Equal("log_rip_639000000000000000.txt", Path.GetFileName(path));
        Assert.Contains("Sin descargar:        0", File.ReadAllText(path, Encoding.UTF8));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData(42, "42 s")]
    [InlineData(187, "3 min 07 s")]
    [InlineData(3907, "1 h 05 min 07 s")]
    [InlineData(26 * 3600, "26 h 00 min 00 s")]
    public void Formats_the_duration(int seconds, string expected) =>
        Assert.Equal(expected, RipLog.FormatDuration(TimeSpan.FromSeconds(seconds)));
}
