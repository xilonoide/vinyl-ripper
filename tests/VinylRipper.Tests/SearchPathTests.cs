using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public sealed class SearchPathTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vr-path-" + Guid.NewGuid().ToString("N"));

    public SearchPathTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Linked_folders_are_left_out_and_the_rest_keep_their_order()
    {
        var sep = Path.PathSeparator;
        var path = $@"C:\Windows\System32{sep}C:\Users\u\AppData\Local\Programs\OpenAI\Codex\bin{sep} {sep}C:\ffmpeg\bin";

        var safe = SearchPath.WithoutLinks(path, dir => dir.Contains("Codex"));

        Assert.Equal($@"C:\Windows\System32{sep}C:\ffmpeg\bin", safe);
    }

    [Fact]
    public void Empty_path_stays_empty() => Assert.Equal(string.Empty, SearchPath.WithoutLinks(null, _ => false));

    [Fact]
    public void A_real_junction_and_what_is_inside_it_count_as_links()
    {
        var target = Directory.CreateDirectory(Path.Combine(_dir, "real", "bin")).FullName;
        var link = Path.Combine(_dir, "link");
        try { Directory.CreateSymbolicLink(link, Path.Combine(_dir, "real")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // sin permiso para crear enlaces

        Assert.False(SearchPath.IsLinkOrInsideLink(target));
        Assert.True(SearchPath.IsLinkOrInsideLink(link));
        Assert.True(SearchPath.IsLinkOrInsideLink(Path.Combine(link, "bin")));
    }
}
