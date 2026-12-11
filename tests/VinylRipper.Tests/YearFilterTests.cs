using VinylRipper.Discogs;

namespace VinylRipper.Tests;

public class YearFilterTests
{
    [Theory]
    [InlineData(1995, null, null, true)]
    [InlineData(null, null, null, true)]
    [InlineData(1995, 1995, 1999, true)]   // extremos incluidos
    [InlineData(1999, 1995, 1999, true)]
    [InlineData(1994, 1995, 1999, false)]
    [InlineData(2000, 1995, 1999, false)]
    [InlineData(2010, 1995, null, true)]   // sólo «Desde»
    [InlineData(1990, null, 1995, true)]   // sólo «Hasta»
    [InlineData(1996, null, 1995, false)]
    [InlineData(1997, 1999, 1995, true)]   // al revés se entiende igual
    [InlineData(null, 1995, null, false)]  // sin año no entra si hay límite
    public void Matches(int? year, int? from, int? to, bool expected) =>
        Assert.Equal(expected, YearFilter.Matches(year, from, to));
}
