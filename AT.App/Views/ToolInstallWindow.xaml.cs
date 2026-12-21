using System.ComponentModel;
using System.Windows;

namespace AT.App.Views;

/// <summary>
/// Általános letöltő/telepítő ablak (az ffmpeg telepítő ablakával azonos megjelenés): opcionális megerősítéssel indul,
/// majd haladásjelzővel futtatja a megadott telepítési műveletet. DialogResult = true, ha a telepítés sikerült.
/// </summary>
public partial class ToolInstallWindow : Window
{
    private readonly Func<IProgress<double>, IProgress<string>, CancellationToken, Task> _install;
    private CancellationTokenSource? _cts;
    private bool _running;

    public ToolInstallWindow(
        string title,
        string heading,
        string description,
        Func<IProgress<double>, IProgress<string>, CancellationToken, Task> install,
        bool askFirst = false)
    {
        InitializeComponent();

        _install = install;
        Title = title;
        TitleText.Text = title;
        HeadingText.Text = heading;
        DescriptionText.Text = description;
        StatusText.Text = heading;

        if (!askFirst)
            Loaded += async (_, _) => await StartAsync();
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e) => await StartAsync();

    private void DeclineButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private async Task StartAsync()
    {
        ConfirmationPanel.Visibility = Visibility.Collapsed;
        ConfirmationButtons.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressButtons.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = "Mégse";
        Bar.Value = 0;

        _cts = new CancellationTokenSource();
        _running = true;

        var progress = new Progress<double>(v => Bar.Value = v);
        var status = new Progress<string>(s => StatusText.Text = s);

        try
        {
            await _install(progress, status, _cts.Token);
            _running = false;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            _running = false;
        }
        catch (Exception ex)
        {
            _running = false;
            StatusText.Text = "A telepítés nem sikerült.";
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            RetryButton.Visibility = Visibility.Visible;
            CancelButton.Content = "Bezárás";
        }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await StartAsync();

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        DialogResult = false;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        DialogResult = false;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_running)
            _cts?.Cancel();
    }
}
