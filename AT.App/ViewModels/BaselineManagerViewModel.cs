using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Assertions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy alapkép a listában, az esetleges "aktuális" és "eltérés" képpel együtt.</summary>
public sealed partial class BaselineItem : ObservableObject
{
    public string Name { get; init; } = "";
    public string BaselinePath { get; init; } = "";
    public string? ActualPath { get; init; }
    public string? DiffPath { get; init; }
    public DateTime Modified { get; init; }
    public long SizeBytes { get; init; }

    public bool HasMismatch => ActualPath is not null;
    public string Subtitle => $"{Modified:yyyy.MM.dd. HH:mm} · {SizeBytes / 1024} KB" + (HasMismatch ? " · eltérés van" : "");
}

public sealed partial class BaselineManagerViewModel : ObservableObject
{
    private readonly INotificationService _notificationService;

    public ObservableCollection<BaselineItem> Items { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(BaselineImage), nameof(ActualImage), nameof(DiffImage), nameof(ExtraWidth))]
    [NotifyCanExecuteChangedFor(nameof(AcceptActualCommand), nameof(DeleteCommand), nameof(ReplaceFromFileCommand))]
    private BaselineItem? selected;

    public bool HasSelection => Selected is not null;

    // Az "aktuális" és "eltérés" oszlop csak akkor foglal helyet, ha van eltérés.
    public System.Windows.GridLength ExtraWidth => Selected?.HasMismatch == true
        ? new System.Windows.GridLength(1, System.Windows.GridUnitType.Star)
        : new System.Windows.GridLength(0);
    public bool IsEmpty => Items.Count == 0;
    public string FolderPath => AssertionEngine.BaselineFolder;

    public BitmapSource? BaselineImage => Load(Selected?.BaselinePath);
    public BitmapSource? ActualImage => Load(Selected?.ActualPath);
    public BitmapSource? DiffImage => Load(Selected?.DiffPath);

    public BaselineManagerViewModel(INotificationService notificationService)
    {
        _notificationService = notificationService;
        Refresh();
    }

    [RelayCommand]
    private void Refresh()
    {
        var keepName = Selected?.Name;
        Items.Clear();

        var folder = AssertionEngine.BaselineFolder;
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.EndsWith(".aktuális.png", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".eltérés.png", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = Path.GetFileNameWithoutExtension(file);
                var actual = Path.Combine(folder, name + ".aktuális.png");
                var diff = Path.Combine(folder, name + ".eltérés.png");
                var info = new FileInfo(file);

                Items.Add(new BaselineItem
                {
                    Name = name,
                    BaselinePath = file,
                    ActualPath = File.Exists(actual) ? actual : null,
                    DiffPath = File.Exists(diff) ? diff : null,
                    Modified = info.LastWriteTime,
                    SizeBytes = info.Length
                });
            }
        }

        Selected = Items.FirstOrDefault(i => i.Name == keepName) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(BaselineImage));
        OnPropertyChanged(nameof(ActualImage));
        OnPropertyChanged(nameof(DiffImage));
    }

    // Az utolsó sikertelen futás aktuális képe lesz az új alapkép (szándékos UI-változás után).
    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void AcceptActual()
    {
        if (Selected?.ActualPath is null) return;

        try
        {
            File.Copy(Selected.ActualPath, Selected.BaselinePath, overwrite: true);
            DeleteQuietly(Selected.ActualPath);
            DeleteQuietly(Selected.DiffPath);
            _notificationService.Show($"Az alapkép frissítve: {Selected.Name}", NotificationType.Success);
            Refresh();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az alapkép cseréje sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private bool CanAccept() => Selected?.HasMismatch == true;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ReplaceFromFile()
    {
        if (Selected is null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Új alapkép kiválasztása", Filter = "PNG képek (*.png)|*.png" };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.Copy(dialog.FileName, Selected.BaselinePath, overwrite: true);
            DeleteQuietly(Selected.ActualPath);
            DeleteQuietly(Selected.DiffPath);
            _notificationService.Show($"Az alapkép lecserélve: {Selected.Name}", NotificationType.Success);
            Refresh();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az alapkép cseréje sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (Selected is null) return;

        var confirmed = AT.App.Views.ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Alapkép törlése",
            $"Biztosan törlöd az alapképet: {Selected.Name}? A következő futásnál az aktuális kép lesz az új alapkép.",
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed) return;

        DeleteQuietly(Selected.BaselinePath);
        DeleteQuietly(Selected.ActualPath);
        DeleteQuietly(Selected.DiffPath);
        Refresh();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        Directory.CreateDirectory(FolderPath);
        Process.Start(new ProcessStartInfo { FileName = FolderPath, UseShellExecute = true });
    }

    private static void DeleteQuietly(string? path)
    {
        try { if (path is not null && File.Exists(path)) File.Delete(path); } catch { }
    }

    // OnLoad: a fájl nem marad zárolva, így törölhető/cserélhető a megnyitás után is.
    private static BitmapSource? Load(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
