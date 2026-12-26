using System.Collections.ObjectModel;
using AT.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AT.App.ViewModels;

/// <summary>Egy elem a kiválasztó ablak listájában.</summary>
public sealed class PickerItem
{
    public required ElementDefinition Definition { get; init; }
    public string Name => Definition.Name;
    public string GroupText => string.IsNullOrEmpty(Definition.Group) ? "(nincs csoport)" : Definition.Group;
    public string LocatorText => $"{Definition.LocatorType}  ·  {Definition.Locator}";
    public string? FallbackText => string.IsNullOrWhiteSpace(Definition.FallbackLocator)
        ? null
        : $"Tartalék: {Definition.FallbackLocatorType}  ·  {Definition.FallbackLocator}";
    public string? Note => string.IsNullOrWhiteSpace(Definition.Note) ? null : Definition.Note;
}

/// <summary>
/// Az Elemtár elem-kiválasztó ablaka a lépésszerkesztőhöz: bal oldalon a csoportfa (a csoportokon végig lehet menni),
/// jobb oldalon a kiválasztott csoport elemei, felül kereső. Több száz elemnél is áttekinthető.
/// </summary>
public sealed partial class ElementPickerViewModel : ObservableObject
{
    private readonly List<ElementDefinition> _all;
    private bool _rebuilding;

    public ObservableCollection<GroupNode> Tree { get; } = new();

    public ObservableCollection<PickerItem> Items { get; } = new();

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    private string selectedGroupPath = "";

    [ObservableProperty]
    private PickerItem? selectedItem;

    [ObservableProperty]
    private string headerText = "";

    public ElementPickerViewModel(IEnumerable<ElementDefinition> elements)
    {
        _all = elements.ToList();
        BuildTree();
        Refresh();
    }

    partial void OnSearchTextChanged(string value) => Refresh();

    private void OnGroupSelected(GroupNode node)
    {
        if (_rebuilding)
            return;

        SelectedGroupPath = node.Path;
        Refresh();
    }

    private void BuildTree()
    {
        _rebuilding = true;
        try
        {
            var root = new GroupNode { Name = "Összes elem", Path = "", Selected = OnGroupSelected, Count = _all.Count, IsExpanded = true, IsSelected = true };
            var nodes = new Dictionary<string, GroupNode>(StringComparer.CurrentCultureIgnoreCase);

            foreach (var path in ElementCatalog.ExpandGroups(_all.Select(e => e.Group)))
            {
                var index = path.LastIndexOf(ElementCatalog.GroupSeparator, StringComparison.Ordinal);
                var name = index < 0 ? path : path[(index + ElementCatalog.GroupSeparator.Length)..];
                var node = new GroupNode { Name = name, Path = path, Selected = OnGroupSelected, IsExpanded = index < 0 };
                node.Count = _all.Count(e => IsInGroup(e.Group, path));
                nodes[path] = node;

                if (index < 0)
                    root.Children.Add(node);
                else if (nodes.TryGetValue(path[..index], out var parent))
                    parent.Children.Add(node);
            }

            Tree.Clear();
            Tree.Add(root);
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private static bool IsInGroup(string group, string path)
        => group.Equals(path, StringComparison.CurrentCultureIgnoreCase)
           || group.StartsWith(path + ElementCatalog.GroupSeparator, StringComparison.CurrentCultureIgnoreCase);

    private void Refresh()
    {
        var text = SearchText?.Trim() ?? "";
        IEnumerable<ElementDefinition> shown = _all;

        if (SelectedGroupPath.Length > 0)
            shown = shown.Where(e => IsInGroup(e.Group, SelectedGroupPath));

        if (text.Length > 0)
        {
            shown = shown.Where(e => e.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                                     || e.Locator.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                                     || (e.Note?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false));
        }

        Items.Clear();
        foreach (var element in shown.OrderBy(e => e.Group, StringComparer.CurrentCultureIgnoreCase)
                                     .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new PickerItem { Definition = element });

        SelectedItem = null;
        HeaderText = (SelectedGroupPath.Length == 0 ? "Összes elem" : SelectedGroupPath) + $" ({Items.Count})";
    }
}
