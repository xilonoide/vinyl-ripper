using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public class ReleaseOrderTests
{
    private static readonly ReleaseSummary Acid = new(1, "Hardfloor", "Acperience", 1992, null, null);
    private static readonly ReleaseSummary Sync = new(2, "Silent Breed", "Sync In", 1998, null, null);
    private static readonly ReleaseSummary Strong = new(3, "K", "Only The Strong", 1998, null, null);
    private static readonly ReleaseSummary NoYear = new(4, "Arrakis", "The Spice", null, null, null);
    private static readonly ReleaseSummary[] All = [Acid, Sync, Strong, NoYear];

    private static long[] Sort(ReleaseOrder order, Func<ReleaseSummary, int?>? yearOf = null) =>
        All.Order(new ReleaseOrderComparer(order, yearOf ?? (r => r.Year))).Select(r => r.ReleaseId).ToArray();

    [Fact]
    public void Newest_first_with_unknown_years_last_and_ties_by_name() =>
        Assert.Equal([3L, 2L, 1L, 4L], Sort(ReleaseOrder.YearNewestFirst));   // 1998 K, 1998 Silent Breed, 1992, sin año

    [Fact]
    public void Oldest_first_still_leaves_unknown_years_last() =>
        Assert.Equal([1L, 3L, 2L, 4L], Sort(ReleaseOrder.YearOldestFirst));

    [Fact]
    public void By_name_is_artist_then_title_both_ways()
    {
        Assert.Equal([4L, 1L, 3L, 2L], Sort(ReleaseOrder.NameAscending));     // Arrakis, Hardfloor, K, Silent Breed
        Assert.Equal([2L, 3L, 1L, 4L], Sort(ReleaseOrder.NameDescending));
    }

    [Fact]
    public void Years_found_later_count_for_the_order() =>
        Assert.Equal([4L, 3L, 2L, 1L], Sort(ReleaseOrder.YearNewestFirst, r => r.ReleaseId == 4 ? 2005 : r.Year));
}
