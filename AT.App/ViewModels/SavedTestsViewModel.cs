using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy lépés a Mentett tesztek nézetben — csak megtekintésre.</summary>
public sealed class SavedStepItem
{
    public required int Number { get; init; }
    public required string Name { get; init; }
    public string? Note { get; init; }
}

/// <summary>Egy mentett teszt kártyája.</summary>
public sealed partial class SavedTestItem : ObservableObject
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string CategoryName { get; init; }
    public required string TargetLabel { get; init; }
    public required string SavedAtText { get; init; }
    public string? SavedBy { get; init; }
    public required IReadOnlyList<SavedStepItem> Steps { get; init; }

    public string StepCountText => $"{Steps.Count} lépés";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool isExpanded;

    // Átnevezés a kártyán belül (lásd SavedTestsViewModel.ConfirmRenameAsync).
    [ObservableProperty]
    private bool isRenaming;

    [ObservableProperty]
    private string newName = "";

    [RelayCommand]
    private void StartRename()
    {
        NewName = Name;
        IsRenaming = true;
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    public string ToggleText => IsExpanded ? "Lépések elrejtése ▴" : "Lépések megtekintése ▾";

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>
/// A "Mentett tesztek" oldal: a beállított (vagy alapértelmezett "Test") mappában lévő
/// teszt-XML-ek listája kártyákként — név, kategória, leírás, és lenyitva a lépések
/// (megjegyzésekkel). Csak megtekintés, szerkesztés nincs.
/// </summary>
public sealed partial class SavedTestsViewModel : ObservableObject
{
    private readonly ISavedTestsService _savedTestsService;
    private readonly ITestCategoryService _categoryService;
    private readonly INotificationService _notificationService;
    private readonly IDependencyService _dependencyService;
    private readonly ITestSuiteFileService _fileService;

    private List<SavedTestItem> _all = new();

    public string Title => "Mentett tesztek";
    public string Description => "A mentési mappában lévő tesztek (XML) — itt csak megnézheted őket. A mappát a Beállításokban módosíthatod.";

    public ObservableCollection<SavedTestItem> Items { get; } = new();

    [ObservableProperty]
    private string folderPath = "";

    [ObservableProperty]
    private string searchText = "";

    // Beolvasási információ: hány XML van a mappában, és melyik nem olvasható (ok-kal).
    [ObservableProperty]
    private string? problemsText;

    [ObservableProperty]
    private string folderSummary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool hasAnyTest;

    public bool IsEmpty => Items.Count == 0;

    public string EmptyText => HasAnyTest
        ? "Nincs a keresésnek megfelelő teszt."
        : "Ebben a mappában még nincs mentett teszt. A Web / Desktop / Mobil oldalon a „Lépéssor mentése” gombbal tudsz menteni.";

    public SavedTestsViewModel(
        ISavedTestsService savedTestsService,
        ITestCategoryService categoryService,
        INotificationService notificationService,
        IDependencyService dependencyService,
        ITestSuiteFileService fileService)
    {
        _fileService = fileService;
        _dependencyService = dependencyService;
        _savedTestsService = savedTestsService;
        _categoryService = categoryService;
        _notificationService = notificationService;

        FolderPath = _savedTestsService.ResolveFolder();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [RelayCommand]
    private async Task LoadItemsAsync()
    {
        try
        {
            FolderPath = _savedTestsService.ResolveFolder();
            var loadResult = await _savedTestsService.LoadAllAsync();
            var tests = loadResult.Tests;

            FolderSummary = $"{loadResult.XmlFileCount} XML fájl a mappában, ebből {tests.Count} teszt beolvasva.";
            ProblemsText = loadResult.Problems.Count == 0
                ? null
                : "Nem olvasható fájlok:\n" + string.Join("\n", loadResult.Problems);

            // A lenyitott kártyák maradjanak lenyitva frissítés után is.
            var expanded = _all.Where(i => i.IsExpanded).Select(i => i.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

            _all = tests.Select(t => ToItem(t, expanded.Contains(t.FilePath))).ToList();
            HasAnyTest = _all.Count > 0;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A mentett tesztek betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    // ---------------- Törlés, átnevezés, hivatkozások ellenőrzése ----------------

    // Hibás hivatkozások a tesztek / csomagok / makrók / ütemezések között (a "Hivatkozások ellenőrzése" gomb eredménye).
    [ObservableProperty]
    private string? referenceProblemsText;

    private static string ListNames(IReadOnlyList<string> names, int max = 8)
        => string.Join("\n", names.Take(max).Select(n => "  • " + n)) + (names.Count > max ? $"\n  … és még {names.Count - max}" : "");

    private static string DescribeUsage(TestUsage usage)
    {
        var text = "";
        if (usage.Packs.Count > 0)
            text += $"\n\nTesztcsomagok, amelyekben szerepel ({usage.Packs.Count}):\n{ListNames(usage.Packs)}";
        if (usage.Schedules.Count > 0)
            text += $"\n\nÜtemezések, amelyek ezeken a csomagokon keresztül futtatják ({usage.Schedules.Count}):\n{ListNames(usage.Schedules)}";
        return text;
    }

    [RelayCommand]
    private async Task DeleteAsync(SavedTestItem? item)
    {
        if (item is null)
            return;

        try
        {
            var usage = await _dependencyService.FindTestUsageAsync(item.FileName);

            var message = $"Biztosan törlöd a(z) „{item.Name}” tesztet?";
            if (usage.IsUsed)
                message += DescribeUsage(usage) + "\n\nA törlés után a csomagokban hibás hivatkozás marad ezekre a tesztekre, amíg ki nem veszed őket.";

            var confirmed = AT.App.Views.ConfirmDialog.Show(
                System.Windows.Application.Current.MainWindow,
                usage.IsUsed ? "A teszt használatban van" : "Teszt törlése",
                message,
                confirmButtonText: "Törlés",
                isDestructive: true);

            if (!confirmed)
                return;

            File.Delete(item.FilePath);
            await LoadItemsAsync();
            _notificationService.Show($"Törölve: {item.Name}", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A törlés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task ShowVersionsAsync(SavedTestItem? item)
    {
        if (item is null)
            return;

        var window = new AT.App.Views.TestVersionsWindow(item.FilePath, item.Name)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        window.ShowDialog();

        if (window.Restored)
        {
            await LoadItemsAsync();
            _notificationService.Show($"Visszaállítva: {item.Name}. Ha a tesztet megnyitottad a szerkesztőben, töltsd be újra.", NotificationType.Success);
        }
    }

    [RelayCommand]
    private async Task ExportTestPlanAsync(SavedTestItem? item)
    {
        if (item is null)
            return;

        var result = await TestPlanExporter.ExportAsync(item.FilePath, item.Name, _fileService);
        if (result is null)
            return;

        _notificationService.Show(result.Message, result.Success ? NotificationType.Success : NotificationType.Error);
    }

    [RelayCommand]
    private async Task ConfirmRenameAsync(SavedTestItem? item)
    {
        if (item is null)
            return;

        var newName = item.NewName?.Trim() ?? "";
        if (newName.Length == 0)
        {
            _notificationService.Show("Add meg a teszt új nevét.", NotificationType.Warning);
            return;
        }

        if (string.Equals(newName, item.Name, StringComparison.Ordinal))
        {
            item.IsRenaming = false;
            return;
        }

        try
        {
            var invalid = Path.GetInvalidFileNameChars();
            var baseName = new string(newName.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
            var oldFileName = item.FileName;
            var newFileName = baseName + ".xml";
            var newPath = Path.Combine(Path.GetDirectoryName(item.FilePath)!, newFileName);

            if (File.Exists(newPath) && !string.Equals(newPath, item.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _notificationService.Show($"Már van „{newFileName}” nevű teszt — adj másik nevet.", NotificationType.Warning);
                return;
            }

            var usage = await _dependencyService.FindTestUsageAsync(oldFileName);
            if (usage.IsUsed)
            {
                var confirmed = AT.App.Views.ConfirmDialog.Show(
                    System.Windows.Application.Current.MainWindow,
                    "A teszt használatban van",
                    $"Átnevezed a(z) „{item.Name}” tesztet erre: „{newName}”." + DescribeUsage(usage)
                    + "\n\nA csomagokban a hivatkozást automatikusan átírom az új fájlnévre. Az ütemezések a csomagokon keresztül követik a változást.",
                    confirmButtonText: "Átnevezés");

                if (!confirmed)
                    return;
            }

            var doc = System.Xml.Linq.XDocument.Load(item.FilePath);
            doc.Root!.SetAttributeValue("name", newName);
            doc.Save(newPath);

            if (!string.Equals(newPath, item.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(item.FilePath);
                try { TestVersionStore.MoveHistory(item.FilePath, newPath); } catch { /* a verzió-előzmény átvitele nem kritikus */ }
            }

            var updatedPacks = 0;
            if (!string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                updatedPacks = await _dependencyService.UpdatePackReferencesAsync(oldFileName, newFileName);

            await LoadItemsAsync();
            _notificationService.Show(
                updatedPacks > 0 ? $"Átnevezve. {updatedPacks} csomag hivatkozása frissítve." : "Átnevezve.",
                NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az átnevezés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task CheckReferencesAsync()
    {
        try
        {
            var problems = await _dependencyService.FindBrokenReferencesAsync();
            ReferenceProblemsText = problems.Count == 0
                ? null
                : "Hibás hivatkozások:\n" + string.Join("\n", problems.Select(p => "• " + p));

            _notificationService.Show(
                problems.Count == 0 ? "Nincs hibás hivatkozás a tesztek, csomagok, makrók és ütemezések között." : $"{problems.Count} hibás hivatkozás található.",
                problems.Count == 0 ? NotificationType.Success : NotificationType.Warning);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A hivatkozások ellenőrzése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            var folder = _savedTestsService.EnsureFolder();
            if (Directory.Exists(folder))
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A mappa megnyitása sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private void ApplyFilter()
    {
        var query = SearchText?.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _all
            : _all.Where(i =>
                i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                i.CategoryName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                (i.Description?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();

        Items.Clear();
        foreach (var item in filtered)
            Items.Add(item);

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private SavedTestItem ToItem(SavedTestInfo info, bool expanded)
    {
        var category = string.IsNullOrWhiteSpace(info.CategoryId)
            ? null
            : _categoryService.Categories.FirstOrDefault(c => c.Id == info.CategoryId)?.DisplayName;

        var steps = info.Steps.Select((s, index) => new SavedStepItem
        {
            Number = index + 1,
            Name = s.Name,
            Note = string.IsNullOrWhiteSpace(s.Note) ? null : s.Note
        }).ToList();

        return new SavedTestItem
        {
            FileName = info.FileName,
            FilePath = info.FilePath,
            Name = info.Name,
            Description = info.Description,
            CategoryName = category ?? "Nincs kategória",
            TargetLabel = info.Target switch
            {
                AutomationTarget.Web => "Web",
                AutomationTarget.Desktop => "Windows desktop",
                AutomationTarget.Android => "Mobil (Android)",
                AutomationTarget.Ios => "Mobil (iOS)",
                _ => info.Target.ToString()
            },
            SavedAtText = info.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm")
                + (string.IsNullOrWhiteSpace(info.SavedBy) ? "" : $" · {info.SavedBy}"),
            SavedBy = info.SavedBy,
            Steps = steps,
            IsExpanded = expanded
        };
    }
}
