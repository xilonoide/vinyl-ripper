namespace VinylRipper.Configuration;

/// <summary>
/// Un sello o una lista de Discogs añadido a mano por su URL: su número, su nombre y cuántos discos
/// tenía la última vez. Los sellos se guardan en <c>labels.json</c> y las listas en <c>lists.json</c>.
/// </summary>
public sealed class SavedSource
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? Count { get; set; }
}
