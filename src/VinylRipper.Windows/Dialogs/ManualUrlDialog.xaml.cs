using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VinylRipper.Windows.Controls;
using VinylRipper.Windows.ViewModels;
using VinylRipper.YouTube;

namespace VinylRipper.Windows.Dialogs;

/// <summary>
/// Pide la URL (de cualquier web que sepa bajar yt-dlp) de la que bajar una pista marcada en la última
/// descarga, y la baja sin cerrarse: si sale bien, se cierra; si falla, muestra el error y deja probar otra.
/// Sólo tiene "Aceptar"; para no hacer nada se cierra con la X (o Esc), lo que cancela la descarga en curso.
/// </summary>
public partial class ManualUrlDialog : Window
{
    private readonly ManualUrlDownload _download;
    private CancellationTokenSource? _cts;

    private ManualUrlDialog(string trackName, ManualUrlDownload download)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _download = download;
        TrackText.Text = trackName;
        TrackText.ToolTip = trackName;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                AcceptButton_Click(AcceptButton, new RoutedEventArgs());
            }
        };
        Loaded += (_, _) => UrlBox.Focus();
        Closing += (_, _) => _cts?.Cancel();
    }

    public static void Show(Window owner, string trackName, ManualUrlDownload download) =>
        new ManualUrlDialog(trackName, download) { Owner = owner }.ShowDialog();

    private async void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;
        if (!SourceUrl.TryParseLines(UrlBox.Text, out var urls, out var invalid))
        {
            ShowError(invalid.Count == 0
                ? "Pega la URL (o varias, una por línea)."
                : $"{(invalid.Count == 1 ? "Esta línea no parece" : "Estas líneas no parecen")} una dirección web " +
                  $"(p. ej. https://www.youtube.com/watch?v=… o https://soundcloud.com/…):\n{string.Join("\n", invalid)}");
            return;
        }

        var cts = _cts = new CancellationTokenSource();
        SetDownloading(true);
        string? error;
        try
        {
            var progress = new Progress<ManualUrlProgress>(p =>
            {
                ProgressText.Text = p.Text;
                ProgressBar.IsIndeterminate = p.Percent is null;
                ProgressBar.Value = p.Percent ?? 0;
            });
            error = await _download(urls, progress, ConfirmSession, cts.Token);
        }
        finally
        {
            _cts = null;
            cts.Dispose();
        }

        if (!IsVisible) return; // cerrado con la X mientras bajaba
        if (error is null)
        {
            DialogResult = true;
            return;
        }
        SetDownloading(false);
        ShowError(error);
    }

    /// <summary>Antes de usar la cuenta del usuario, se le pregunta; true si acepta.</summary>
    private bool ConfirmSession(string message) =>
        DarkMessageBox.ShowWithAction(this, "¿Usar tu cuenta?", message, MessageKind.Warning, "Usar mi cuenta");

    private void SetDownloading(bool downloading)
    {
        UrlBox.IsEnabled = !downloading;
        AcceptButton.IsEnabled = !downloading;
        ProgressPanel.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        if (downloading)
        {
            ErrorText.Visibility = Visibility.Collapsed;
            ProgressText.Text = "Preparando…";
            ProgressBar.IsIndeterminate = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        UrlBox.Focus();
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e) => ErrorText.Visibility = Visibility.Collapsed;
}
