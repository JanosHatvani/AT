using System.IO;
using System.Xml.Linq;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>Hol használnak egy tesztet: a csomagok, és a csomagokon keresztül az ütemezések.</summary>
public sealed record TestUsage(IReadOnlyList<string> Packs, IReadOnlyList<string> Schedules)
{
    public bool IsUsed => Packs.Count > 0 || Schedules.Count > 0;
}

/// <summary>Hol használnak egy makrót: tesztek, más makrók és ütemezett feladatok lépései.</summary>
public sealed record MacroUsage(IReadOnlyList<string> Tests, IReadOnlyList<string> Macros, IReadOnlyList<string> Schedules)
{
    public bool IsUsed => Tests.Count > 0 || Macros.Count > 0 || Schedules.Count > 0;
}

/// <summary>
/// Hivatkozások követése a tesztek, csomagok, makrók és ütemezések között — törlés, átnevezés előtti figyelmeztetéshez
/// és a hibás hivatkozások kereséséhez. A csomag a tesztre FÁJLNÉVVEL, a "Makró futtatása" lépés a makróra NÉVVEL hivatkozik.
/// </summary>
public interface IDependencyService
{
    Task<TestUsage> FindTestUsageAsync(string testFileName);

    Task<MacroUsage> FindMacroUsageAsync(string macroName);

    /// <summary>Hibás hivatkozások: hiányzó tesztre mutató csomag-tétel, hiányzó makróra mutató lépés, hiányzó csomagra mutató ütemezés.</summary>
    Task<IReadOnlyList<string>> FindBrokenReferencesAsync();

    /// <summary>Egy teszt átnevezése után a csomagokban átírja a fájlnév-hivatkozást. Visszaadja, hány csomagot módosított.</summary>
    Task<int> UpdatePackReferencesAsync(string oldFileName, string newFileName);

    /// <summary>A lépések között van-e olyan "Makró futtatása", ami a megadott nevű makróra mutat (a {{változós}} neveket kihagyja).</summary>
    bool StepsReferenceMacro(IEnumerable<TestStep> steps, string macroName);
}

public sealed class DependencyService : IDependencyService
{
    private readonly ISavedTestsService _savedTests;
    private readonly ITestPackService _packs;
    private readonly IMacroService _macros;
    private readonly IScheduledTaskService _schedules;

    public DependencyService(ISavedTestsService savedTests, ITestPackService packs, IMacroService macros, IScheduledTaskService schedules)
    {
        _savedTests = savedTests;
        _packs = packs;
        _macros = macros;
        _schedules = schedules;
    }

    public async Task<TestUsage> FindTestUsageAsync(string testFileName)
    {
        var packs = (await _packs.LoadAllAsync()).Packs
            .Where(p => p.TestFiles.Any(f => SameFile(f, testFileName)))
            .ToList();

        var packNames = packs.Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        var packFiles = packs.Select(p => Path.GetFileName(p.FilePath)).ToList();

        var scheduleNames = _schedules.Tasks
            .Where(t => !string.IsNullOrWhiteSpace(t.PackFileName) && packFiles.Any(f => SameFile(f, t.PackFileName!)))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new TestUsage(packNames, scheduleNames);
    }

    public async Task<MacroUsage> FindMacroUsageAsync(string macroName)
    {
        var tests = (await _savedTests.LoadAllAsync()).Tests
            .Where(t => StepsReferenceMacro(t.Steps, macroName))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var macros = (await _macros.LoadAllAsync()).Macros
            .Where(m => !string.Equals(m.Name, macroName, StringComparison.CurrentCultureIgnoreCase)
                        && StepsReferenceMacro(m.Steps, macroName))
            .Select(m => m.Name)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var schedules = _schedules.Tasks
            .Where(t => t.Steps is not null && StepsReferenceMacro(t.Steps, macroName))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new MacroUsage(tests, macros, schedules);
    }

    public async Task<IReadOnlyList<string>> FindBrokenReferencesAsync()
    {
        var problems = new List<string>();

        var tests = (await _savedTests.LoadAllAsync()).Tests;
        var testFiles = new HashSet<string>(tests.Select(t => t.FileName), StringComparer.OrdinalIgnoreCase);
        var packs = (await _packs.LoadAllAsync()).Packs;
        var macros = (await _macros.LoadAllAsync()).Macros;
        var macroNames = new HashSet<string>(macros.Select(m => m.Name), StringComparer.CurrentCultureIgnoreCase);

        foreach (var pack in packs)
        foreach (var file in pack.TestFiles.Where(f => !testFiles.Contains(Path.GetFileName(f))))
            problems.Add($"A(z) „{pack.Name}” csomag olyan tesztre hivatkozik, ami nincs a mappában: {file}");

        foreach (var test in tests)
        foreach (var name in MacroNames(test.Steps).Where(n => !macroNames.Contains(n)))
            problems.Add($"A(z) „{test.Name}” teszt olyan makrót futtat, ami nem létezik: „{name}”");

        foreach (var macro in macros)
        foreach (var name in MacroNames(macro.Steps).Where(n => !macroNames.Contains(n)))
            problems.Add($"A(z) „{macro.Name}” makró olyan makrót futtat, ami nem létezik: „{name}”");

        var packFiles = new HashSet<string>(packs.Select(p => Path.GetFileName(p.FilePath)), StringComparer.OrdinalIgnoreCase);
        foreach (var task in _schedules.Tasks.Where(t => !string.IsNullOrWhiteSpace(t.PackFileName) && !packFiles.Contains(t.PackFileName!)))
            problems.Add($"A(z) „{task.Name}” ütemezés olyan csomagra mutat, ami nem létezik: {task.PackFileName}");

        return problems;
    }

    public async Task<int> UpdatePackReferencesAsync(string oldFileName, string newFileName)
    {
        var updated = 0;
        foreach (var pack in (await _packs.LoadAllAsync()).Packs)
        {
            if (!pack.TestFiles.Any(f => SameFile(f, oldFileName)))
                continue;

            var doc = XDocument.Load(pack.FilePath);
            var changed = false;
            foreach (var entry in doc.Root!.Elements("Test"))
            {
                var file = (string?)entry.Attribute("file");
                if (file is not null && SameFile(file, oldFileName))
                {
                    entry.SetAttributeValue("file", newFileName);
                    changed = true;
                }
            }

            if (changed)
            {
                doc.Save(pack.FilePath);
                updated++;
            }
        }

        return updated;
    }

    public bool StepsReferenceMacro(IEnumerable<TestStep> steps, string macroName)
        => MacroNames(steps).Any(n => string.Equals(n, macroName, StringComparison.CurrentCultureIgnoreCase));

    private static IEnumerable<string> MacroNames(IEnumerable<TestStep> steps)
        => steps
            .Where(s => s.Action == MacroService.ActionName && !string.IsNullOrWhiteSpace(s.Value) && !s.Value!.Trim().Contains("{{"))
            .Select(s => s.Value!.Trim());

    private static bool SameFile(string a, string b)
        => string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
}
