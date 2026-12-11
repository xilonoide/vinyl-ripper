using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using VinylRipper.Windows.Dialogs;
using VinylRipper.YouTube;

namespace VinylRipper.Windows.ViewModels;

/// <summary>
/// Actualización de yt-dlp al abrir la aplicación: la comprobación se hace mientras se ve la pantalla de
/// inicio (<see cref="App"/>) y, si hay versión nueva, aquí se pregunta y se descarga en segundo plano.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Actualización de yt-dlp en curso: una descarga que empiece mientras tanto la espera.</summary>
    private Task? _ytDlpUpdate;

    /// <summary>Progreso de la actualización de yt-dlp, abajo; null si no hay ninguna.</summary>
    [ObservableProperty] private string? _updateText;

    public async Task OfferYtDlpUpdateAsync(YtDlpUpdate update)
    {
        var message = $"Hay una versión nueva de yt-dlp: la {update.Latest} (tienes la {update.Installed}).\n\n" +
                      "YouTube cambia a menudo y las versiones antiguas dejan de poder bajar algunas pistas. " +
                      "Se descarga en segundo plano (unos 18 MB) y puedes seguir usando la aplicación.";
        if (AskAction?.Invoke("Actualizar yt-dlp", message, MessageKind.Info, "Actualizar") != true) return;

        UpdateText = "Actualizando yt-dlp…";
        var task = new YtDlpInstaller(_http, _services.Locator).InstallAsync(new Progress<DownloadProgress>(p =>
            UpdateText = p.Percent is { } percent ? $"Actualizando yt-dlp a la {update.Latest}… {percent:0} %" : "Actualizando yt-dlp…"));
        _ytDlpUpdate = task;
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            ShowMessage?.Invoke("Actualizar yt-dlp", $"No se pudo actualizar yt-dlp: {ex.Message}\n\n" +
                "Se sigue usando la versión que tenías. Puedes volver a probar en ⚙ → Herramientas.", MessageKind.Warning);
        }
        finally
        {
            UpdateText = null;
        }
    }
}
