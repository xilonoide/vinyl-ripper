using VinylRipper.Security;
using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public sealed class YouTubeCookiesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vr-cookies-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private const string Header = "# Netscape HTTP Cookie File";

    private static string Line(string domain, string name) => $"{domain}\tTRUE\t/\tTRUE\t1893456000\t{name}\tvalor";

    [Fact]
    public void A_signed_in_YouTube_export_is_valid()
    {
        Assert.Null(YouTubeCookies.Check([Header, Line(".youtube.com", "PREF"), Line(".youtube.com", "SAPISID")]));
        // Las HttpOnly llevan el prefijo «#HttpOnly_» y no son comentarios.
        Assert.Null(YouTubeCookies.Check([Header, "#HttpOnly_" + Line(".youtube.com", "__Secure-3PSID")]));
    }

    [Fact]
    public void Rejects_files_that_are_not_a_cookies_txt()
    {
        Assert.Contains("formato", YouTubeCookies.Check(["{\"cookies\": []}"]));
        Assert.Contains("formato", YouTubeCookies.Check([Header]));
    }

    [Fact]
    public void Rejects_an_export_without_youtube_or_without_signing_in()
    {
        Assert.Contains("youtube.com", YouTubeCookies.Check([Header, Line(".google.com", "SAPISID")]));
        Assert.Contains("sesión iniciada", YouTubeCookies.Check([Header, Line(".youtube.com", "PREF"), Line(".youtube.com", "VISITOR_INFO1_LIVE")]));
    }

    private static string ValidCookies => string.Join("\n", Header, Line(".youtube.com", "SAPISID"));

    private YouTubeCookieStore Store(byte key = 42) => new(Path.Combine(_dir, "session.bin"), new XorProtector(key));

    /// <summary>Cifrado de pega para los tests (DPAPI sólo existe en Windows): XOR con una clave y una marca de 1 byte.</summary>
    private sealed class XorProtector(byte key) : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => [key, .. plain.Select(b => (byte)(b ^ key))];

        public byte[] Unprotect(byte[] data) =>
            data.Length > 0 && data[0] == key ? data[1..].Select(b => (byte)(b ^ key)).ToArray()
                : throw new System.Security.Cryptography.CryptographicException("Otra clave.");
    }

    [Fact]
    public void Text_with_windows_line_endings_is_valid()
    {
        Assert.Null(YouTubeCookies.CheckText(ValidCookies.Replace("\n", "\r\n")));
    }

    [Fact]
    public void Importing_saves_the_session_encrypted_and_deletes_the_original()
    {
        Directory.CreateDirectory(_dir);
        var original = Path.Combine(_dir, "cookies.txt");
        File.WriteAllText(original, ValidCookies);

        var store = Store();
        var (error, notDeleted) = store.Import(original);

        Assert.Null(error);
        Assert.Null(notDeleted);
        Assert.False(File.Exists(original));
        Assert.DoesNotContain("SAPISID", File.ReadAllText(store.FilePath));
        Assert.Equal(ValidCookies, store.Load());
        Assert.Equal(ValidCookies, Store().Load()); // tras reabrir la app
    }

    [Fact]
    public void An_invalid_file_is_neither_saved_nor_deleted()
    {
        Directory.CreateDirectory(_dir);
        var original = Path.Combine(_dir, "cookies.txt");
        File.WriteAllText(original, Header + "\n" + Line(".google.com", "SAPISID"));

        var store = Store();
        var (error, _) = store.Import(original);

        Assert.Contains("youtube.com", error);
        Assert.True(File.Exists(original));
        Assert.False(store.Exists);
        Assert.Null(store.Load());
        Assert.Contains("No existe", store.Import(Path.Combine(_dir, "no-existe.txt")).Error);
    }

    [Fact]
    public void A_session_from_another_key_is_not_used_and_can_be_removed()
    {
        Directory.CreateDirectory(_dir);
        var original = Path.Combine(_dir, "cookies.txt");
        File.WriteAllText(original, ValidCookies);
        Store().Import(original);

        var other = Store(7);
        Assert.True(other.Exists);
        Assert.Null(other.Load());

        other.Remove();
        Assert.False(other.Exists);
        Assert.Null(Store().Load());
    }

    [Fact]
    public void Cookies_go_to_yt_dlp_only_when_set_and_the_browser_wins()
    {
        var withCookies = new YtDlpDownloader(new YtDlpOptions("yt-dlp", null) { Cookies = ValidCookies });
        var args = withCookies.BuildArguments("https://youtu.be/x", "out", "n").ToList();
        Assert.Equal(YtDlpDownloader.CookiesPlaceholder, args[args.IndexOf("--cookies") + 1]);
        Assert.DoesNotContain(args, a => a.Contains("SAPISID"));
        Assert.Equal("https://youtu.be/x", args[^1]);
        Assert.Contains("--cookies", withCookies.BuildPreviewArguments("https://youtu.be/x", "out", "n"));

        Assert.DoesNotContain("--cookies", new YtDlpDownloader(new YtDlpOptions("yt-dlp", null)).BuildArguments("q", "out", "n"));

        var both = new YtDlpDownloader(new YtDlpOptions("yt-dlp", null) { Cookies = ValidCookies, CookiesFromBrowser = "firefox" });
        Assert.DoesNotContain("--cookies", both.BuildArguments("q", "out", "n"));
    }

    [Fact]
    public async Task Each_yt_dlp_run_gets_its_own_temporary_cookies_file_that_is_deleted_afterwards()
    {
        Directory.CreateDirectory(_dir);
        var temp = Path.Combine(_dir, "temp");
        // El falso yt-dlp anota los argumentos que recibe.
        var script = Path.Combine(_dir, "yt-dlp.cmd");
        File.WriteAllText(script, "@echo %*>\"%~dp0args.txt\"\r\n@exit /b 1\r\n");

        var downloader = new YtDlpDownloader(new YtDlpOptions(script, null, TempDirectory: temp) { Cookies = ValidCookies });
        await Assert.ThrowsAsync<YtDlpException>(() => downloader.DownloadMp3Async("https://youtu.be/x", Path.Combine(_dir, "out"), "n"));

        var args = File.ReadAllText(Path.Combine(_dir, "args.txt"));
        var used = System.Text.RegularExpressions.Regex.Match(args, @"--cookies ""?([^""\s]+)").Groups[1].Value;
        Assert.StartsWith(Path.Combine(temp, "cookies-"), used);
        Assert.Empty(Directory.GetFiles(temp, "cookies-*"));
    }

    [Fact]
    public void Rotated_cookies_are_explained_and_still_count_as_a_block()
    {
        var output = "WARNING: [youtube] The provided YouTube account cookies are no longer valid. They have likely been rotated in the browser as a security measure.\n" +
                     "ERROR: [youtube] abc: Sign in to confirm you're not a bot. Use --cookies-from-browser or --cookies for the authentication.";

        var message = YtDlpDownloader.SummarizeError(output);

        Assert.StartsWith(YouTubeCookies.RotatedMessage, message);
        Assert.True(YtDlpDownloader.NeedsSignIn(message));
        Assert.True(VinylRipper.Ripping.RipService.IsPassingError(message));
    }
}
