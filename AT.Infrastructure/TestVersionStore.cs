using System.IO;
using System.Xml.Linq;

namespace AT.Infrastructure;

/// <summary>Egy mentett teszt egyik korábbi verziója.</summary>
public sealed record TestVersionInfo(
    string FilePath,
    DateTime SavedAtUtc,
    string? SavedBy,
    string? Name,
    int StepCount);

/// <summary>
/// A tesztek verziózása: minden (kézi) mentés után a teszt-fájl egy másolata bekerül a teszt
/// melletti
///   &lt;tesztmappa&gt;\versions\&lt;tesztnév&gt;\
/// mappába (a tesztmappa az, ahová a teszt mentve van), a mentés idejével és a mentő gép nevével a fájlnévben. Ha a tartalom nem változott az
/// előző verzióhoz képest, nem készül új verzió. Tesztenként legfeljebb <see cref="MaxVersionsPerTest"/>
/// verzió marad meg (a legrégebbiek törlődnek).
/// </summary>
public static class TestVersionStore
{
    public const int MaxVersionsPerTest = 50;
    public const string VersionsFolderName = "versions";

    private static readonly string[] VolatileAttributes = { "savedAtUtc", "savedBy" };

    public static string FolderFor(string testFilePath)
    {
        var full = Path.GetFullPath(testFilePath);
        var testsFolder = Path.GetDirectoryName(full)!;
        var baseName = Sanitize(Path.GetFileNameWithoutExtension(full));
        return Path.Combine(testsFolder, VersionsFolderName, baseName);
    }

    /// <summary>A teszt-fájl jelenlegi állapotát verzióként elmenti (ha eltér a legutóbbi verziótól).</summary>
    public static void Record(string testFilePath)
    {
        if (!File.Exists(testFilePath))
            return;

        var doc = XDocument.Load(testFilePath);
        var root = doc.Root;
        if (root is null)
            return;

        var folder = FolderFor(testFilePath);
        var latest = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.xml").OrderByDescending(Path.GetFileName).FirstOrDefault()
            : null;

        if (latest is not null && SameContent(doc, XDocument.Load(latest)))
            return;

        var savedAt = ParseUtc(root.Attribute("savedAtUtc")?.Value) ?? File.GetLastWriteTimeUtc(testFilePath);
        var savedBy = root.Attribute("savedBy")?.Value;

        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"{savedAt:yyyyMMdd_HHmmssfff}_{Sanitize(string.IsNullOrWhiteSpace(savedBy) ? "ismeretlen" : savedBy)}.xml");
        if (File.Exists(target))
            return;

        File.Copy(testFilePath, target);
        Prune(folder);
    }

    /// <summary>A teszt verziói, a legújabb elöl.</summary>
    public static IReadOnlyList<TestVersionInfo> List(string testFilePath)
    {
        var folder = FolderFor(testFilePath);
        if (!Directory.Exists(folder))
            return Array.Empty<TestVersionInfo>();

        var result = new List<TestVersionInfo>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.xml").OrderByDescending(Path.GetFileName))
        {
            try
            {
                var root = XDocument.Load(path).Root;
                if (root is null)
                    continue;

                result.Add(new TestVersionInfo(
                    path,
                    ParseUtc(root.Attribute("savedAtUtc")?.Value) ?? File.GetLastWriteTimeUtc(path),
                    root.Attribute("savedBy")?.Value,
                    root.Attribute("name")?.Value,
                    root.Elements("Step").Count()));
            }
            catch
            {
                // sérült verziófájl — kihagyjuk
            }
        }

        return result;
    }

    /// <summary>Visszaállítja a tesztet a megadott verzióra. A jelenlegi állapot előtte verzióként megmarad,
    /// a visszaállítás maga is új verzió lesz (a visszaállító gép nevével).</summary>
    public static void Restore(string testFilePath, string versionFilePath)
    {
        Record(testFilePath);

        var doc = XDocument.Load(versionFilePath);
        doc.Root!.SetAttributeValue("savedAtUtc", DateTime.UtcNow.ToString("o"));
        doc.Root.SetAttributeValue("savedBy", Environment.MachineName);
        doc.Save(testFilePath);

        Record(testFilePath);
    }

    /// <summary>Átnevezéskor/áthelyezéskor a verzió-előzményt is átviszi az új útvonalhoz.</summary>
    public static void MoveHistory(string oldTestFilePath, string newTestFilePath)
    {
        var oldFolder = FolderFor(oldTestFilePath);
        var newFolder = FolderFor(newTestFilePath);
        if (string.Equals(oldFolder, newFolder, StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(oldFolder) || Directory.Exists(newFolder))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(newFolder)!);
        Directory.Move(oldFolder, newFolder);
    }

    private static bool SameContent(XDocument a, XDocument b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        return XNode.DeepEquals(x, y);
    }

    private static XElement Normalize(XDocument doc)
    {
        var copy = new XElement(doc.Root!);
        foreach (var name in VolatileAttributes)
            copy.Attribute(name)?.Remove();
        return copy;
    }

    private static void Prune(string folder)
    {
        var old = Directory.EnumerateFiles(folder, "*.xml").OrderByDescending(Path.GetFileName).Skip(MaxVersionsPerTest).ToList();
        foreach (var path in old)
        {
            try { File.Delete(path); } catch { /* nem kritikus */ }
        }
    }

    private static DateTime? ParseUtc(string? text)
        => DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out var value)
            ? (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime())
            : null;

    private static string Sanitize(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(text.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}
