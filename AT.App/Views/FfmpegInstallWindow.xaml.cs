using System.ComponentModel;
using System.Windows;
using AT.Infrastructure;

namespace AT.App.Views;

/// <summary>
/// Az ffmpeg letöltését és telepítését végző ablak. Megerősítéssel indul (askFirst), vagy rögtön tölt.
/// DialogResult = true, ha a telepítés sikerült; ilyenkor az <see cref="InstalledPath"/> az ffmpeg.exe útja.
/// </summary>
public partial class FfmpegInstallWindow : Window
{
    private CancellationTokenSource? _cts;
    private bool _running;

    public string? InstalledPath { get; private set; }

    public FfmpegInstallWindow(bool askFirst = true)
    {
        InitializeComponent();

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
            await FfmpegInstaller.InstallAsync(progress, status, _cts.Token);
            _running = false;
            InstalledPath = FfmpegInstaller.InstalledPath;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            _running = false;
        }
        catch (Exception ex)
        {
            _running = false;
            StatusText.Text = "A letöltés nem sikerült.";
            ErrorText.Text = ex.Message + "\n\nEllenőrizd az internetkapcsolatot, vagy töltsd le az ffmpeg.exe-t kézzel, és add meg az útvonalát a Beállításokban.";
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
