using VinylRipper.Discogs;

namespace VinylRipper.Windows.ViewModels;

/// <summary>Una opción del desplegable de orden de la lista de discos.</summary>
public sealed record ReleaseOrderOption(ReleaseOrder Value, string Label);
