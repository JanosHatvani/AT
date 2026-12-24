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
    public required IReadOnlyList<SavedStepItem> Steps { get; init; }

    public string StepCountText => $"{Steps.Count} lépés";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool isExpanded;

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
        INotificationService notificationService)
    {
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
            SavedAtText = info.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm"),
            Steps = steps,
            IsExpanded = expanded
        };
    }
}
