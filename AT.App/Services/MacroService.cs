using System.IO;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>Egy közös lépéssorozat (makró) a Makrók mappából.</summary>
public sealed record MacroInfo(
    string Name,
    string FilePath,
    AutomationTarget Target,
    DateTime Modified,
    IReadOnlyList<TestStep> Steps);

public sealed class MacroFailedException : Exception
{
    public MacroFailedException(string message) : base(message) { }
}

public interface IMacroService
{
    /// <summary>A makrók mappája (Beállítások; alapértelmezés: a mentett tesztek "Makrók" almappája).</summary>
    string FolderPath { get; }

    Task<(IReadOnlyList<MacroInfo> Macros, IReadOnlyList<string> Problems)> LoadAllAsync();

    /// <summary>Egy mentett tesztet makróvá másol (azonos névvel felülírja a meglévőt).</summary>
    Task ImportAsync(SavedTestInfo test, string macroName);

    bool Exists(string macroName);

    /// <summary>
    /// A makró lépéseinek független, módosítható másolata (új azonosítókkal és címkékkel, ugrások nélkül),
    /// hogy beilleszthetők legyenek a tesztbe. Null, ha nincs ilyen makró ehhez a modulhoz.
    /// </summary>
    Task<IReadOnlyList<TestStep>?> CreateStepCopiesAsync(string macroName, AutomationTarget target, IReadOnlyList<TestStep> existingSteps);

    void Delete(MacroInfo macro);

    /// <summary>Lefuttatja a makrót az adott modul driverével (az execute delegáltakon át). Hibánál MacroFailedException.</summary>
    Task RunAsync(string macroName, AutomationTarget target, TemplateRun template, Func<TestStep, Task> execute, int depth = 0);
}

/// <summary>
/// A makró egy sima teszt-XML (ugyanaz a formátum, mint a mentett teszteké) a "Makrók" almappában.
/// A "Makró futtatása" (RunMacro) lépés a NEVÉVEL hivatkozik rá, és a lépés VÉGREHAJTÁSAKOR olvassa be —
/// így egy makró módosítása minden hivatkozó tesztben azonnal érvényesül.
///
/// A makró lépései sorban futnak (az ugrás-címkék a makróban nem működnek), a teszt változóit
/// ({{név}}) és a beépített helyőrzőket használják. Makró hívhat másik makrót (legfeljebb 5 mélyen).
/// </summary>
public sealed class MacroService : IMacroService
{
    public const string FolderName = "Makrók";
    public const string ActionName = "RunMacro";
    private const int MaxDepth = 5;

    /// <summary>A futtató kód (ViewModel-ek, TestExecutionService) ezt éri el; az App állítja be induláskor.</summary>
    public static IMacroService? Current { get; set; }

    private readonly ISavedTestsService _savedTests;
    private readonly ITestSuiteFileService _fileService;
    private readonly ISettingsService _settingsService;

    public MacroService(ISavedTestsService savedTests, ITestSuiteFileService fileService, ISettingsService settingsService)
    {
        _savedTests = savedTests;
        _fileService = fileService;
        _settingsService = settingsService;
    }

    /// <summary>A Beállításokban megadott makró-mappa; ha üres, a mentett tesztek mappájának "Makrók" almappája.</summary>
    public string FolderPath
    {
        get
        {
            var configured = _settingsService.Current.MacrosFolderPath;
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(_savedTests.ResolveFolder(), FolderName)
                : configured.Trim();
        }
    }

    public async Task<(IReadOnlyList<MacroInfo> Macros, IReadOnlyList<string> Problems)> LoadAllAsync()
    {
        var macros = new List<MacroInfo>();
        var problems = new List<string>();

        if (!Directory.Exists(FolderPath))
            return (macros, problems);

        foreach (var path in Directory.EnumerateFiles(FolderPath, "*.xml", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var file = await _fileService.LoadAnyAsync(path);
                var name = string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(path) : file.Name!.Trim();
                var steps = file.Steps.Select(dto => TestSuiteMapper.ToTestStep(dto, file.Target)).ToList();
                macros.Add(new MacroInfo(name, path, file.Target, File.GetLastWriteTime(path), steps));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                problems.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        return (macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), problems);
    }

    public async Task ImportAsync(SavedTestInfo test, string macroName)
    {
        var name = macroName.Trim();
        Directory.CreateDirectory(FolderPath);
        var path = Path.Combine(FolderPath, ToFileName(name) + ".xml");

        // A makróban nincsenek teszt-változók és kategória: a hívó teszt változóit használja.
        await _fileService.SaveAsync(path, test.Target, test.Steps, name, categoryId: null, description: test.Description, variables: null);
    }

    public async Task<IReadOnlyList<TestStep>?> CreateStepCopiesAsync(string macroName, AutomationTarget target, IReadOnlyList<TestStep> existingSteps)
    {
        var name = macroName.Trim();
        var (macros, _) = await LoadAllAsync();
        var macro = macros.FirstOrDefault(m => m.Target == target && string.Equals(m.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (macro is null)
            return null;

        var all = existingSteps.ToList();
        var copies = new List<TestStep>();
        foreach (var original in macro.Steps)
        {
            var copy = original.CloneWithNewId();
            copy.OnSuccessGoToLabel = null;   // a makró lépései sorban futnak; a régi címkék a tesztben nem érvényesek
            copy.OnFailureGoToLabel = null;
            all.Add(copy);
            copy.Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(all.Take(all.Count - 1).ToList());
            copies.Add(copy);
        }

        return copies;
    }

    public bool Exists(string macroName) => File.Exists(Path.Combine(FolderPath, ToFileName(macroName.Trim()) + ".xml"));

    public void Delete(MacroInfo macro)
    {
        if (File.Exists(macro.FilePath))
            File.Delete(macro.FilePath);
    }

    public async Task RunAsync(string macroName, AutomationTarget target, TemplateRun template, Func<TestStep, Task> execute, int depth = 0)
    {
        if (depth >= MaxDepth)
            throw new MacroFailedException($"A makrók egymásba ágyazása túl mély (legfeljebb {MaxDepth} szint). Körkörös hivatkozás?");

        var name = macroName.Trim();
        var (macros, _) = await LoadAllAsync();
        var macro = macros.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.CurrentCultureIgnoreCase) && m.Target == target);


        if (macro is null)
        {
            var other = macros.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.CurrentCultureIgnoreCase));
            throw new MacroFailedException(other is null
                ? $"A(z) „{name}” makró nem található a Makrók oldalon."
                : $"A(z) „{name}” makró más modulhoz készült, mint ez a teszt.");
        }

        for (var i = 0; i < macro.Steps.Count; i++)
        {
            var step = macro.Steps[i];
            if (step.Skip)
                continue;

            try
            {
                if (step.Action == ActionName)
                {
                    await RunAsync(template.ResolveStep(step).Value ?? "", target, template, execute, depth + 1);
                }
                else
                {
                    var outcome = await StepRetryExecutor.ExecuteWithRetryAsync(
                        () => MacroRunner.ExecuteResolvedAsync(step, template, execute), step.RetryCount);

                    if (!outcome.Succeeded)
                        throw new MacroFailedException(outcome.ErrorMessage ?? "ismeretlen hiba");

                    if (step.DelayAfterSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(step.DelayAfterSeconds));
                }
            }
            catch (MacroFailedException ex) when (step.ContinueOnError)
            {
                _ = ex; // a lépés "folytatás hiba esetén" jelölésű: a makró megy tovább
            }
            catch (MacroFailedException ex)
            {
                throw new MacroFailedException($"Makró „{macro.Name}”, {i + 1}. lépés ({step.Name}): {ex.Message}");
            }
        }
    }

    private static string ToFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "makro" : cleaned;
    }
}

/// <summary>
/// A modulok közös belépési pontja egy lépés végrehajtásához: sima lépésnél a driver, "Makró futtatása"
/// lépésnél a MacroService hívódik. Hibánál kivételt dob, ugyanúgy, mint a driver.
/// </summary>
public static class MacroRunner
{
    /// <summary>Feloldja a lépés helyőrzőit, lefuttatja, majd ha "Érték mentése változóba" lépés volt, a kiolvasott értéket eltárolja a futás változói közé.</summary>
    public static async Task ExecuteResolvedAsync(TestStep step, TemplateRun template, Func<TestStep, Task> execute)
    {
        var resolved = template.ResolveStep(step);
        resolved.CapturedValue = null;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await execute(resolved);
        EnforceMaxDuration(resolved, stopwatch.Elapsed);
        template.CaptureResult(resolved);
    }

    /// <summary>Teljesítménymérés: ha a lépésnek van megadott maximális időtartama, és ezt túllépte, hibát dob.</summary>
    public static void EnforceMaxDuration(TestStep step, TimeSpan elapsed)
    {
        if (step.MaxDurationSeconds > 0 && elapsed.TotalSeconds > step.MaxDurationSeconds)
            throw new InvalidOperationException(
                $"Túl lassú lépés: {elapsed.TotalSeconds:0.00} mp, a megengedett legfeljebb {step.MaxDurationSeconds:0.##} mp.");
    }

    public static Task ExecuteAsync(TestStep step, AutomationTarget target, TemplateRun template, Func<TestStep, Task> execute)
    {
        if (step.Action != MacroService.ActionName)
            return ExecuteResolvedAsync(step, template, execute);

        var macros = MacroService.Current ?? throw new InvalidOperationException("A makró-szolgáltatás nem érhető el.");
        return macros.RunAsync(template.ResolveStep(step).Value ?? "", target, template, execute);
    }

    /// <summary>Mint az ExecuteAsync, de a Desktop/Mobil driverek Task&lt;string?&gt; visszatérési értékéhez (makrónál null).</summary>
    public static async Task<string?> ExecuteWithResultAsync(TestStep step, AutomationTarget target, TemplateRun template, Func<TestStep, Task<string?>> execute)
    {
        if (step.Action != MacroService.ActionName)
        {
            var resolved = template.ResolveStep(step);
            resolved.CapturedValue = null;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = await execute(resolved);
            EnforceMaxDuration(resolved, stopwatch.Elapsed);
            template.CaptureResult(resolved);
            return result;
        }

        await ExecuteAsync(step, target, template, async s => { await execute(s); });
        return null;
    }
}
