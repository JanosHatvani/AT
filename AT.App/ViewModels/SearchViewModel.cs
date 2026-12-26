using System.Collections.ObjectModel;
using System.IO;
using System.Xml.Linq;
using AT.App.Models;
using AT.App.Services;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public enum SearchScope
{
    Everywhere,
    Locators,
    Values,
    Names
}

public sealed class SearchScopeOption
{
    public SearchScope Scope { get; init; }
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}

/// <summary>Egy találat a globális keresésben.</summary>
public sealed class SearchHit
{
    public required string Kind { get; init; }          // "Teszt" / "Makró"
    public required string Name { get; init; }          // a teszt / makró neve
    public required string FileName { get; init; }
    public required string Where { get; init; }         // pl. "Lépés 3: Kattintás → gomb"
    public required string Field { get; init; }         // pl. "Lokátor"
    public required string Snippet { get; init; }       // a találat környezete
    public bool IsTest => Kind == "Teszt";
}

/// <summary>
/// Globális keresés a mentett tesztekben és a makrókban: lépésnevek, lokátorok (elsődleges, tartalék, cél), értékek,
/// megjegyzések, címkék, leírások és változónevek között. A teszt-XML-eket közvetlenül olvassa, így a szerkesztőben
/// nem megnyitott fájlokban is keres. A titkos változók értékeit nem vizsgálja.
/// </summary>
public sealed partial class SearchViewModel : ObservableObject
{
    private readonly ISavedTestsService _savedTestsService;
    private readonly IMacroService _macroService;
    private readonly INavigationService _navigationService;
    private readonly SavedTestsViewModel _savedTestsViewModel;
    private int _searchVersion;

    public string Title => "Keresés";
    public string Description => "Keresés a mentett tesztekben és a makrókban: lépésnevekben, lokátorokban, értékekben, megjegyzésekben és változónevekben.";

    public IReadOnlyList<SearchScopeOption> ScopeOptions { get; } = new[]
    {
        new SearchScopeOption { Scope = SearchScope.Everywhere, Label = "Mindenhol" },
        new SearchScopeOption { Scope = SearchScope.Locators, Label = "Csak lokátorokban" },
        new SearchScopeOption { Scope = SearchScope.Values, Label = "Csak értékekben" },
        new SearchScopeOption { Scope = SearchScope.Names, Label = "Csak nevekben / megjegyzésekben" }
    };

    [ObservableProperty]
    private SearchScopeOption selectedScope;

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    private bool includeTests = true;

    [ObservableProperty]
    private bool includeMacros = true;

    [ObservableProperty]
    private bool isSearching;

    [ObservableProperty]
    private string summaryText = "";

    public ObservableCollection<SearchHit> Hits { get; } = new();

    public bool HasHits => Hits.Count > 0;

    public SearchViewModel(
        ISavedTestsService savedTestsService,
        IMacroService macroService,
        INavigationService navigationService,
        SavedTestsViewModel savedTestsViewModel)
    {
        _savedTestsService = savedTestsService;
        _macroService = macroService;
        _navigationService = navigationService;
        _savedTestsViewModel = savedTestsViewModel;
        selectedScope = ScopeOptions[0];
    }

    partial void OnSearchTextChanged(string value) => _ = RunSearchAsync();
    partial void OnSelectedScopeChanged(SearchScopeOption value) => _ = RunSearchAsync();
    partial void OnIncludeTestsChanged(bool value) => _ = RunSearchAsync();
    partial void OnIncludeMacrosChanged(bool value) => _ = RunSearchAsync();

    [RelayCommand]
    private Task SearchNowAsync() => RunSearchAsync();

    private async Task RunSearchAsync()
    {
        var version = Interlocked.Increment(ref _searchVersion);
        var query = SearchText?.Trim() ?? "";

        if (query.Length < 2)
        {
            Hits.Clear();
            SummaryText = query.Length == 0 ? "" : "Írj be legalább 2 karaktert.";
            OnPropertyChanged(nameof(HasHits));
            return;
        }

        // kis várakozás gépelés közben, hogy ne fusson minden betűnél
        await Task.Delay(250);
        if (version != _searchVersion)
            return;

        IsSearching = true;
        try
        {
            var scope = SelectedScope.Scope;
            var includeTests = IncludeTests;
            var includeMacros = IncludeMacros;
            var testsFolder = _savedTestsService.ResolveFolder();
            var macrosFolder = _macroService.FolderPath;

            var hits = await Task.Run(() =>
            {
                var found = new List<SearchHit>();
                if (includeTests && Directory.Exists(testsFolder))
                {
                    foreach (var file in Directory.EnumerateFiles(testsFolder, "*.xml", SearchOption.TopDirectoryOnly))
                        SearchFile(file, "Teszt", query, scope, found);
                }

                if (includeMacros && Directory.Exists(macrosFolder))
                {
                    foreach (var file in Directory.EnumerateFiles(macrosFolder, "*.xml", SearchOption.TopDirectoryOnly))
                        SearchFile(file, "Makró", query, scope, found);
                }

                return found;
            });

            if (version != _searchVersion)
                return;

            Hits.Clear();
            foreach (var hit in hits.Take(500))
                Hits.Add(hit);

            SummaryText = hits.Count == 0
                ? "Nincs találat."
                : hits.Count > 500 ? $"{hits.Count} találat (az első 500 látszik)" : $"{hits.Count} találat";
            OnPropertyChanged(nameof(HasHits));
        }
        finally
        {
            if (version == _searchVersion)
                IsSearching = false;
        }
    }

    private static void SearchFile(string path, string kind, string query, SearchScope scope, List<SearchHit> found)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(path);
        }
        catch
        {
            return; // nem érvényes XML — kihagyjuk
        }

        var root = doc.Root;
        if (root is null || root.Name.LocalName != "ATTestSuite")
            return;

        var fileName = Path.GetFileName(path);
        var name = (string?)root.Attribute("name") ?? Path.GetFileNameWithoutExtension(path);

        void Add(string where, string field, string? text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return;

            var start = Math.Max(0, index - 30);
            var length = Math.Min(text.Length - start, query.Length + 60);
            var snippet = (start > 0 ? "…" : "") + text.Substring(start, length).Replace('\n', ' ').Replace('\r', ' ')
                          + (start + length < text.Length ? "…" : "");

            found.Add(new SearchHit
            {
                Kind = kind,
                Name = name,
                FileName = fileName,
                Where = where,
                Field = field,
                Snippet = snippet
            });
        }

        var namesOn = scope is SearchScope.Everywhere or SearchScope.Names;
        var locatorsOn = scope is SearchScope.Everywhere or SearchScope.Locators;
        var valuesOn = scope is SearchScope.Everywhere or SearchScope.Values;

        if (namesOn)
        {
            Add("Teszt", "Név", name);
            Add("Teszt", "Leírás", root.Element("Description")?.Value);
            foreach (var variable in root.Element("Variables")?.Elements("Variable") ?? Enumerable.Empty<XElement>())
                Add($"Változó: {(string?)variable.Attribute("name")}", "Változó neve", (string?)variable.Attribute("name"));
        }

        var number = 0;
        foreach (var step in root.Elements("Step"))
        {
            number++;
            var stepName = (string?)step.Attribute("name") ?? "";
            var where = $"Lépés {number}: {stepName}";

            if (namesOn)
            {
                Add(where, "Lépés neve", stepName);
                Add(where, "Címke", (string?)step.Attribute("label"));
                Add(where, "Megjegyzés", step.Element("Note")?.Value);
            }

            if (locatorsOn)
            {
                Add(where, "Lokátor", step.Element("Locator")?.Value);
                Add(where, "Tartalék lokátor", step.Element("FallbackLocator")?.Value);
                Add(where, "Cél lokátor", step.Element("TargetLocator")?.Value);
            }

            if (valuesOn)
                Add(where, "Érték", step.Element("Value")?.Value);
        }
    }

    [RelayCommand]
    private void OpenHit(SearchHit? hit)
    {
        if (hit is null)
            return;

        if (hit.IsTest)
        {
            _savedTestsViewModel.SearchText = hit.Name;
            _navigationService.NavigateTo<SavedTestsViewModel>();
        }
        else
        {
            _navigationService.NavigateTo<MacrosViewModel>();
        }
    }
}
