namespace VinylRipper.Windows.ViewModels;

/// <summary>Lo que muestra el popup de la URL manual mientras baja: qué hace y cuánto lleva (null = sin saberlo).</summary>
public sealed record ManualUrlProgress(string Text, double? Percent);

/// <summary>
/// La descarga que lanza el popup de la URL manual al pulsar Aceptar.
/// </summary>
/// <param name="urls">Las URLs pegadas (una por línea), por orden: se prueban hasta que una funcione.</param>
/// <param name="confirmSession">Pregunta (con el texto dado) si se puede usar la cuenta del usuario; true = sí.</param>
/// <returns>null si ha salido bien; si no, el error, que el popup muestra sin cerrarse.</returns>
public delegate Task<string?> ManualUrlDownload(IReadOnlyList<string> urls, IProgress<ManualUrlProgress> progress,
    Func<string, bool> confirmSession, CancellationToken ct);
