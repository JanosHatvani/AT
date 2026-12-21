using System.Windows;
using AT.Infrastructure;

namespace AT.App.Views;

/// <summary>Az ffmpeg letöltését és telepítését mutató ablak (haladásjelzővel). DialogResult = true, ha sikerült.</summary>
public partial class FfmpegInstallWindow : Window
{
    private CancellationTokenSource? _cts;

    public FfmpegInstallWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        Closing += (_, _) => _cts?.Cancel();
    }

    private async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        ErrorText.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = "Mégse";
        Bar.Value = 0;

        var progress = new Progress<double>(v => Bar.Value = v);
        var status = new Progress<string>(s => StatusText.Text = s);

        try
        {
            await FfmpegInstaller.InstallAsync(progress, status, _cts.Token);
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            // a felhasználó megszakította
        }
        catch (Exception ex)
        {
            StatusText.Text = "A letöltés nem sikerült.";
            ErrorText.Text = ex.Message + "\n\nEllenőrizd az internetkapcsolatot, vagy töltsd le az ffmpeg.exe-t kézzel, és add meg az útvonalát a Beállításokban.";
            ErrorText.Visibility = Visibility.Visible;
            RetryButton.Visibility = Visibility.Visible;
            CloseButton.Content = "Bezárás";
        }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await StartAsync();

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        DialogResult = false;
    }
}
