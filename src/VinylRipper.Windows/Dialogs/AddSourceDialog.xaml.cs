using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VinylRipper.Windows.Controls;

namespace VinylRipper.Windows.Dialogs;

/// <summary>
/// Pide la URL de un sello o de una lista de Discogs y la comprueba sin cerrarse: <c>add</c> devuelve null
/// si la ha añadido (y el popup se cierra) o el error que mostrar para probar con otra.
/// </summary>
public partial class AddSourceDialog : Window
{
    private readonly Func<string, CancellationToken, Task<string?>> _add;
    private CancellationTokenSource? _cts;

    private AddSourceDialog(string title, string hint, Func<string, CancellationToken, Task<string?>> add)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Title = title;
        HintText.Text = hint;
        _add = add;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => UrlBox.Focus();
        Closing += (_, _) => _cts?.Cancel();
    }

    public static void Show(Window owner, string title, string hint, Func<string, CancellationToken, Task<string?>> add) =>
        new AddSourceDialog(title, hint, add) { Owner = owner }.ShowDialog();

    private async void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        string? error;
        try
        {
            error = await _add(UrlBox.Text, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _cts = null;
            cts.Dispose();
        }

        if (!IsVisible) return; // cerrado con la X mientras consultaba
        if (error is null)
        {
            DialogResult = true;
            return;
        }
        SetBusy(false);
        ErrorText.Text = error;
        ErrorText.Visibility = Visibility.Visible;
        UrlBox.Focus();
        UrlBox.SelectAll();
    }

    private void SetBusy(bool busy)
    {
        UrlBox.IsEnabled = !busy;
        AcceptButton.IsEnabled = !busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) ErrorText.Visibility = Visibility.Collapsed;
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e) => ErrorText.Visibility = Visibility.Collapsed;
}
