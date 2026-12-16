using System.IO;
using System.Xml.Serialization;
using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>
/// Egy tesztcsomag (suite): ugyanazon modul több mentett tesztje, megadott sorrendben.
/// A teszteket fájlnév szerint hivatkozza (a mentett-tesztek mappán belül), így a teszt
/// utólagos módosítása a csomagban is azonnal érvényesül.
/// </summary>
public sealed record TestPack(
    string FilePath,
    string Name,
    string? Description,
    AutomationTarget Target,
    string? Browser,
    bool ContinueOnFailure,
    DateTime SavedAtUtc,
    IReadOnlyList<string> TestFiles);

public sealed record TestPackLoadResult(IReadOnlyList<TestPack> Packs, IReadOnlyList<string> Problems);

public interface ITestPackService
{
    /// <summary>A csomagok mappája: a mentett-tesztek mappa "Csomagok" almappája.</summary>
    string ResolveFolder();

    Task<TestPackLoadResult> LoadAllAsync();

    /// <summary>Elmenti a csomagot. Ha existingFilePath meg van adva és a név változott
    /// (más fájlnév), a régi fájlt törli. Visszaadja a mentett csomagot.</summary>
    Task<TestPack> SaveAsync(string? existingFilePath, string name, string? description, AutomationTarget target,
        string? browser, bool continueOnFailure, IEnumerable<string> testFiles);

    Task DeleteAsync(string filePath);
}

[XmlRoot("ATTestPack")]
public sealed class TestPackFile
{
    [XmlAttribute("name")]
    public string? Name { get; set; }

    [XmlAttribute("target")]
    public AutomationTarget Target { get; set; }

    [XmlAttribute("browser")]
    public string? Browser { get; set; }

    [XmlAttribute("continueOnFailure")]
    public bool ContinueOnFailure { get; set; } = true;

    [XmlAttribute("savedAtUtc")]
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;

    [XmlElement("Description")]
    public string? Description { get; set; }

    [XmlElement("Test")]
    public List<TestPackEntry> Tests { get; set; } = new();
}

public sealed class TestPackEntry
{
    [XmlAttribute("file")]
    public string File { get; set; } = "";
}

public sealed class TestPackService : ITestPackService
{
    public const string FolderName = "Csomagok";

    private static readonly XmlSerializer Serializer = new(typeof(TestPackFile));
    private readonly ISavedTestsService _savedTestsService;

    public TestPackService(ISavedTestsService savedTestsService)
    {
        _savedTestsService = savedTestsService;
    }

    public string ResolveFolder() => Path.Combine(_savedTestsService.ResolveFolder(), FolderName);

    public Task<TestPackLoadResult> LoadAllAsync()
    {
        var folder = ResolveFolder();
        var packs = new List<TestPack>();
        var problems = new List<string>();

        if (Directory.Exists(folder))
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var file = Serializer.Deserialize(stream) as TestPackFile
                        ?? throw new InvalidDataException("nem érvényes tesztcsomag.");

                    packs.Add(new TestPack(
                        path,
                        string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(path) : file.Name!,
                        string.IsNullOrWhiteSpace(file.Description) ? null : file.Description,
                        file.Target,
                        file.Browser,
                        file.ContinueOnFailure,
                        file.SavedAtUtc,
                        file.Tests.Select(t => t.File).Where(f => !string.IsNullOrWhiteSpace(f)).ToList()));
                }
                catch (Exception ex)
                {
                    var detail = ex.InnerException is null ? ex.Message : $"{ex.Message} ({ex.InnerException.Message})";
                    problems.Add($"{Path.GetFileName(path)}: {detail}");
                }
            }
        }

        return Task.FromResult(new TestPackLoadResult(packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), problems));
    }

    public Task<TestPack> SaveAsync(string? existingFilePath, string name, string? description, AutomationTarget target,
        string? browser, bool continueOnFailure, IEnumerable<string> testFiles)
    {
        var folder = ResolveFolder();
        Directory.CreateDirectory(folder);

        var fileList = testFiles.ToList();
        var path = Path.Combine(folder, SanitizeFileName(name) + ".xml");

        // Másik csomag ugyanazzal a fájlnévvel: ne írjuk felül.
        if (File.Exists(path) && !string.Equals(path, existingFilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Már létezik \"{Path.GetFileName(path)}\" nevű csomag — adj másik nevet.");

        var normalizedDescription = TestDescriptionLimits.Normalize(description);

        var model = new TestPackFile
        {
            Name = name.Trim(),
            Target = target,
            Browser = target == AutomationTarget.Web ? browser : null,
            ContinueOnFailure = continueOnFailure,
            SavedAtUtc = DateTime.UtcNow,
            Description = normalizedDescription,
            Tests = fileList.Select(f => new TestPackEntry { File = f }).ToList()
        };

        using (var stream = File.Create(path))
            Serializer.Serialize(stream, model);

        // Átnevezés: a régi nevű fájl törlése.
        if (!string.IsNullOrWhiteSpace(existingFilePath)
            && !string.Equals(existingFilePath, path, StringComparison.OrdinalIgnoreCase)
            && File.Exists(existingFilePath))
        {
            File.Delete(existingFilePath);
        }

        return Task.FromResult(new TestPack(path, model.Name, normalizedDescription, target, model.Browser,
            continueOnFailure, model.SavedAtUtc, fileList));
    }

    public Task DeleteAsync(string filePath)
    {
        if (File.Exists(filePath))
            File.Delete(filePath);

        return Task.CompletedTask;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "csomag" : cleaned;
    }
}
