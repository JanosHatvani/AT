using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public sealed class ElementTargetOption
{
    public required AutomationTarget Target { get; init; }
    public required string Label { get; init; }
    public override string ToString() => Label;
}

/// <summary>Egy választható csoport az elem űrlapján ("" = nincs csoport).</summary>
public sealed class GroupChoice
{
    public required string Path { get; init; }
    public required string Label { get; init; }

    public override string ToString() => Label;
}

public sealed class TargetFilterOption
{
    public AutomationTarget? Target { get; init; }
    public required string Label { get; init; }
    public override string ToString() => Label;
}

/// <summary>Egy csoport a bal oldali csoportfában (a szülő csoport számlálója az al-csoportok elemeit is tartalmazza).</summary>
public sealed partial class GroupNode : ObservableObject
{
    public required string Name { get; init; }

    /// <summary>A csoport teljes útvonala (pl. "Beállítások > Törzsek"); az "Összes elem" csomópontnál üres.</summary>
    public required string Path { get; init; }

    public ObservableCollection<GroupNode> Children { get; } = new();

    public Action<GroupNode>? Selected { get; set; }

    [ObservableProperty]
    private int count;

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private bool isSelected;

    public string Header => Count > 0 ? $"{Name} ({Count})" : Name;

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(Header));

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
            Selected?.Invoke(this);
    }
}

/// <summary>Egy elem az Elemtár oldal listájában.</summary>
public sealed partial class ElementItem : ObservableObject
{
    public required ElementDefinition Definition { get; init; }

    public string Name => Definition.Name;
    public string GroupText => string.IsNullOrEmpty(Definition.Group) ? "(nincs csoport)" : Definition.Group;
    public string Reference => ElementCatalog.ToReference(Definition);
    public string Locator => Definition.Locator;
    public LocatorType LocatorType => Definition.LocatorType;
    public string? Note => string.IsNullOrWhiteSpace(Definition.Note) ? null : Definition.Note;
    public bool HasFallback => !string.IsNullOrWhiteSpace(Definition.FallbackLocator);
    public string FallbackText => HasFallback ? $"Tartalék: {Definition.FallbackLocatorType} · {Definition.FallbackLocator}" : "";
    public string FallbackValueText => HasFallback ? $"{Definition.FallbackLocatorType}  ·  {Definition.FallbackLocator}" : "";

    public string TargetLabel => Definition.Target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        _ => Definition.Target.ToString()
    };

    [ObservableProperty]
    private string usageText = "";
}

/// <summary>
/// Az "Elemtár" oldal: elnevezett elemek (lokátorok), amelyekre a tesztek "@Név" alakban hivatkoznak.
/// Ha az oldal megváltozik, a lokátort itt egy helyen kell javítani, és minden hivatkozó teszt követi.
/// Az átnevezés a tesztekben lévő hivatkozásokat is frissíti.
/// </summary>
public sealed partial class ElementCatalogViewModel : ObservableObject
{
    private readonly IElementCatalogService _service;
    private readonly ISavedTestsService _savedTestsService;
    private readonly IMacroService _macroService;
    private readonly INotificationService _notificationService;

    private ElementDefinition? _editing;

    public string Title => "Elemtár";
    public string Description => "Elnevezett elemek (lokátorok). A tesztlépésben a Lokátor mezőbe „@Név” kerül (vagy az Elemtárból választod ki), így ha az oldal változik, a lokátort itt egy helyen javítod, és minden teszt követi.";

    public IReadOnlyList<ElementTargetOption> TargetOptions { get; } = new[]
    {
        new ElementTargetOption { Target = AutomationTarget.Web, Label = "Web" },
        new ElementTargetOption { Target = AutomationTarget.Desktop, Label = "Windows desktop" },
        new ElementTargetOption { Target = AutomationTarget.Android, Label = "Mobil (Android)" }
    };

    public ObservableCollection<ElementItem> Items { get; } = new();

    private readonly List<ElementItem> _allItems = new();
    private bool _rebuilding;

    public IReadOnlyList<TargetFilterOption> FilterOptions { get; } = new[]
    {
        new TargetFilterOption { Target = null, Label = "Minden modul" },
        new TargetFilterOption { Target = AutomationTarget.Web, Label = "Web" },
        new TargetFilterOption { Target = AutomationTarget.Desktop, Label = "Windows desktop" },
        new TargetFilterOption { Target = AutomationTarget.Android, Label = "Mobil (Android)" }
    };

    /// <summary>A bal oldali csoportfa (gyökér: "Összes elem").</summary>
    public ObservableCollection<GroupNode> GroupTree { get; } = new();

    /// <summary>A form csoport-mezőjének listája: a meglévő csoportok (és a köztes szintek) útvonalai.</summary>
    public ObservableCollection<GroupChoice> GroupChoices { get; } = new();

    [ObservableProperty]
    private TargetFilterOption selectedFilter;

    [ObservableProperty]
    private string filterText = "";

    [ObservableProperty]
    private string selectedGroupPath = "";

    [ObservableProperty]
    private string newGroup = "";

    [ObservableProperty]
    private string listTitle = "Elemek";

    public ObservableCollection<LocatorType> AvailableLocatorTypes { get; } = new();

    [ObservableProperty]
    private ElementTargetOption selectedTarget;

    [ObservableProperty]
    private string newName = "";

    [ObservableProperty]
    private LocatorType newLocatorType = LocatorType.Id;

    [ObservableProperty]
    private string newLocator = "";

    [ObservableProperty]
    private LocatorType newFallbackLocatorType = LocatorType.Id;

    [ObservableProperty]
    private string newFallbackLocator = "";

    [ObservableProperty]
    private string newNote = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    private bool isEditing;

    [ObservableProperty]
    private string? problemsText;

    [ObservableProperty]
    private string filePath = "";

    public string FormTitle => IsEditing ? "Elem szerkesztése" : "Új elem";
    public string SaveButtonText => IsEditing ? "Mentés" : "Hozzáadás";
    public bool HasItems => _allItems.Count > 0;

    public ElementCatalogViewModel(
        IElementCatalogService service,
        ISavedTestsService savedTestsService,
        IMacroService macroService,
        INotificationService notificationService)
    {
        _service = service;
        _savedTestsService = savedTestsService;
        _macroService = macroService;
        _notificationService = notificationService;

        selectedTarget = TargetOptions[0];
        selectedFilter = FilterOptions[0];
        FillLocatorTypes();
    }

    partial void OnSelectedTargetChanged(ElementTargetOption value) => FillLocatorTypes();

    // A modulonként támogatott lokátor-típusok (ugyanazok, mint a lépésszerkesztőben).
    private void FillLocatorTypes()
    {
        var types = SelectedTarget.Target switch
        {
            AutomationTarget.Desktop => new[] { LocatorType.Id, LocatorType.Name, LocatorType.ClassName, LocatorType.XPath },
            AutomationTarget.Android => new[] { LocatorType.Id, LocatorType.XPath, LocatorType.ClassName, LocatorType.Name, LocatorType.AccessibilityId },
            _ => Enum.GetValues<LocatorType>().Where(t => t != LocatorType.AccessibilityId).ToArray()
        };

        AvailableLocatorTypes.Clear();
        foreach (var type in types)
            AvailableLocatorTypes.Add(type);

        if (!AvailableLocatorTypes.Contains(NewLocatorType))
            NewLocatorType = AvailableLocatorTypes[0];
        if (!AvailableLocatorTypes.Contains(NewFallbackLocatorType))
            NewFallbackLocatorType = AvailableLocatorTypes[0];
    }

    private List<string> ReferenceFiles()
    {
        var files = new List<string>();
        var tests = _savedTestsService.ResolveFolder();
        var macros = _macroService.FolderPath;
        if (Directory.Exists(tests))
            files.AddRange(Directory.EnumerateFiles(tests, "*.xml", SearchOption.TopDirectoryOnly));
        if (Directory.Exists(macros))
            files.AddRange(Directory.EnumerateFiles(macros, "*.xml", SearchOption.TopDirectoryOnly));
        return files;
    }

    private static string TargetText(AutomationTarget target) => target.ToString();

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            await _service.LoadAsync();
            FilePath = _service.FilePath;

            var files = ReferenceFiles();
            var references = await Task.Run(() => FindReplaceEngine.CollectReferences(files));

            _allItems.Clear();
            foreach (var definition in _service.Entries)
            {
                var item = new ElementItem { Definition = definition };
                var key = (TargetText(definition.Target), ElementCatalog.NormalizeKey(definition.FullName));
                item.UsageText = references.TryGetValue(key, out var users) && users.Count > 0
                    ? $"Használja: {users.Count} teszt/makró"
                    : "Nincs használatban";
                _allItems.Add(item);
            }

            ApplyFilter();

            // Hiányzó elemek: olyan hivatkozás, aminek nincs párja az Elemtárban.
            var known = _service.Entries.Select(e => (TargetText(e.Target), ElementCatalog.NormalizeKey(e.FullName))).ToHashSet();
            var missing = references
                .Where(r => !known.Contains((r.Key.Target, r.Key.Name)))
                .Select(r => $"• @{r.Key.Name} ({r.Key.Target}) — {string.Join(", ", r.Value.Take(5))}{(r.Value.Count > 5 ? "…" : "")}")
                .ToList();
            ProblemsText = missing.Count == 0 ? null : "Hiányzó elemek az Elemtárban (a hivatkozó lépések hibásak lesznek):\n" + string.Join("\n", missing);

        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az Elemtár betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    partial void OnSelectedFilterChanged(TargetFilterOption value) => ApplyFilter();
    partial void OnFilterTextChanged(string value) => ApplyFilter();

    private void OnGroupSelected(GroupNode node)
    {
        if (_rebuilding)
            return;

        SelectedGroupPath = node.Path;
        ApplyFilter(rebuildTree: false);
    }

    // A csoportfa (modul-szűrővel), a lista és a csoport-választó újraépítése.
    private void ApplyFilter(bool rebuildTree = true)
    {
        var target = SelectedFilter.Target;
        var byModule = _allItems.Where(i => target is null || i.Definition.Target == target).ToList();

        if (rebuildTree)
            RebuildTree(byModule);

        var path = SelectedGroupPath ?? "";
        var text = FilterText?.Trim() ?? "";

        IEnumerable<ElementItem> shown = byModule;
        if (path.Length > 0)
        {
            shown = shown.Where(i => i.Definition.Group.Equals(path, StringComparison.CurrentCultureIgnoreCase)
                                     || i.Definition.Group.StartsWith(path + ElementCatalog.GroupSeparator, StringComparison.CurrentCultureIgnoreCase));
        }

        if (text.Length > 0)
        {
            shown = shown.Where(i => i.Definition.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                                     || i.Definition.Locator.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                                     || (i.Definition.Note?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false));
        }

        Items.Clear();
        foreach (var item in shown.OrderBy(i => i.Definition.Group, StringComparer.CurrentCultureIgnoreCase)
                                  .ThenBy(i => i.Definition.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(item);

        ListTitle = path.Length == 0 ? $"Elemek ({Items.Count})" : $"Elemek: {path} ({Items.Count})";
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoMatches));
    }

    public bool HasNoMatches => Items.Count == 0 && _allItems.Count > 0;

    private void RebuildTree(List<ElementItem> items)
    {
        _rebuilding = true;
        try
        {
            var previouslyExpanded = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            CollectExpanded(GroupTree, previouslyExpanded);

            var root = new GroupNode { Name = "Összes elem", Path = "", Selected = OnGroupSelected, Count = items.Count, IsExpanded = true };
            var nodes = new Dictionary<string, GroupNode>(StringComparer.CurrentCultureIgnoreCase);

            // Minden csoport (a Beállításokban karbantartottak is, akkor is, ha üresek), szülő előtt gyerek.
            var allPaths = ElementCatalog.ExpandGroups(_service.Groups.Concat(_allItems.Select(i => i.Definition.Group)));
            foreach (var path in allPaths)
            {
                var index = path.LastIndexOf(ElementCatalog.GroupSeparator, StringComparison.Ordinal);
                var name = index < 0 ? path : path[(index + ElementCatalog.GroupSeparator.Length)..];
                var node = new GroupNode { Name = name, Path = path, Selected = OnGroupSelected, IsExpanded = previouslyExpanded.Contains(path) };
                nodes[path] = node;

                if (index < 0)
                    root.Children.Add(node);
                else if (nodes.TryGetValue(path[..index], out var parentNode))
                    parentNode.Children.Add(node);
            }

            foreach (var item in items)
            {
                foreach (var prefix in Prefixes(item.Definition.Group))
                {
                    if (nodes.TryGetValue(prefix, out var node))
                        node.Count++;
                }
            }

            GroupTree.Clear();
            GroupTree.Add(root);

            // A form csoport-választója: nincs csoport + minden csoport (a Beállításokban karbantartottak és az elemeké).
            GroupChoices.Clear();
            GroupChoices.Add(new GroupChoice { Path = "", Label = "(nincs csoport)" });
            foreach (var path in allPaths)
                GroupChoices.Add(new GroupChoice { Path = path, Label = path });

            // A korábban kijelölt csoport visszajelölése (ha még létezik).
            var selectedPath = SelectedGroupPath ?? "";
            if (selectedPath.Length == 0)
                root.IsSelected = true;
            else if (nodes.TryGetValue(selectedPath, out var selectedNode))
            {
                selectedNode.IsSelected = true;
                ExpandParents(root, selectedNode);
            }
            else
            {
                SelectedGroupPath = "";
                root.IsSelected = true;
            }
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private static IEnumerable<string> Prefixes(string group)
    {
        if (string.IsNullOrEmpty(group))
            yield break;

        var path = "";
        foreach (var segment in group.Split('>').Select(s => s.Trim()))
        {
            path = path.Length == 0 ? segment : path + ElementCatalog.GroupSeparator + segment;
            yield return path;
        }
    }

    private static void CollectExpanded(IEnumerable<GroupNode> nodes, HashSet<string> into)
    {
        foreach (var node in nodes)
        {
            if (node.IsExpanded && node.Path.Length > 0)
                into.Add(node.Path);
            CollectExpanded(node.Children, into);
        }
    }

    private static bool ExpandParents(GroupNode current, GroupNode target)
    {
        if (ReferenceEquals(current, target))
            return true;

        foreach (var child in current.Children)
        {
            if (ExpandParents(child, target))
            {
                current.IsExpanded = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>Új elem a kijelölt csoportba: a csoport-mező előtöltése.</summary>
    [RelayCommand]
    private void NewInSelectedGroup()
    {
        ResetForm();
        NewGroup = SelectedGroupPath ?? "";
    }

    [RelayCommand]
    private void Edit(ElementItem? item)
    {
        if (item is null)
            return;

        var d = item.Definition;
        _editing = d;
        IsEditing = true;
        SelectedTarget = TargetOptions.First(o => o.Target == d.Target);
        NewName = d.Name;
        NewGroup = d.Group;
        NewLocatorType = d.LocatorType;
        NewLocator = d.Locator;
        NewFallbackLocatorType = d.FallbackLocatorType;
        NewFallbackLocator = d.FallbackLocator ?? "";
        NewNote = d.Note ?? "";
    }

    [RelayCommand]
    private void CancelEdit() => ResetForm();

    private void ResetForm()
    {
        _editing = null;
        IsEditing = false;
        NewName = "";
        NewGroup = SelectedGroupPath ?? "";
        NewLocator = "";
        NewFallbackLocator = "";
        NewNote = "";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var name = NewName?.Trim() ?? "";
        if (name.Length == 0)
        {
            _notificationService.Show("Adj nevet az elemnek (pl. Bejelentkezés gomb).", NotificationType.Warning);
            return;
        }

        if (name.StartsWith('@') || name.IndexOfAny(new[] { '{', '}' }) >= 0)
        {
            _notificationService.Show("Az elem neve nem kezdődhet @ jellel és nem tartalmazhat kapcsos zárójelet.", NotificationType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(NewLocator))
        {
            _notificationService.Show("A lokátor megadása kötelező.", NotificationType.Warning);
            return;
        }

        if (name.Contains('>'))
        {
            _notificationService.Show("Az elem neve nem tartalmazhat „>” jelet (az a csoportszintek elválasztója). A csoportot a Csoport mezőben add meg.", NotificationType.Warning);
            return;
        }

        var group = ElementCatalog.NormalizeGroup(NewGroup);
        if (ElementCatalog.GroupDepth(group) > ElementCatalog.MaxGroupDepth)
        {
            _notificationService.Show($"A csoport legfeljebb {ElementCatalog.MaxGroupDepth} szintből állhat.", NotificationType.Warning);
            return;
        }

        var target = SelectedTarget.Target;
        var fullName = group.Length == 0 ? name : group + ElementCatalog.GroupSeparator + name;
        var all = _service.Entries.Select(e => e.Clone()).ToList();

        var duplicate = all.Any(e => e.Target == target
            && ElementCatalog.NormalizeKey(e.FullName) == ElementCatalog.NormalizeKey(fullName)
            && !(_editing is not null && e.Target == _editing.Target && ElementCatalog.NormalizeKey(e.FullName) == ElementCatalog.NormalizeKey(_editing.FullName)));
        if (duplicate)
        {
            _notificationService.Show($"Már van „{fullName}” nevű elem ehhez a modulhoz.", NotificationType.Warning);
            return;
        }

        try
        {
            var renamedFrom = _editing is not null && _editing.Target == target
                                && !string.Equals(_editing.FullName, fullName, StringComparison.CurrentCulture)
                ? _editing.FullName
                : null;

            if (_editing is not null)
            {
                var index = all.FindIndex(e => e.Target == _editing.Target && ElementCatalog.NormalizeKey(e.FullName) == ElementCatalog.NormalizeKey(_editing.FullName));
                if (index >= 0)
                    all.RemoveAt(index);
            }

            all.Add(new ElementDefinition
            {
                Name = name,
                Group = group,
                Target = target,
                LocatorType = NewLocatorType,
                Locator = NewLocator.Trim(),
                FallbackLocatorType = NewFallbackLocatorType,
                FallbackLocator = string.IsNullOrWhiteSpace(NewFallbackLocator) ? null : NewFallbackLocator.Trim(),
                Note = string.IsNullOrWhiteSpace(NewNote) ? null : NewNote.Trim()
            });

            await _service.SaveAsync(all);

            var updated = 0;
            if (renamedFrom is not null)
            {
                var files = ReferenceFiles();
                updated = await Task.Run(() => FindReplaceEngine.RenameReference(files, TargetText(target), renamedFrom, fullName));
            }

            ResetForm();
            await LoadAsync();
            _notificationService.Show(
                updated > 0 ? $"Elem elmentve. {updated} hivatkozás átírva az új névre." : "Elem elmentve.",
                NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az elem mentése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(ElementItem? item)
    {
        if (item is null)
            return;

        try
        {
            var files = ReferenceFiles();
            var references = await Task.Run(() => FindReplaceEngine.CollectReferences(files));
            references.TryGetValue((TargetText(item.Definition.Target), ElementCatalog.NormalizeKey(item.Definition.FullName)), out var users);

            var message = $"Biztosan törlöd a(z) „{item.Definition.FullName}” elemet az Elemtárból?";
            if (users is { Count: > 0 })
                message += $"\n\nHasználja ({users.Count}):\n" + string.Join("\n", users.Take(8).Select(n => "  • " + n))
                           + (users.Count > 8 ? $"\n  … és még {users.Count - 8}" : "")
                           + "\n\nA törlés után ezek a lépések hibásak lesznek, amíg új lokátort nem adsz meg nekik.";

            var confirmed = AT.App.Views.ConfirmDialog.Show(
                Application.Current.MainWindow,
                users is { Count: > 0 } ? "Az elem használatban van" : "Elem törlése",
                message,
                confirmButtonText: "Törlés",
                isDestructive: true);

            if (!confirmed)
                return;

            var remaining = _service.Entries.Where(e => !(e.Target == item.Definition.Target
                && ElementCatalog.NormalizeKey(e.FullName) == ElementCatalog.NormalizeKey(item.Definition.FullName))).ToList();
            await _service.SaveAsync(remaining);

            if (_editing is not null && ReferenceEquals(_editing, item.Definition))
                ResetForm();

            await LoadAsync();
            _notificationService.Show($"Törölve: {item.Definition.FullName}", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A törlés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }
}
