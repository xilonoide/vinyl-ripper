using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public class YtDlpUpdatesTests
{
    [Theory]
    [InlineData("2026.12.06", "2026.08.19", true)]
    [InlineData("2026.08.19", "2026.08.19", false)]
    [InlineData("2026.08.19", "2026.12.06", false)]
    [InlineData("2026.12.06.1", "2026.12.06", true)]   // revisión del mismo día
    [InlineData("2027.01.02", "2026.12.31", true)]
    [InlineData("nightly", "2026.08.19", false)]
    [InlineData("2026.12.06", "", false)]
    public void Newer_versions(string candidate, string installed, bool expected) =>
        Assert.Equal(expected, YtDlpUpdates.IsNewer(candidate, installed));

    [Theory]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.06", "2026.12.06")]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.06.1", "2026.12.06.1")]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/latest", null)]   // no ha redirigido
    [InlineData("https://github.com/login", null)]
    public void Latest_version_comes_from_the_release_redirect(string url, string? expected) =>
        Assert.Equal(expected, YtDlpUpdates.VersionFromReleaseUrl(new Uri(url)));
}
