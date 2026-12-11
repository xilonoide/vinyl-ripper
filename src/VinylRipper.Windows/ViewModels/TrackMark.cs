namespace VinylRipper.Windows.ViewModels;

public enum TrackMarkKind
{
    /// <summary>Descargada, pero de otra fuente: conviene escucharla por si es otra versión.</summary>
    Fallback,

    /// <summary>No se ha podido descargar ni reintentándolo.</summary>
    Failed,

    /// <summary>Bajada después, de una URL que ha pegado el usuario.</summary>
    Manual,
}

/// <summary>Cómo le fue a una pista en la última descarga, para marcarla en las listas.</summary>
/// <param name="Detail">Qué pasó, para el tooltip.</param>
/// <param name="Source">De dónde se bajó (en <see cref="TrackMarkKind.Fallback"/> y <see cref="TrackMarkKind.Manual"/>): la escucha usa esa misma.</param>
/// <param name="CookiesFromBrowser">En <see cref="TrackMarkKind.Manual"/>, la sesión de navegador que hizo falta (valor de
/// <c>--cookies-from-browser</c>); la escucha la usa también.</param>
public sealed record TrackMark(TrackMarkKind Kind, string Detail, string? Source = null, string? CookiesFromBrowser = null);
