using System.IO;
using System.Xml.Linq;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public interface IElementCatalogService
{
    /// <summary>Az Elemtár fájlja (elemtar.xml): a Beállításokban megadott mappában, alapból a mentett tesztek "Elemtár" almappájában.</summary>
    string FilePath { get; }

    IReadOnlyList<ElementDefinition> Entries { get; }

    /// <summary>A Beállításokban karbantartott csoportok (teljes útvonalak, pl. "Beállítások > Törzsek"); az elemek csoportjaival együtt alkotják a választható csoportokat.</summary>
    IReadOnlyList<string> Groups { get; }

    /// <summary>Beolvassa a fájlt, és beállítja a futáskor használt Elemtárat (ElementCatalog).</summary>
    Task LoadAsync();

    /// <summary>Elmenti a teljes listát, és frissíti a futáskor használt Elemtárat.</summary>
    /// <param name="groups">A csoportok új listája; null esetén a jelenlegi marad.</param>
    Task SaveAsync(IEnumerable<ElementDefinition> entries, IEnumerable<string>? groups = null);
}

public sealed class ElementCatalogService : IElementCatalogService
{
    public const string FolderName = "Elemtár";
    public const string FileName = "elemtar.xml";

    private readonly ISavedTestsService _savedTests;
    private readonly ISettingsService _settings;

    public ElementCatalogService(ISavedTestsService savedTests, ISettingsService settings)
    {
        _savedTests = savedTests;
        _settings = settings;
    }

    /// <summary>A Beállításokban megadott Elemtár-mappa; ha üres, a mentett tesztek "Elemtár" almappája.</summary>
    public string FilePath
    {
        get
        {
            var configured = _settings.Current.ElementCatalogFolderPath;
            var folder = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(_savedTests.ResolveFolder(), FolderName)
                : configured.Trim();
            return Path.Combine(folder, FileName);
        }
    }

    public IReadOnlyList<ElementDefinition> Entries { get; private set; } = Array.Empty<ElementDefinition>();

    public IReadOnlyList<string> Groups { get; private set; } = Array.Empty<string>();

    public Task LoadAsync()
    {
        var entries = new List<ElementDefinition>();
        var groups = new List<string>();
        try
        {
            if (File.Exists(FilePath))
            {
                var root = XDocument.Load(FilePath).Root;
                foreach (var group in root?.Element("Groups")?.Elements("Group") ?? Enumerable.Empty<XElement>())
                {
                    var path = ElementCatalog.NormalizeGroup((string?)group.Attribute("path"));
                    if (path.Length > 0)
                        groups.Add(path);
                }

                foreach (var element in root?.Elements("Element") ?? Enumerable.Empty<XElement>())
                {
                    var name = ((string?)element.Attribute("name"))?.Trim() ?? "";
                    var locator = element.Element("Locator")?.Value ?? "";
                    if (name.Length == 0 || locator.Length == 0)
                        continue;

                    entries.Add(new ElementDefinition
                    {
                        Name = name,
                        Group = ElementCatalog.NormalizeGroup((string?)element.Attribute("group")),
                        Target = ParseEnum((string?)element.Attribute("target"), AutomationTarget.Web),
                        LocatorType = ParseEnum((string?)element.Attribute("locatorType"), LocatorType.Id),
                        Locator = locator,
                        FallbackLocatorType = ParseEnum((string?)element.Attribute("fallbackLocatorType"), LocatorType.Id),
                        FallbackLocator = NullIfEmpty(element.Element("FallbackLocator")?.Value),
                        Note = NullIfEmpty(element.Element("Note")?.Value)
                    });
                }
            }
        }
        catch
        {
            // sérült fájl: üres Elemtárral indulunk (a fájlt nem írjuk felül, amíg a felhasználó nem ment)
        }

        Apply(entries, groups);
        return Task.CompletedTask;
    }

    public Task SaveAsync(IEnumerable<ElementDefinition> entries, IEnumerable<string>? groups = null)
    {
        var groupList = ElementCatalog.ExpandGroups((groups ?? Groups).Concat(entries.Select(e => e.Group)))
            .Where(g => ElementCatalog.GroupDepth(g) > 0).ToList();
        var list = entries.OrderBy(e => e.Target).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("ElementCatalog",
                new XAttribute("savedAtUtc", DateTime.UtcNow.ToString("o")),
                new XAttribute("savedBy", Environment.MachineName),
                new XElement("Groups", groupList.Select(g => new XElement("Group", new XAttribute("path", g)))),
                list.Select(e => new XElement("Element",
                    new XAttribute("name", e.Name),
                    new XAttribute("group", e.Group ?? ""),
                    new XAttribute("target", e.Target.ToString()),
                    new XAttribute("locatorType", e.LocatorType.ToString()),
                    new XAttribute("fallbackLocatorType", e.FallbackLocatorType.ToString()),
                    new XElement("Locator", e.Locator),
                    new XElement("FallbackLocator", e.FallbackLocator ?? ""),
                    new XElement("Note", e.Note ?? "")))));

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        doc.Save(FilePath);

        Apply(list, groupList);
        return Task.CompletedTask;
    }

    private void Apply(List<ElementDefinition> entries, List<string> groups)
    {
        Entries = entries;
        Groups = groups;
        ElementCatalog.SetEntries(entries);
    }

    private static T ParseEnum<T>(string? text, T fallback) where T : struct
        => Enum.TryParse<T>(text, ignoreCase: true, out var value) ? value : fallback;

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
