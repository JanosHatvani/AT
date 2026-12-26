using System.IO;
using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>Egy mentett teszt (XML) tartalma a Mentett tesztek nézethez — csak olvasásra.</summary>
public sealed record SavedTestInfo(
    string FilePath,
    string FileName,
    string Name,
    string? Description,
    string? CategoryId,
    AutomationTarget Target,
    DateTime SavedAtUtc,
    IReadOnlyList<TestStep> Steps,
    string? SavedBy = null);

/// <summary>A mappa beolvasásának eredménye: a sikeresen beolvasott tesztek, a nem olvasható
/// fájlok (név + hibaüzenet), és hogy hány .xml fájl volt összesen a mappában.</summary>
public sealed record SavedTestsLoadResult(
    IReadOnlyList<SavedTestInfo> Tests,
    IReadOnlyList<string> Problems,
    int XmlFileCount);

public interface ISavedTestsService
{
    /// <summary>A beállított mentett-tesztek mappa; ha üres, az Asztalon lévő "Test" mappa.</summary>
    string ResolveFolder();

    /// <summary>Mint a ResolveFolder, de létre is hozza a mappát, ha még nem létezik.</summary>
    string EnsureFolder();

    /// <summary>A mappában lévő összes érvényes teszt-XML (a hibás/idegen fájlokat kihagyja),
    /// legutóbb mentett elöl.</summary>
    Task<SavedTestsLoadResult> LoadAllAsync();
}

public sealed class SavedTestsService : ISavedTestsService
{
    public const string DefaultFolderName = "Test";

    private readonly ISettingsService _settingsService;
    private readonly ITestSuiteFileService _fileService;

    public SavedTestsService(ISettingsService settingsService, ITestSuiteFileService fileService)
    {
        _settingsService = settingsService;
        _fileService = fileService;
    }

    public string ResolveFolder()
    {
        var configured = _settingsService.Current.SavedTestsFolderPath;
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            DefaultFolderName);
    }

    public string EnsureFolder()
    {
        var folder = ResolveFolder();
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch
        {
            // Ha a mappa nem hozható létre (pl. nincs jogosultság), a hívó dialógusa a
            // rendszer alapértelmezett helyére esik vissza — nem akadályozzuk a mentést.
        }

        return folder;
    }

    public async Task<SavedTestsLoadResult> LoadAllAsync()
    {
        var folder = ResolveFolder();
        if (!Directory.Exists(folder))
            return new SavedTestsLoadResult(Array.Empty<SavedTestInfo>(), Array.Empty<string>(), 0);

        var result = new List<SavedTestInfo>();
        var problems = new List<string>();
        var files = Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly).ToList();

        foreach (var path in files)
        {
            try
            {
                var file = await _fileService.LoadAnyAsync(path);
                var fileName = Path.GetFileName(path);

                result.Add(new SavedTestInfo(
                    path,
                    fileName,
                    string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(path) : file.Name!,
                    string.IsNullOrWhiteSpace(file.Description) ? null : file.Description,
                    file.CategoryId,
                    file.Target,
                    file.SavedAtUtc,
                    file.Steps.Select(dto => TestSuiteMapper.ToTestStep(dto, file.Target)).ToList(),
                    file.SavedBy));
            }
            catch (Exception ex)
            {
                // Nem AT teszt-XML (vagy sérült fájl) — kihagyjuk, a többi teszt így is látszik,
                // de a hibát jelentjük, hogy a felhasználó lássa, miért hiányzik egy teszt.
                var detail = ex.InnerException is null ? ex.Message : $"{ex.Message} ({ex.InnerException.Message})";
                problems.Add($"{Path.GetFileName(path)}: {detail}");
            }
        }

        return new SavedTestsLoadResult(result.OrderByDescending(t => t.SavedAtUtc).ToList(), problems, files.Count);
    }
}
