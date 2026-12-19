using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using AT.App.Services;
using AT.App.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Súgó: a felhasználói dokumentáció megjelenítése tartalomjegyzékkel és kereséssel.</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    private const string ResourceSuffix = "AT_Studio_Felhasznaloi_Dokumentacio.md";

    private List<HelpSection> _allSections = new();

    public ObservableCollection<HelpSection> Sections { get; } = new();

    /// <summary>A nézet iratkozik fel rá: a dokumentum görget a fejezethez (a külső oldal nem mozdul).</summary>
    public event Action<Block>? ScrollRequested;

    private Dictionary<string, Block> _anchors = new();

    /// <summary>Ha a nézet még nem épült fel, a görgetés ide vár (a nézet betöltéskor kiolvassa).</summary>
    public Block? PendingAnchor { get; private set; }

    public Block? TakePending()
    {
        var b = PendingAnchor;
        PendingAnchor = null;
        return b;
    }

    /// <summary>Fejezetre ugrás szám szerint: "18" vagy "18.7".</summary>
    public void GoToTopic(string topic)
    {
        if (!_anchors.TryGetValue(topic.Trim().TrimEnd('.'), out var block)) return;
        if (!string.IsNullOrEmpty(SearchText)) SearchText = "";
        PendingAnchor = block;
        ScrollRequested?.Invoke(block);
    }

    [ObservableProperty]
    private FlowDocument? document;

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    private HelpSection? selectedSection;

    [ObservableProperty]
    private string statusText = "";

    public HelpViewModel()
    {
        Load();
    }

    private void Load()
    {
        string markdown;
        try { markdown = ReadMarkdown(); }
        catch (Exception ex)
        {
            markdown = "# Súgó\n\nA súgó tartalma nem tölthető be: " + ex.Message;
        }

        var rendered = MarkdownRenderer.Render(markdown);
        Document = rendered.Document;
        _allSections = rendered.Sections;
        _anchors = rendered.Anchors;
        ApplyFilter();
    }

    private static string ReadMarkdown()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase));
        if (name != null)
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        // Tartalék: a kimeneti mappa Help almappája
        var path = Path.Combine(AppContext.BaseDirectory, "Help", ResourceSuffix);
        if (File.Exists(path)) return File.ReadAllText(path);

        throw new FileNotFoundException("A súgó fájlja (" + ResourceSuffix + ") nincs beágyazva az alkalmazásba.");
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var q = (SearchText ?? "").Trim();
        Sections.Clear();
        foreach (var s in _allSections)
        {
            if (q.Length == 0
                || s.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || s.BodyText.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                Sections.Add(s);
        }
        StatusText = q.Length == 0 ? "" : $"{Sections.Count} találat a fejezetekben";
    }

    partial void OnSelectedSectionChanged(HelpSection? value)
    {
        if (value != null) ScrollRequested?.Invoke(value.Anchor);
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void ShowOnboarding() => OnboardingWindow.ShowTour(Application.Current.MainWindow);
}
