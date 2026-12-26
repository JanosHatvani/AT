using System.Collections.ObjectModel;
using System.IO;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>
/// Az Elemtár csoportjainak karbantartása (külön oldal). A csoportok fája a felületek helyét írja le szintenként
/// (pl. Beállítások › Törzsek › Partnerek); az Elemtár oldalon az elemek ezek közül választhatnak.
/// Átnevezéskor az elemek csoportja és a tesztekben lévő hivatkozások is követik a változást.
/// </summary>
public sealed partial class ElementGroupsViewModel : ObservableObject
{
    private readonly IElementCatalogService _service;
    private readonly ISavedTestsService _savedTestsService;
    private readonly IMacroService _macroService;
    private readonly INotificationService _notificationService;
    private bool _rebuilding;

    public string Title => "Elemcsoportok";
    public string Description => "Az Elemtár csoportjai: a felületek helye szintenként (pl. Beállítások › Törzsek › Partnerek, legfeljebb 8 szint). Itt hozod létre a csoportokat; az Elemtár oldalon az elemek ezek közül választanak.";

    public ObservableCollection<GroupNode> Tree { get; } = new();

    [ObservableProperty]
    private string nameText = "";

    [ObservableProperty]
    private string selectedPath = "";

    [ObservableProperty]
    private string selectionInfo = "Nincs kijelölt csoport.";

    public bool HasGroups => Tree.Count > 0;

    public ElementGroupsViewModel(
        IElementCatalogService service,
        ISavedTestsService savedTestsService,
        IMacroService macroService,
        INotificationService notificationService)
    {
        _service = service;
        _savedTestsService = savedTestsService;
        _macroService = macroService;
        _notificationService = notificationService;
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

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            await _service.LoadAsync();
            Rebuild(SelectedPath);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csoportok betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private void OnNodeSelected(GroupNode node)
    {
        if (_rebuilding)
            return;

        SelectedPath = node.Path;
        RefreshInfo();
    }

    private void RefreshInfo()
    {
        if (string.IsNullOrEmpty(SelectedPath))
        {
            SelectionInfo = "Nincs kijelölt csoport. Új főcsoporthoz írd be a nevet, és kattints az „Új főcsoport” gombra.";
            return;
        }

        var count = _service.Entries.Count(e => IsInGroup(e.Group, SelectedPath));
        SelectionInfo = $"Kijelölt csoport: {SelectedPath} — {count} elem (az al-csoportokkal együtt).";
    }

    private static bool IsInGroup(string group, string path)
        => group.Equals(path, StringComparison.CurrentCultureIgnoreCase)
           || group.StartsWith(path + ElementCatalog.GroupSeparator, StringComparison.CurrentCultureIgnoreCase);

    private void Rebuild(string? selectPath)
    {
        _rebuilding = true;
        try
        {
            var expanded = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            CollectExpanded(Tree, expanded);

            Tree.Clear();
            var nodes = new Dictionary<string, GroupNode>(StringComparer.CurrentCultureIgnoreCase);
            var all = ElementCatalog.ExpandGroups(_service.Groups.Concat(_service.Entries.Select(e => e.Group)));
            foreach (var path in all)
            {
                var index = path.LastIndexOf(ElementCatalog.GroupSeparator, StringComparison.Ordinal);
                var name = index < 0 ? path : path[(index + ElementCatalog.GroupSeparator.Length)..];
                var node = new GroupNode { Name = name, Path = path, Selected = OnNodeSelected, IsExpanded = expanded.Contains(path) };
                node.Count = _service.Entries.Count(e => IsInGroup(e.Group, path));
                nodes[path] = node;

                if (index < 0)
                    Tree.Add(node);
                else if (nodes.TryGetValue(path[..index], out var parent))
                    parent.Children.Add(node);
            }

            SelectedPath = selectPath ?? "";
            if (SelectedPath.Length > 0 && nodes.TryGetValue(SelectedPath, out var selected))
            {
                selected.IsSelected = true;
                foreach (var ancestor in Ancestors(SelectedPath).Where(nodes.ContainsKey))
                    nodes[ancestor].IsExpanded = true;
            }
            else
            {
                SelectedPath = "";
            }
        }
        finally
        {
            _rebuilding = false;
        }

        OnPropertyChanged(nameof(HasGroups));
        RefreshInfo();
    }

    private static IEnumerable<string> Ancestors(string path)
    {
        var parts = path.Split('>').Select(s => s.Trim()).ToList();
        for (var i = 1; i < parts.Count; i++)
            yield return string.Join(ElementCatalog.GroupSeparator, parts.Take(i));
    }

    private static void CollectExpanded(IEnumerable<GroupNode> nodes, HashSet<string> into)
    {
        foreach (var node in nodes)
        {
            if (node.IsExpanded)
                into.Add(node.Path);
            CollectExpanded(node.Children, into);
        }
    }

    private bool TryGetName(out string name)
    {
        name = NameText?.Trim() ?? "";
        if (name.Length == 0)
        {
            _notificationService.Show("Írd be a csoport nevét.", NotificationType.Warning);
            return false;
        }

        if (name.Contains('>'))
        {
            _notificationService.Show("A csoport neve nem tartalmazhat „>” jelet. Az al-csoportot az „Új alcsoport” gombbal add hozzá a kijelölt csoporthoz.", NotificationType.Warning);
            return false;
        }

        return true;
    }

    private async Task AddAsync(string path)
    {
        if (ElementCatalog.GroupDepth(path) > ElementCatalog.MaxGroupDepth)
        {
            _notificationService.Show($"A csoportok legfeljebb {ElementCatalog.MaxGroupDepth} szintből állhatnak.", NotificationType.Warning);
            return;
        }

        var existing = ElementCatalog.ExpandGroups(_service.Groups.Concat(_service.Entries.Select(e => e.Group)));
        if (existing.Contains(path, StringComparer.CurrentCultureIgnoreCase))
        {
            _notificationService.Show($"Már van „{path}” nevű csoport.", NotificationType.Warning);
            return;
        }

        try
        {
            await _service.SaveAsync(_service.Entries, _service.Groups.Append(path));
            NameText = "";
            Rebuild(path);
            _notificationService.Show($"Csoport létrehozva: {path}", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csoport mentése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private Task AddTopAsync() => TryGetName(out var name) ? AddAsync(name) : Task.CompletedTask;

    [RelayCommand]
    private Task AddSubAsync()
    {
        if (string.IsNullOrEmpty(SelectedPath))
        {
            _notificationService.Show("Előbb jelöld ki a fában azt a csoportot, amelynek az alcsoportját létrehozod.", NotificationType.Warning);
            return Task.CompletedTask;
        }

        return TryGetName(out var name) ? AddAsync(SelectedPath + ElementCatalog.GroupSeparator + name) : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (string.IsNullOrEmpty(SelectedPath))
        {
            _notificationService.Show("Jelöld ki az átnevezendő csoportot.", NotificationType.Warning);
            return;
        }

        if (!TryGetName(out var name))
            return;

        var oldPath = SelectedPath;
        var index = oldPath.LastIndexOf(ElementCatalog.GroupSeparator, StringComparison.Ordinal);
        var newPath = index < 0 ? name : oldPath[..index] + ElementCatalog.GroupSeparator + name;
        if (string.Equals(oldPath, newPath, StringComparison.CurrentCulture))
            return;

        var existing = ElementCatalog.ExpandGroups(_service.Groups.Concat(_service.Entries.Select(e => e.Group)));
        if (existing.Any(g => string.Equals(g, newPath, StringComparison.CurrentCultureIgnoreCase)
                              && !string.Equals(g, oldPath, StringComparison.CurrentCultureIgnoreCase)))
        {
            _notificationService.Show($"Már van „{newPath}” nevű csoport.", NotificationType.Warning);
            return;
        }

        try
        {
            string Move(string group) => group.Equals(oldPath, StringComparison.CurrentCultureIgnoreCase)
                ? newPath
                : newPath + group[oldPath.Length..];

            var map = new Dictionary<(string Target, string OldFullName), string>();
            var entries = new List<ElementDefinition>();
            foreach (var entry in _service.Entries)
            {
                var copy = entry.Clone();
                if (IsInGroup(entry.Group, oldPath))
                {
                    copy.Group = Move(entry.Group);
                    map[(entry.Target.ToString(), entry.FullName)] = copy.FullName;
                }

                entries.Add(copy);
            }

            var groups = _service.Groups.Select(g => IsInGroup(g, oldPath) ? Move(g) : g).ToList();
            await _service.SaveAsync(entries, groups);

            var updated = 0;
            if (map.Count > 0)
            {
                var files = ReferenceFiles();
                updated = await Task.Run(() => FindReplaceEngine.RenameReferences(files, map));
            }

            NameText = "";
            Rebuild(newPath);
            _notificationService.Show(
                updated > 0 ? $"Csoport átnevezve. {updated} hivatkozás átírva a tesztekben." : "Csoport átnevezve.",
                NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az átnevezés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (string.IsNullOrEmpty(SelectedPath))
        {
            _notificationService.Show("Jelöld ki a törlendő csoportot.", NotificationType.Warning);
            return;
        }

        var path = SelectedPath;
        var count = _service.Entries.Count(e => IsInGroup(e.Group, path));
        if (count > 0)
        {
            _notificationService.Show($"A(z) „{path}” csoport nem törölhető, mert {count} elem tartozik hozzá (az al-csoportjaival együtt). Előbb helyezd át vagy töröld az elemeket az Elemtár oldalon.", NotificationType.Warning);
            return;
        }

        var confirmed = AT.App.Views.ConfirmDialog.Show(
            System.Windows.Application.Current.MainWindow,
            "Csoport törlése",
            $"Biztosan törlöd a(z) „{path}” csoportot és az al-csoportjait? Elem nem tartozik hozzájuk.",
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed)
            return;

        try
        {
            var groups = _service.Groups.Where(g => !IsInGroup(g, path)).ToList();
            await _service.SaveAsync(_service.Entries, groups);
            Rebuild("");
            _notificationService.Show($"Csoport törölve: {path}", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A törlés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }
}
