using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public class SideATests
{
    private static List<Track> Positions(params string[] positions) =>
        positions.Select((p, i) => new Track(p, $"Pista {i + 1}", null, null)).ToList();

    [Theory]
    [InlineData(new[] { "A1", "A2", "B1" }, 0)]
    [InlineData(new[] { "A", "B" }, 0)]
    [InlineData(new[] { "a1", "b1" }, 0)]
    [InlineData(new[] { "A1a", "A1b", "B" }, 0)]
    [InlineData(new[] { "A.1", "B.1" }, 0)]
    [InlineData(new[] { "AA", "A" }, 1)]          // la cara AA de un single es la otra cara
    [InlineData(new[] { "AA1", "B1" }, 0)]        // sin cara A: la primera pista
    [InlineData(new[] { "B1", "A1" }, 1)]         // tracklist desordenado: la de la cara A
    [InlineData(new[] { "1", "2", "3" }, 0)]      // CD: la primera
    [InlineData(new[] { "", "A1" }, 1)]
    public void First_track_of_side_A(string[] positions, int expected) =>
        Assert.Equal(expected, SideA.FirstTrackIndex(Positions(positions)));

    [Fact]
    public void No_tracks_no_index() => Assert.Equal(-1, SideA.FirstTrackIndex([]));
}
