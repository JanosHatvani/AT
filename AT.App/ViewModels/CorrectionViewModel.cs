using System.Collections.ObjectModel;
using System.IO;
using AT.App.Models;
using AT.App.Services;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy javítandó mező a Tömeges javítás előnézetében (kijelölhető).</summary>
public sealed partial class CorrectionItem : ObservableObject
{
    public required ReplaceChange Change { get; init; }

    public string TestName => Change.TestName;
    public string Where => Change.Where;
    public string Field => Change.Field;
    public string BeforeText => Change.BeforeSnippet;
    public string FileName => Change.FileName;

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private string afterText = "";
}

/// <summary>
/// "Tömeges korrekció": egy lokátor, érték, név vagy megjegyzés módosítása egyszerre több tesztben és makróban.
/// 1. Listázás: megmutatja, hol szerepel a korrigálandó érték (teszt, lépés, mező).
/// 2. Kiválasztás: a találatok egyenként ki-be kapcsolhatók.
/// 3. Korrekció: az új érték megadása után csak a kijelöltek íródnak a fájlokba; az előző állapot a Verziók között megmarad.
/// </summary>
public sealed partial class CorrectionViewModel : ObservableObject
{
    private readonly ISavedTestsService _savedTestsService;
    private readonly IMacroService _macroService;
    private readonly SavedTestsViewModel _savedTestsViewModel;
    private readonly INotificationService _notificationService;

    private string _previewFind = "";
    private CorrectionOptions _previewOptions = new(true, true, true, false, false);

    public string Title => "Tömeges korrekció";
    public string Description => "Egy lokátor, érték, név vagy megjegyzés korrigálása egyszerre több tesztben és makróban. Megadod a korrigálandó értéket és az újat, kilistázod, hol szerepel, kiválasztod a korrigálandó találatokat, majd végrehajtod.";

    [ObservableProperty]
    private string findText = "";

    [ObservableProperty]
    private string replacementText = "";

    [ObservableProperty]
    private bool includeLocators = true;

    [ObservableProperty]
    private bool includeValues = true;

    [ObservableProperty]
    private bool includeNames = true;

    [ObservableProperty]
    private bool wholeFieldOnly;

    [ObservableProperty]
    private bool matchCase;

    [ObservableProperty]
    private bool includeTests = true;

    [ObservableProperty]
    private bool includeMacros = true;

    partial void OnReplacementTextChanged(string value)
    {
        foreach (var item in Items)
            item.AfterText = ComputeAfter(item);
    }

    private string ComputeAfter(CorrectionItem item) => ComputeAfterFor(item.Change, _previewFind, _previewOptions);

    [ObservableProperty]
    private string summaryText = "";

    [ObservableProperty]
    private string selectionText = "";

    [ObservableProperty]
    private bool hasPreview;

    public ObservableCollection<CorrectionItem> Items { get; } = new();

    public CorrectionViewModel(
        ISavedTestsService savedTestsService,
        IMacroService macroService,
        SavedTestsViewModel savedTestsViewModel,
        INotificationService notificationService)
    {
        _savedTestsService = savedTestsService;
        _macroService = macroService;
        _savedTestsViewModel = savedTestsViewModel;
        _notificationService = notificationService;
    }

    private List<string> CollectFiles()
    {
        var files = new List<string>();
        var testsFolder = _savedTestsService.ResolveFolder();
        var macrosFolder = _macroService.FolderPath;

        if (IncludeTests && Directory.Exists(testsFolder))
            files.AddRange(Directory.EnumerateFiles(testsFolder, "*.xml", SearchOption.TopDirectoryOnly));
        if (IncludeMacros && Directory.Exists(macrosFolder))
            files.AddRange(Directory.EnumerateFiles(macrosFolder, "*.xml", SearchOption.TopDirectoryOnly));

        return files;
    }

    private void RefreshSelectionText()
    {
        var selected = Items.Count(i => i.IsSelected);
        SelectionText = $"{selected} / {Items.Count} találat kijelölve";
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private bool CanApply() => Items.Any(i => i.IsSelected);

    [RelayCommand]
    private async Task PreviewAsync()
    {
        var find = FindText ?? "";
        if (find.Trim().Length == 0)
        {
            _notificationService.Show("Add meg a korrigálandó értéket (pl. egy lokátort vagy adatot).", NotificationType.Warning);
            return;
        }

        if (!IncludeLocators && !IncludeValues && !IncludeNames)
        {
            _notificationService.Show("Jelölj ki legalább egy mezőtípust (lokátor, érték, név/megjegyzés).", NotificationType.Warning);
            return;
        }

        var options = new CorrectionOptions(IncludeNames, IncludeLocators, IncludeValues, WholeFieldOnly, MatchCase);

        try
        {
            var files = CollectFiles();
            var changes = await Task.Run(() => FindReplaceEngine.Preview(files, find, ReplacementText ?? "", options));

            foreach (var item in Items)
                item.PropertyChanged -= OnItemChanged;
            Items.Clear();

            foreach (var change in changes)
            {
                var item = new CorrectionItem { Change = change };
                item.AfterText = ComputeAfterFor(change, find, options);
                item.PropertyChanged += OnItemChanged;
                Items.Add(item);
            }

            _previewFind = find;
            _previewOptions = options;
            HasPreview = true;

            var fileCount = changes.Select(c => c.FilePath).Distinct().Count();
            SummaryText = changes.Count == 0
                ? "Nincs találat: az érték nem szerepel korrigálható mezőben. (A lépések címkéje és a változók neve nem korrigálható.)"
                : $"{changes.Count} találat {fileCount} fájlban";
            RefreshSelectionText();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A listázás sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private string ComputeAfterFor(ReplaceChange change, string find, CorrectionOptions options)
    {
        var replacement = ReplacementText ?? "";
        var text = FindReplaceEngine.AfterSnippetFor(change.Before, find, replacement, options);
        return replacement.Length == 0 && text.Length > 0 ? text + "   (az új érték üres: a talált érték törlődik)" : text;
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CorrectionItem.IsSelected))
            RefreshSelectionText();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in Items)
            item.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var item in Items)
            item.IsSelected = false;
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var selected = Items.Where(i => i.IsSelected).Select(i => i.Change).ToList();
        if (selected.Count == 0)
            return;

        var fileCount = selected.Select(c => c.FilePath).Distinct().Count();
        var confirmed = AT.App.Views.ConfirmDialog.Show(
            System.Windows.Application.Current.MainWindow,
            "Korrekció végrehajtása",
            $"{selected.Count} korrekció lesz végrehajtva {fileCount} fájlban.\n\nÚj érték: {(string.IsNullOrEmpty(ReplacementText) ? "(üres: a talált érték törlődik)" : "„" + ReplacementText + "”")}\n\n"
            + "A korrekció előtti állapot a Mentett tesztek › Verziók között megmarad. "
            + "Ha a tesztet közben megnyitva tartod a szerkesztőben, töltsd be újra.",
            confirmButtonText: "Korrekció végrehajtása",
            isDestructive: true);

        if (!confirmed)
            return;

        try
        {
            var find = _previewFind;
            var replacement = ReplacementText ?? "";
            var options = _previewOptions;
            var done = await Task.Run(() => FindReplaceEngine.ApplySelected(selected, find, replacement, options));

            _notificationService.Show($"{done} korrekció elvégezve {fileCount} fájlban.", NotificationType.Success);
            await _savedTestsViewModel.LoadItemsCommand.ExecuteAsync(null);
            await PreviewAsync();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A korrekció sikertelen: {ex.Message}", NotificationType.Error);
        }
    }
}
