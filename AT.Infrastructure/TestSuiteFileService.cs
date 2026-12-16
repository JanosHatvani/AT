using System.IO;
using System.Xml.Serialization;
using AT.Core.Models;

namespace AT.Infrastructure;

public interface ITestSuiteFileService
{
    /// <param name="categoryId">A teszt-kategória Id-ja (TestCategory.Id) — a fájl gyökér-
    /// elemének attribútumaként mentődik, ugyanúgy mint a name/target.</param>
    /// <param name="description">A teszt leírása (legfeljebb 500 karakter; hosszabb esetén levágja).</param>
    Task SaveAsync(string filePath, AutomationTarget target, IEnumerable<TestStep> steps, string? name = null, string? categoryId = null, string? description = null);

    /// <summary>Betölt egy fájlt, és eldobja, ha az nem a várt modulhoz (expectedTarget) készült.</summary>
    Task<TestSuiteFile> LoadAsync(string filePath, AutomationTarget expectedTarget);

    /// <summary>Betölt egy fájlt modul-ellenőrzés nélkül — a Mentett tesztek nézet használja,
    /// ami minden modul (Web/Desktop/Mobil) tesztjét együtt listázza.</summary>
    Task<TestSuiteFile> LoadAnyAsync(string filePath);
}

public static class TestDescriptionLimits
{
    public const int MaxLength = 500;

    public static string? Normalize(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var trimmed = description.Trim();
        return trimmed.Length > MaxLength ? trimmed[..MaxLength] : trimmed;
    }
}

public sealed class TestSuiteFileService : ITestSuiteFileService
{
    private static readonly XmlSerializer Serializer = new(typeof(TestSuiteFile));

    public Task SaveAsync(string filePath, AutomationTarget target, IEnumerable<TestStep> steps, string? name = null, string? categoryId = null, string? description = null)
    {
        var file = new TestSuiteFile
        {
            Target = target,
            Name = name,
            CategoryId = categoryId,
            Description = TestDescriptionLimits.Normalize(description),
            SavedAtUtc = DateTime.UtcNow,
            Steps = steps.Select(TestSuiteMapper.ToDto).ToList()
        };

        using var stream = File.Create(filePath);
        Serializer.Serialize(stream, file);
        return Task.CompletedTask;
    }

    public Task<TestSuiteFile> LoadAsync(string filePath, AutomationTarget expectedTarget)
    {
        var file = ReadFile(filePath);

        if (file.Target != expectedTarget)
        {
            throw new InvalidOperationException(
                $"Ez a fájl \"{Label(file.Target)}\" modulhoz készült — ide (\"{Label(expectedTarget)}\") nem tölthető be.");
        }

        return Task.FromResult(file);
    }

    public Task<TestSuiteFile> LoadAnyAsync(string filePath) => Task.FromResult(ReadFile(filePath));

    private static TestSuiteFile ReadFile(string filePath)
    {
        using var stream = File.OpenRead(filePath);

        TestSuiteFile file;
        try
        {
            file = Serializer.Deserialize(stream) as TestSuiteFile
                ?? throw new InvalidDataException("A fájl nem érvényes AT teszt-lépéssor.");
        }
        catch (InvalidOperationException ex)
        {
            // Az XmlSerializer ilyen típusú kivételbe csomagolja a formátumhibákat.
            throw new InvalidDataException("A fájl nem érvényes AT teszt-lépéssor (hibás XML formátum).", ex);
        }

        return file;
    }

    private static string Label(AutomationTarget target) => target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        AutomationTarget.Ios => "Mobil (iOS)",
        _ => target.ToString()
    };
}