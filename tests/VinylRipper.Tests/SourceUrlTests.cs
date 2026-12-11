using VinylRipper.YouTube;

namespace VinylRipper.Tests;

public class SourceUrlTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("  https://youtu.be/dQw4w9WgXcQ?si=abc  ", "https://youtu.be/dQw4w9WgXcQ?si=abc")]
    [InlineData("youtube.com/watch?v=dQw4w9WgXcQ&list=PL1", "https://youtube.com/watch?v=dQw4w9WgXcQ&list=PL1")]
    [InlineData("https://soundcloud.com/artista/cancion", "https://soundcloud.com/artista/cancion")]
    [InlineData("https://artista.bandcamp.com/track/cancion", "https://artista.bandcamp.com/track/cancion")]
    [InlineData("http://www.mixcloud.com/dj/sesion/", "http://www.mixcloud.com/dj/sesion/")]
    [InlineData("vimeo.com/12345", "https://vimeo.com/12345")]
    public void Web_addresses_are_accepted(string text, string expected)
    {
        Assert.True(SourceUrl.TryParse(text, out var url));
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Pink Floyd Dogs")]
    [InlineData("https://www.youtube.com/watch?v=a b")]
    [InlineData("localhost/x")]
    [InlineData("https://youtube./x")]
    [InlineData("ftp://youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData(@"C:\musica\dogs.mp3")]
    public void Anything_else_is_rejected(string? text)
    {
        Assert.False(SourceUrl.TryParse(text, out _));
    }

    [Fact]
    public void Several_urls_one_per_line_keep_their_order_without_blanks_or_repeats()
    {
        var text = "https://youtu.be/a\r\n\r\n  soundcloud.com/x/y  \nhttps://youtu.be/a\n";

        Assert.True(SourceUrl.TryParseLines(text, out var urls, out var invalid));
        Assert.Equal(["https://youtu.be/a", "https://soundcloud.com/x/y"], urls);
        Assert.Empty(invalid);
    }

    [Fact]
    public void A_bad_line_is_reported_and_nothing_is_accepted()
    {
        Assert.False(SourceUrl.TryParseLines("https://youtu.be/a\nPink Floyd Dogs", out _, out var invalid));
        Assert.Equal(["Pink Floyd Dogs"], invalid);

        Assert.False(SourceUrl.TryParseLines(" \n ", out var none, out _));
        Assert.Empty(none);
    }
}
