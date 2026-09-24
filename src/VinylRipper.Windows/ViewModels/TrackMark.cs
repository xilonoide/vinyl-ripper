namespace VinylRipper.Windows.ViewModels;

public enum TrackMarkKind
{
    /// <summary>Descargada, pero de otra fuente: conviene escucharla por si es otra versión.</summary>
    Fallback,

    /// <summary>No se ha podido descargar ni reintentándolo.</summary>
    Failed,
}

/// <summary>Cómo le fue a una pista en la última descarga, para marcarla en las listas.</summary>
/// <param name="Detail">Qué pasó, para el tooltip.</param>
/// <param name="Source">De dónde se bajó (en <see cref="TrackMarkKind.Fallback"/>): la escucha usa esa misma.</param>
public sealed record TrackMark(TrackMarkKind Kind, string Detail, string? Source = null);
