using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public class DiscogsUrlTests
{
    [Theory]
    [InlineData("https://www.discogs.com/es/label/2971-Time-Unlimited", 2971)]
    [InlineData("https://www.discogs.com/label/2971-Time-Unlimited", 2971)]
    [InlineData("https://www.discogs.com/label/2971", 2971)]
    [InlineData("  discogs.com/pt_BR/label/2971-Time-Unlimited?page=2  ", 2971)]
    [InlineData("https://www.discogs.com/label/2971-Time-Unlimited/", 2971)]
    [InlineData("2971", 2971)]
    public void Label_id_is_read_from_its_url(string url, long expected)
    {
        Assert.True(DiscogsUrl.TryParseLabelId(url, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("https://www.discogs.com/es/lists/Favourite-Hard-Trance-Labels-Artists/23026", 23026)]
    [InlineData("https://www.discogs.com/lists/Favourite-Hard-Trance-Labels-Artists/23026", 23026)]
    [InlineData("https://www.discogs.com/lists/23026", 23026)]
    [InlineData("23026", 23026)]
    public void List_id_is_read_from_its_url(string url, long expected)
    {
        Assert.True(DiscogsUrl.TryParseListId(url, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("https://www.discogs.com/es/lists/Favourite/23026")]
    [InlineData("https://www.discogs.com/es/release/123-Algo")]
    [InlineData("https://www.youtube.com/label/2971")]
    [InlineData("Time Unlimited")]
    public void Not_a_label_url(string? url) => Assert.False(DiscogsUrl.TryParseLabelId(url, out _));

    [Theory]
    [InlineData("https://www.discogs.com/es/label/2971-Time-Unlimited")]
    [InlineData("https://www.discogs.com/es/lists/Sin-numero")]
    public void Not_a_list_url(string url) => Assert.False(DiscogsUrl.TryParseListId(url, out _));
}
