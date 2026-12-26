using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>Mit tegyen az exportba.</summary>
public sealed record TransferOptions(bool Tests, bool Packs, bool Macros);

public sealed record ExportSummary(int Tests, int Packs, int Macros, int Categories, int SecretsCleared);

public sealed record ImportSummary(
    int Tests, int Packs, int Macros,
    int CategoriesAdded, int CategoriesReused,
    int Renamed, IReadOnlyList<string> Problems);

/// <summary>
/// Mentett tesztek, tesztcsomagok, makrók és a hozzájuk tartozó kategóriák átvitele gépek között
/// egyetlen .atexport fájlban (technikailag zip). Az import MINDIG hozzáad: a meglévő elemeket nem írja felül,
/// az azonos nevűeket "(2)", "(3)" … jelöléssel menti.
/// </summary>
public interface ITransferService
{
    Task<ExportSummary> ExportAsync(string archivePath, TransferOptions options);
    Task<ImportSummary> ImportAsync(string archivePath);
}

public sealed class TransferService : ITransferService
{
    public const string FileExtension = ".atexport";

    private const string ManifestEntry = "manifest.json";
    private const string CategoriesEntry = "categories.json";
    private const string TestsDir = "tests/";
    private const string PacksDir = "packs/";
    private const string MacrosDir = "macros/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly ISavedTestsService _savedTests;
    private readonly ITestPackService _packs;
    private readonly IMacroService _macros;
    private readonly ITestCategoryService _categories;

    public TransferService(ISavedTestsService savedTests, ITestPackService packs, IMacroService macros, ITestCategoryService categories)
    {
        _savedTests = savedTests;
        _packs = packs;
        _macros = macros;
        _categories = categories;
    }

    // ---------------------------------------------------------------- Export

    public async Task<ExportSummary> ExportAsync(string archivePath, TransferOptions options)
    {
        if (File.Exists(archivePath))
            File.Delete(archivePath);

        int tests = 0, packs = 0, macros = 0, secrets = 0;

        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var manifest = new { format = 1, app = "AT Studio", exportedAtUtc = DateTime.UtcNow };
            await WriteJsonAsync(zip, ManifestEntry, manifest);
            await WriteJsonAsync(zip, CategoriesEntry, _categories.Categories.ToList());

            if (options.Tests)
                (tests, secrets) = AddFolder(zip, _savedTests.ResolveFolder(), TestsDir, "ATTestSuite", secrets);

            if (options.Packs)
                (packs, _) = AddFolder(zip, _packs.ResolveFolder(), PacksDir, "ATTestPack", secrets);

            if (options.Macros)
            {
                int cleared;
                (macros, cleared) = AddFolder(zip, _macros.FolderPath, MacrosDir, "ATTestSuite", secrets);
                secrets = cleared;
            }
        }

        return new ExportSummary(tests, packs, macros, _categories.Categories.Count, secrets);
    }

    private static (int Count, int Secrets) AddFolder(ZipArchive zip, string folder, string prefix, string rootName, int secretsSoFar)
    {
        var count = 0;
        var secrets = secretsSoFar;
        if (!Directory.Exists(folder))
            return (0, secrets);

        foreach (var path in Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly))
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(path);
            }
            catch (Exception)
            {
                continue; // nem olvasható / nem XML — kihagyjuk
            }

            if (doc.Root is null || doc.Root.Name.LocalName != rootName)
                continue;

            // A titkos változók értéke a gép Windows-fiókjához kötött titkosítással van mentve,
            // másik gépen nem olvasható — ezért az exportban kiürítjük (az importált tesztben újra meg kell adni).
            foreach (var variable in doc.Descendants("Variable"))
            {
                if (string.Equals((string?)variable.Attribute("secret"), "true", StringComparison.OrdinalIgnoreCase))
                {
                    variable.SetAttributeValue("fixedValue", "");
                    secrets++;
                }
            }

            var entry = zip.CreateEntry(prefix + Path.GetFileName(path), CompressionLevel.Optimal);
            using var stream = entry.Open();
            doc.Save(stream);
            count++;
        }

        return (count, secrets);
    }

    private static async Task WriteJsonAsync<T>(ZipArchive zip, string entryName, T value)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, value, JsonOptions);
    }

    // ---------------------------------------------------------------- Import

    public async Task<ImportSummary> ImportAsync(string archivePath)
    {
        var problems = new List<string>();
        var renamed = 0;

        using var zip = ZipFile.OpenRead(archivePath);

        if (zip.GetEntry(ManifestEntry) is null)
            throw new InvalidDataException("Ez nem AT Studio export fájl (hiányzik a manifest).");

        // ---- 1. Kategóriák: a meglévőkkel összevonjuk (azonos szülő alatt azonos név = ugyanaz), a hiányzókat hozzáadjuk.
        var categoryMap = new Dictionary<string, string>(StringComparer.Ordinal);
        int catAdded = 0, catReused = 0;

        var importedCategories = new List<TestCategory>();
        var catEntry = zip.GetEntry(CategoriesEntry);
        if (catEntry is not null)
        {
            try
            {
                await using var stream = catEntry.Open();
                importedCategories = await JsonSerializer.DeserializeAsync<List<TestCategory>>(stream, JsonOptions) ?? new();
            }
            catch (Exception ex)
            {
                problems.Add($"{CategoriesEntry}: {ex.Message}");
            }
        }

        var byId = importedCategories
            .Where(c => !string.IsNullOrEmpty(c.Id))
            .GroupBy(c => c.Id)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        async Task<string?> ResolveAsync(TestCategory category)
        {
            if (categoryMap.TryGetValue(category.Id, out var done))
                return done;
            if (!resolving.Add(category.Id))
                return null; // ciklus — a szülőt főkategóriának vesszük

            string? newParent = null;
            if (!string.IsNullOrEmpty(category.ParentId) && byId.TryGetValue(category.ParentId, out var parent))
                newParent = await ResolveAsync(parent);

            var existing = _categories.Categories.FirstOrDefault(c =>
                string.Equals(NormalizeId(c.ParentId), NormalizeId(newParent), StringComparison.Ordinal)
                && string.Equals(c.Name?.Trim(), category.Name?.Trim(), StringComparison.CurrentCultureIgnoreCase));

            if (existing is not null)
            {
                categoryMap[category.Id] = existing.Id;
                catReused++;
                return existing.Id;
            }

            var created = new TestCategory
            {
                Name = (category.Name ?? "").Trim(),
                ParentId = newParent,
                AllowedTargets = category.AllowedTargets.Count > 0
                    ? new List<AutomationTarget>(category.AllowedTargets)
                    : new List<AutomationTarget> { AutomationTarget.Web, AutomationTarget.Desktop, AutomationTarget.Android }
            };
            await _categories.AddAsync(created);
            categoryMap[category.Id] = created.Id;
            catAdded++;
            return created.Id;
        }

        foreach (var category in importedCategories)
        {
            if (string.IsNullOrWhiteSpace(category.Name) || string.IsNullOrEmpty(category.Id))
                continue;
            await ResolveAsync(category);
        }

        // ---- 2. Makrók: nevek előre kiosztása (a tesztek és makrók RunMacro lépései ezekre hivatkoznak).
        var macroFolder = _macros.FolderPath;
        var macroEntries = EntriesOf(zip, MacrosDir);
        var usedMacroNames = new HashSet<string>(ExistingNames(macroFolder), StringComparer.CurrentCultureIgnoreCase);
        var usedMacroFiles = new HashSet<string>(ExistingFiles(macroFolder), StringComparer.OrdinalIgnoreCase);
        var macroNameMap = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        var macroPlans = new List<(ZipArchiveEntry Entry, XDocument Doc, string NewName, string NewFile)>();

        foreach (var entry in macroEntries)
        {
            var doc = TryLoad(entry, "ATTestSuite", problems);
            if (doc is null) continue;

            var baseName = ((string?)doc.Root!.Attribute("name"))?.Trim();
            if (string.IsNullOrEmpty(baseName))
                baseName = Path.GetFileNameWithoutExtension(entry.Name);

            var newName = UniqueName(baseName, usedMacroNames);
            if (!string.Equals(newName, baseName, StringComparison.Ordinal)) renamed++;
            var newFile = UniqueFile(SafeFileName(newName), usedMacroFiles);

            macroNameMap[baseName] = newName;
            macroPlans.Add((entry, doc, newName, newFile));
        }

        // ---- 3. Tesztek
        var testsFolder = _savedTests.EnsureFolder();
        var usedTestFiles = new HashSet<string>(ExistingFiles(testsFolder), StringComparer.OrdinalIgnoreCase);
        var usedTestNames = new HashSet<string>(ExistingNames(testsFolder), StringComparer.CurrentCultureIgnoreCase);
        var testFileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int testCount = 0;

        foreach (var entry in EntriesOf(zip, TestsDir))
        {
            var doc = TryLoad(entry, "ATTestSuite", problems);
            if (doc is null) continue;

            var baseFile = Path.GetFileNameWithoutExtension(entry.Name);
            var newFile = UniqueFile(baseFile, usedTestFiles);
            var fileRenamed = !string.Equals(newFile, baseFile, StringComparison.OrdinalIgnoreCase);

            var name = ((string?)doc.Root!.Attribute("name"))?.Trim();
            if (string.IsNullOrEmpty(name)) name = baseFile;
            var newName = UniqueName(name, usedTestNames);
            if (fileRenamed || !string.Equals(newName, name, StringComparison.Ordinal))
            {
                if (!string.Equals(newName, name, StringComparison.Ordinal))
                    doc.Root.SetAttributeValue("name", newName);
                else if (fileRenamed)
                {
                    newName = UniqueName(name + " (2)", usedTestNames);
                    doc.Root.SetAttributeValue("name", newName);
                }
                renamed++;
            }
            else
            {
                usedTestNames.Add(newName);
            }

            RemapCategory(doc.Root, categoryMap);
            RemapMacroRefs(doc, macroNameMap);

            try
            {
                doc.Save(Path.Combine(testsFolder, newFile + ".xml"));
                testFileMap[Path.GetFileName(entry.Name)] = newFile + ".xml";
                testCount++;
            }
            catch (Exception ex)
            {
                problems.Add($"{entry.Name}: {ex.Message}");
            }
        }

        // ---- 4. Makrók mentése
        int macroCount = 0;
        if (macroPlans.Count > 0)
            Directory.CreateDirectory(macroFolder);

        foreach (var plan in macroPlans)
        {
            plan.Doc.Root!.SetAttributeValue("name", plan.NewName);
            RemapCategory(plan.Doc.Root, categoryMap);
            RemapMacroRefs(plan.Doc, macroNameMap);
            try
            {
                plan.Doc.Save(Path.Combine(macroFolder, plan.NewFile + ".xml"));
                macroCount++;
            }
            catch (Exception ex)
            {
                problems.Add($"{plan.Entry.Name}: {ex.Message}");
            }
        }

        // ---- 5. Csomagok: a tesztekre fájlnévvel hivatkoznak, ezeket átírjuk az új fájlnevekre.
        var packsFolder = _packs.ResolveFolder();
        var packEntries = EntriesOf(zip, PacksDir);
        var usedPackFiles = new HashSet<string>(ExistingFiles(packsFolder), StringComparer.OrdinalIgnoreCase);
        var usedPackNames = new HashSet<string>(ExistingNames(packsFolder), StringComparer.CurrentCultureIgnoreCase);
        int packCount = 0;

        foreach (var entry in packEntries)
        {
            var doc = TryLoad(entry, "ATTestPack", problems);
            if (doc is null) continue;

            var baseFile = Path.GetFileNameWithoutExtension(entry.Name);
            var newFile = UniqueFile(baseFile, usedPackFiles);
            var name = ((string?)doc.Root!.Attribute("name"))?.Trim();
            if (string.IsNullOrEmpty(name)) name = baseFile;
            var newName = UniqueName(name, usedPackNames);
            if (!string.Equals(newFile, baseFile, StringComparison.OrdinalIgnoreCase) && string.Equals(newName, name, StringComparison.Ordinal))
            {
                usedPackNames.Remove(newName);
                newName = UniqueName(name + " (2)", usedPackNames);
            }
            if (!string.Equals(newName, name, StringComparison.Ordinal))
            {
                doc.Root.SetAttributeValue("name", newName);
                renamed++;
            }

            foreach (var test in doc.Root.Elements("Test"))
            {
                var file = (string?)test.Attribute("file");
                if (file is not null && testFileMap.TryGetValue(file, out var mapped))
                    test.SetAttributeValue("file", mapped);
            }

            try
            {
                Directory.CreateDirectory(packsFolder);
                doc.Save(Path.Combine(packsFolder, newFile + ".xml"));
                packCount++;
            }
            catch (Exception ex)
            {
                problems.Add($"{entry.Name}: {ex.Message}");
            }
        }

        return new ImportSummary(testCount, packCount, macroCount, catAdded, catReused, renamed, problems);
    }

    // ---------------------------------------------------------------- Segédek

    private static string? NormalizeId(string? id) => string.IsNullOrEmpty(id) ? null : id;

    private static IEnumerable<ZipArchiveEntry> EntriesOf(ZipArchive zip, string prefix)
        => zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                  && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                                  && !string.IsNullOrEmpty(e.Name));

    private static XDocument? TryLoad(ZipArchiveEntry entry, string rootName, List<string> problems)
    {
        try
        {
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            if (doc.Root is null || doc.Root.Name.LocalName != rootName)
            {
                problems.Add($"{entry.Name}: nem megfelelő fájl, kihagyva.");
                return null;
            }
            return doc;
        }
        catch (Exception ex)
        {
            problems.Add($"{entry.Name}: {ex.Message}");
            return null;
        }
    }

    private static void RemapCategory(XElement root, Dictionary<string, string> categoryMap)
    {
        var id = (string?)root.Attribute("categoryId");
        if (string.IsNullOrEmpty(id))
            return;

        if (categoryMap.TryGetValue(id, out var mapped))
            root.SetAttributeValue("categoryId", mapped);
        else
            root.SetAttributeValue("categoryId", null); // ismeretlen kategória — kategória nélkül kerül be
    }

    private static void RemapMacroRefs(XDocument doc, Dictionary<string, string> macroNameMap)
    {
        if (macroNameMap.Count == 0)
            return;

        foreach (var step in doc.Descendants("Step"))
        {
            if (!string.Equals((string?)step.Attribute("action"), MacroService.ActionName, StringComparison.Ordinal))
                continue;

            var value = step.Element("Value");
            var current = value?.Value.Trim();
            if (value is null || current is null)
                continue;

            if (macroNameMap.TryGetValue(current, out var mapped) && !string.Equals(mapped, current, StringComparison.Ordinal))
                value.Value = mapped;
        }
    }

    private static IEnumerable<string> ExistingFiles(string folder)
        => Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly).Select(p => Path.GetFileNameWithoutExtension(p) ?? "")
            : Enumerable.Empty<string>();

    private static IEnumerable<string> ExistingNames(string folder)
    {
        if (!Directory.Exists(folder))
            yield break;

        foreach (var path in Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly))
        {
            string? name = null;
            try { name = (string?)XDocument.Load(path).Root?.Attribute("name"); }
            catch (Exception) { /* sérült fájl — a fájlnevét használjuk */ }
            yield return string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name.Trim();
        }
    }

    /// <summary>Szabad név: ha foglalt, "Név (2)", "Név (3)" … A választott nevet felveszi a használtak közé.</summary>
    private static string UniqueName(string name, HashSet<string> used)
    {
        var candidate = name;
        var n = 2;
        while (used.Contains(candidate))
            candidate = $"{name} ({n++})";
        used.Add(candidate);
        return candidate;
    }

    private static string UniqueFile(string baseFile, HashSet<string> used)
    {
        var candidate = baseFile;
        var n = 2;
        while (used.Contains(candidate))
            candidate = $"{baseFile} ({n++})";
        used.Add(candidate);
        return candidate;
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "makro" : cleaned;
    }
}
