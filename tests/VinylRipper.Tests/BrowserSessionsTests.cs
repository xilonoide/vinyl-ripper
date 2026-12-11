using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public sealed class BrowserSessionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vr-browsers-" + Guid.NewGuid().ToString("N"));
    private string Roaming => Path.Combine(_dir, "Roaming");
    private string Local => Path.Combine(_dir, "Local");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Finds_the_installed_browsers_with_firefox_and_its_forks_first()
    {
        Directory.CreateDirectory(Path.Combine(Local, "Google", "Chrome", "User Data"));
        Directory.CreateDirectory(Path.Combine(Local, "Microsoft", "Edge", "User Data"));
        Directory.CreateDirectory(Path.Combine(Roaming, "Mozilla", "Firefox", "Profiles"));
        var libreWolf = Directory.CreateDirectory(Path.Combine(Roaming, "librewolf", "Profiles")).FullName;

        var sessions = BrowserSessions.Find(Roaming, Local);

        Assert.Equal(["Firefox", "LibreWolf", "Edge", "Chrome"], sessions.Select(s => s.Name));
        Assert.Equal("firefox", sessions[0].Argument);
        Assert.Equal("firefox:" + libreWolf, sessions[1].Argument);
        Assert.Equal("edge", sessions[2].Argument);
    }

    [Fact]
    public void Nothing_installed_means_no_sessions()
    {
        Assert.Empty(BrowserSessions.Find(Roaming, Local));
        Assert.Empty(BrowserSessions.Find("", ""));
    }
}
