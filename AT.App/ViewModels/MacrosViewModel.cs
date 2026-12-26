using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy makró a Makrók oldal listájában.</summary>
public sealed partial class MacroItem : ObservableObject
{
    public required MacroInfo Info { get; init; }
    public string Name => Info.Name;
    public string StepCountText => $"{Info.Steps.Count} lépés";

    public string ModifiedText => Info.Modified.ToString("yyyy.MM.dd. HH:mm");

    public string TargetLabel => Info.Target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        _ => Info.Target.ToString()
    };

    public string StepsPreview => string.Join("\n", Info.Steps.Select((s, i) => $"{i + 1}. {s.Name}"));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool isExpanded;

    public string ToggleText => IsExpanded ? "Lépések elrejtése ▴" : "Lépések megtekintése ▾";

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>Egy importálható mentett teszt a legördülő listában.</summary>
public sealed class MacroSourceOption
{
    public required SavedTestInfo Test { get; init; }
    public string Label => $"{Test.Name}  ·  {TargetText}  ·  {Test.Steps.Count} lépés";

    private string TargetText => Test.Target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Desktop",
        AutomationTarget.Android => "Mobil",
        _ => Test.Target.ToString()
    };
}

/// <summary>
/// A "Makrók" oldal: közös lépéssorozatok (pl. "Bejelentkezés"), amelyekre a tesztek a "Makró futtatása"
/// lépéssel hivatkoznak. Létrehozás: egy mentett teszt importálása makróként. Módosítás: a makró XML-jét
/// a modul "Betöltés fájlból" gombjával nyisd meg, javítsd, mentsd ugyanoda (vagy importáld újra
/// ugyanazzal a névvel) — a hivatkozó tesztek a következő futáskor már az új változatot használják.
/// </summary>
public sealed partial class MacrosViewModel : ObservableObject
{
    private readonly IMacroService _macroService;
    private readonly ISavedTestsService _savedTestsService;
    private readonly INotificationService _notificationService;

    public string Title => "Makrók";
    public string Description => "Közös lépéssorozatok, amiket több teszt is felhasználhat (pl. Bejelentkezés). A tesztben a „Makró futtatása” lépéssel hivatkozz rájuk — a makró módosítása minden hivatkozó tesztben érvényesül.";

    public ObservableCollection<MacroItem> Macros { get; } = new();

    private List<MacroInfo> _allMacros = new();

    public IReadOnlyList<string> ModuleFilters { get; } = new[] { AllModules, "Web", "Windows desktop", "Mobil (Android)" };
    private const string AllModules = "Minden modul";

    [ObservableProperty]
    private string selectedModuleFilter = AllModules;

    partial void OnSelectedModuleFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        AutomationTarget? target = SelectedModuleFilter switch
        {
            "Web" => AutomationTarget.Web,
            "Windows desktop" => AutomationTarget.Desktop,
            "Mobil (Android)" => AutomationTarget.Android,
            _ => null
        };

        Macros.Clear();
        foreach (var macro in _allMacros.Where(m => target is null || m.Target == target))
            Macros.Add(new MacroItem { Info = macro });

        OnPropertyChanged(nameof(HasMacros));
    }
    public ObservableCollection<MacroSourceOption> SourceTests { get; } = new();

    public string FolderPath => _macroService.FolderPath;
    public bool HasMacros => Macros.Count > 0;
    public bool HasNoSourceTests => SourceTests.Count == 0;

    [ObservableProperty]
    private MacroSourceOption? selectedSource;

    [ObservableProperty]
    private string newMacroName = "";

    [ObservableProperty]
    private string? problemsText;

    partial void OnSelectedSourceChanged(MacroSourceOption? value)
    {
        // Javasolt név: a teszt neve (ha a felhasználó még nem írt be mást).
        if (value is not null && string.IsNullOrWhiteSpace(NewMacroName))
            NewMacroName = value.Test.Name;
    }

    private readonly IDependencyService _dependencyService;

    public MacrosViewModel(IMacroService macroService, ISavedTestsService savedTestsService, INotificationService notificationService, IDependencyService dependencyService)
    {
        _dependencyService = dependencyService;
        _macroService = macroService;
        _savedTestsService = savedTestsService;
        _notificationService = notificationService;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var (macros, problems) = await _macroService.LoadAllAsync();
            _allMacros = macros.ToList();
            ApplyFilter();

            var loaded = await _savedTestsService.LoadAllAsync();
            SourceTests.Clear();
            foreach (var test in loaded.Tests.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
                SourceTests.Add(new MacroSourceOption { Test = test });

            ProblemsText = problems.Count == 0 ? null : "Nem olvasható makró: " + string.Join("; ", problems);
            OnPropertyChanged(nameof(HasMacros));
            OnPropertyChanged(nameof(HasNoSourceTests));
            OnPropertyChanged(nameof(FolderPath));
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A makrók betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (SelectedSource is null)
        {
            _notificationService.Show("Válassz ki egy mentett tesztet, amiből makrót készítesz.", NotificationType.Warning);
            return;
        }

        var name = NewMacroName.Trim();
        if (name.Length == 0)
        {
            _notificationService.Show("Adj nevet a makrónak.", NotificationType.Warning);
            return;
        }


        if (SelectedSource.Test.Steps.Count == 0)
        {
            _notificationService.Show("A kiválasztott tesztnek nincs lépése.", NotificationType.Warning);
            return;
        }

        if (_macroService.Exists(name))
        {
            var overwrite = AT.App.Views.ConfirmDialog.Show(
                Application.Current.MainWindow,
                "Makró felülírása",
                $"Már van „{name}” nevű makró. Felülírod az új tartalommal? A rá hivatkozó tesztek a következő futáskor az új változatot használják.",
                confirmButtonText: "Felülírás",
                isDestructive: false);

            if (!overwrite)
                return;
        }

        try
        {
            await _macroService.ImportAsync(SelectedSource.Test, name);
            _notificationService.Show($"Makró elmentve: {name}", NotificationType.Success);
            NewMacroName = "";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A makró mentése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(MacroItem? item)
    {
        if (item is null)
            return;

        var usage = await _dependencyService.FindMacroUsageAsync(item.Name);

        static string Names(IReadOnlyList<string> names)
            => string.Join("\n", names.Take(8).Select(n => "  • " + n)) + (names.Count > 8 ? $"\n  … és még {names.Count - 8}" : "");

        var message = $"Biztosan törlöd a(z) „{item.Name}” makrót?";
        if (usage.IsUsed)
        {
            if (usage.Tests.Count > 0)
                message += $"\n\nTesztek, amelyek futtatják ({usage.Tests.Count}):\n{Names(usage.Tests)}";
            if (usage.Macros.Count > 0)
                message += $"\n\nMakrók, amelyek futtatják ({usage.Macros.Count}):\n{Names(usage.Macros)}";
            if (usage.Schedules.Count > 0)
                message += $"\n\nÜtemezések, amelyek futtatják ({usage.Schedules.Count}):\n{Names(usage.Schedules)}";
            message += "\n\nEzek a lépések hibásak lesznek, amíg nem javítod őket.";
        }
        else
        {
            message += " Nincs olyan teszt, makró vagy ütemezés, ami hivatkozna rá.";
        }

        var confirmed = AT.App.Views.ConfirmDialog.Show(
            Application.Current.MainWindow,
            usage.IsUsed ? "A makró használatban van" : "Makró törlése",
            message,
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed)
            return;

        try
        {
            _macroService.Delete(item.Info);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A törlés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private void CopyName(MacroItem? item)
    {
        if (item is null)
            return;

        try
        {
            Clipboard.SetText(item.Name);
            _notificationService.Show($"A makró neve a vágólapon: {item.Name} — ezt írd a „Makró futtatása” lépés Érték mezőjébe.", NotificationType.Info);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A vágólap nem érhető el: {ex.Message}", NotificationType.Warning);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        Directory.CreateDirectory(FolderPath);
        Process.Start(new ProcessStartInfo { FileName = FolderPath, UseShellExecute = true });
    }
}
