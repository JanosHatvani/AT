using System.IO;
using AT.App.Models;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public enum RerunMode
{
    /// <summary>A teljes teszt újra az elejétől.</summary>
    WholeTest,

    /// <summary>A hibás lépéstől a teszt végéig (a hibás lépés előtti indító lépéssel).</summary>
    FromFailedStep,

    /// <summary>Csak a hibás lépés (a hibás lépés előtti indító lépéssel).</summary>
    OnlyFailedStep
}

public sealed record RerunResult(bool Started, string? ErrorMessage, TestRunRecord? Record);

public interface IStepRerunService
{
    /// <summary>Egy korábbi futás újrafuttatása a Mentett tesztek közül előkeresett eredeti lépésekkel.</summary>
    Task<RerunResult> RerunAsync(TestRunRecord record, RerunMode mode);
}

/// <summary>
/// Az Előzmények nézet "Újrafuttatás" gombjai. Az előzmény-rekord csak a lépések nevét tárolja,
/// ezért az eredeti lépéseket a Mentett tesztekből keressük elő (név + modul alapján), és
/// ellenőrizzük, hogy a teszt azóta nem változott-e (lépésszám, a hibás lépés neve).
///
/// Részleges futásnál (hibás lépéstől / csak a hibás lépés) az új futás elé bekerül az utolsó
/// "indító" lépés a hibás lépés előttről (Web: Navigate, Desktop/Mobil: LaunchApp/AttachToWindow),
/// hogy a driver a megfelelő oldalon/alkalmazásban álljon. A korábbi lépések által beállított
/// állapotot (kitöltött űrlap, bejelentkezés) ez NEM állítja vissza — ahhoz a teljes teszt kell,
/// vagy a böngésző/alkalmazás még nyitva van az előző futásból.
/// </summary>
public sealed class StepRerunService : IStepRerunService
{
    private readonly ISavedTestsService _savedTests;
    private readonly ITestSuiteFileService _fileService;
    private readonly ITestExecutionService _executionService;

    public StepRerunService(
        ISavedTestsService savedTests,
        ITestSuiteFileService fileService,
        ITestExecutionService executionService)
    {
        _savedTests = savedTests;
        _fileService = fileService;
        _executionService = executionService;
    }

    public async Task<RerunResult> RerunAsync(TestRunRecord record, RerunMode mode)
    {
        var loaded = await _savedTests.LoadAllAsync();
        var test = loaded.Tests.FirstOrDefault(t =>
            t.Target == record.Target && string.Equals(t.Name, record.TestName, StringComparison.OrdinalIgnoreCase));

        if (test is null)
            return new RerunResult(false, $"A(z) „{record.TestName}” teszt nem található a Mentett tesztek között (törölték vagy átnevezték).", null);

        var steps = test.Steps;
        var failedIndex = -1;

        if (mode != RerunMode.WholeTest)
        {
            failedIndex = record.StepResults.ToList().FindIndex(s => s.Status == TestStatus.Failed);
            if (failedIndex < 0)
                return new RerunResult(false, "Ebben a futásban nincs hibás lépés.", null);

            if (failedIndex >= steps.Count || !string.Equals(steps[failedIndex].Name, record.StepResults[failedIndex].StepName, StringComparison.Ordinal))
                return new RerunResult(false, "A teszt a futás óta módosult (a hibás lépés már nem ott van), ezért részleges újrafuttatás nem lehetséges. Futtasd a teljes tesztet.", null);
        }

        var runSteps = BuildSteps(record.Target, steps, failedIndex, mode);
        var suffix = mode switch
        {
            RerunMode.FromFailedStep => $" (újra a(z) {failedIndex + 1}. lépéstől)",
            RerunMode.OnlyFailedStep => $" (csak a(z) {failedIndex + 1}. lépés)",
            _ => " (újrafuttatás)"
        };

        // A teszt saját változói (számláló stb.) ugyanúgy feloldódnak, mint a kézi futtatásnál.
        TemplateRun template;
        try
        {
            var file = await _fileService.LoadAnyAsync(test.FilePath);
            template = new TemplateRun(file.Variables.Select(TestSuiteMapper.ToVariable).ToList());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            template = new TemplateRun(Array.Empty<TestVariable>());
        }

        var result = await _executionService.RunAsync(
            test.Name + suffix,
            record.Target,
            runSteps,
            record.CategoryId ?? test.CategoryId ?? string.Empty,
            browserName: null,
            template: template,
            isScheduled: false);

        try
        {
            await _fileService.UpdateCounterAsync(test.FilePath, template.CounterNextValues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // nem kritikus
        }

        return new RerunResult(true, null, result);
    }

    private static List<TestStep> BuildSteps(AutomationTarget target, IReadOnlyList<TestStep> all, int failedIndex, RerunMode mode)
    {
        if (mode == RerunMode.WholeTest)
            return all.ToList();

        var result = new List<TestStep>();

        // Az utolsó indító lépés a hibás lépés előtt.
        for (var i = failedIndex - 1; i >= 0; i--)
        {
            if (IsLaunchStep(target, all[i].Action))
            {
                result.Add(all[i]);
                break;
            }
        }

        if (mode == RerunMode.OnlyFailedStep)
            result.Add(all[failedIndex]);
        else
            result.AddRange(all.Skip(failedIndex));

        return result;
    }

    private static bool IsLaunchStep(AutomationTarget target, string? action) => target switch
    {
        AutomationTarget.Web => action == "Navigate",
        AutomationTarget.Desktop => action is "LaunchApp" or "AttachToWindow",
        AutomationTarget.Android => action == "LaunchApp",
        _ => false
    };
}
