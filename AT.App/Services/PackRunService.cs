using System.IO;
using AT.App.Models;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>Egy csomagbeli teszt futásának eredménye.</summary>
public sealed record PackTestResult(
    string FileName,
    string TestName,
    PackTestOutcome Outcome,
    TimeSpan Duration,
    string? Message);

public enum PackTestOutcome
{
    Passed,
    Failed,
    /// <summary>Nem futott le (hiányzó fájl, más modul, vagy a csomag korábban leállt).</summary>
    Skipped
}

public sealed record PackRunProgress(int Index, int Total, string TestName);

public sealed record PackRunResult(TestPack Pack, IReadOnlyList<PackTestResult> Results, bool WasAborted)
{
    public int PassedCount => Results.Count(r => r.Outcome == PackTestOutcome.Passed);
    public int FailedCount => Results.Count(r => r.Outcome == PackTestOutcome.Failed);
    public int SkippedCount => Results.Count(r => r.Outcome == PackTestOutcome.Skipped);
    public bool HasFailures => FailedCount > 0;
}

public interface IPackRunService
{
    /// <param name="shouldAbort">A tesztek KÖZÖTT ellenőrzött leállítási kérés (az ütemező vagy a felhasználó).</param>
    /// <param name="isScheduled">Igaz esetén riport-email is kimegy (mint az ütemezett futásnál); kézi futtatásnál nem.</param>
    Task<PackRunResult> RunAsync(TestPack pack, IProgress<PackRunProgress>? progress, Func<bool>? shouldAbort, bool isScheduled);
}

/// <summary>
/// Egy tesztcsomag futtatása: a csomag tesztjeit sorban, egymás után futtatja a
/// TestExecutionService-szel (ugyanaz a driver, ugyanaz az ugrás-feloldás, ugyanaz az
/// előzmény-bejegyzés, mintha külön-külön futtatnád őket), és közben a teszt változóit
/// ({{számláló}} stb.) is kezeli — a számláló új állását visszaírja a teszt XML-jébe.
/// </summary>
public sealed class PackRunService : IPackRunService
{
    private readonly ITestExecutionService _executionService;
    private readonly ITestSuiteFileService _fileService;
    private readonly ISavedTestsService _savedTestsService;
    private readonly ITestRunHistoryService _historyService;

    public PackRunService(
        ITestExecutionService executionService,
        ITestSuiteFileService fileService,
        ISavedTestsService savedTestsService,
        ITestRunHistoryService historyService)
    {
        _historyService = historyService;
        _executionService = executionService;
        _fileService = fileService;
        _savedTestsService = savedTestsService;
    }

    // A csomag becsült ideje: a benne lévő tesztek becsült idejének összege (a korábbi futásokból).
    private async Task EstimatePackAsync(RunProgressHandle packProgress, TestPack pack, string testsFolder)
    {
        try
        {
            var history = await _historyService.GetAllRunsAsync();
            var total = TimeSpan.Zero;
            var known = 0;
            foreach (var fileName in pack.TestFiles)
            {
                try
                {
                    var file = await _fileService.LoadAnyAsync(Path.Combine(testsFolder, fileName));
                    var name = string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(fileName) : file.Name!;
                    if (RunEstimator.Estimate(history, name, file.Target) is { } estimate)
                    {
                        total += estimate;
                        known++;
                    }
                }
                catch
                {
                    // nem olvasható teszt: a becslésből kimarad
                }
            }

            // Csak akkor becsülünk, ha minden tesztre van korábbi futás — részleges összeg félrevezető lenne.
            if (known > 0 && known == pack.TestFiles.Count)
                packProgress.SetEstimate(total);
        }
        catch
        {
            // a becslés nem kritikus
        }
    }

    public async Task<PackRunResult> RunAsync(TestPack pack, IProgress<PackRunProgress>? progress, Func<bool>? shouldAbort, bool isScheduled)
    {
        var results = new List<PackTestResult>();
        var packProgress = RunProgressService.Instance.Begin("Csomag: " + pack.Name, pack.Target, pack.TestFiles.Count, isScheduled);
        // A csomagban futó tesztek a csomag részei: nem külön futásként jelennek meg, és a csomag leállítása őket is leállítja.
        using var packScope = RunProgressService.Instance.EnterParentScope(packProgress);
        var testsFolder = _savedTestsService.ResolveFolder();
        _ = EstimatePackAsync(packProgress, pack, testsFolder);
        var stopped = false;
        var aborted = false;

        for (var i = 0; i < pack.TestFiles.Count; i++)
        {
            var fileName = pack.TestFiles[i];
            packProgress.SetProgress(i, results.Count(r => r.Outcome == PackTestOutcome.Failed));

            if (stopped)
            {
                results.Add(new PackTestResult(fileName, fileName, PackTestOutcome.Skipped, TimeSpan.Zero,
                    "A csomag egy korábbi hiba miatt leállt."));
                continue;
            }

            await packProgress.WaitIfPausedAsync();

            if (shouldAbort?.Invoke() == true || packProgress.StopRequested)
            {
                aborted = true;
                stopped = true;
                results.Add(new PackTestResult(fileName, fileName, PackTestOutcome.Skipped, TimeSpan.Zero, "A futtatás megszakítva."));
                continue;
            }

            var path = Path.Combine(testsFolder, fileName);
            progress?.Report(new PackRunProgress(i + 1, pack.TestFiles.Count, fileName));

            TestSuiteFile file;
            try
            {
                file = await _fileService.LoadAnyAsync(path);
            }
            catch (Exception ex)
            {
                var message = File.Exists(path) ? $"A teszt nem olvasható: {ex.Message}" : "A teszt fájlja nem található.";
                results.Add(new PackTestResult(fileName, fileName, PackTestOutcome.Skipped, TimeSpan.Zero, message));
                if (!pack.ContinueOnFailure)
                    stopped = true;
                continue;
            }

            var testName = string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(fileName) : file.Name!;

            if (file.Target != pack.Target)
            {
                results.Add(new PackTestResult(fileName, testName, PackTestOutcome.Skipped, TimeSpan.Zero,
                    "A teszt más modulhoz készült, mint a csomag."));
                if (!pack.ContinueOnFailure)
                    stopped = true;
                continue;
            }

            progress?.Report(new PackRunProgress(i + 1, pack.TestFiles.Count, testName));
            packProgress.StepStarted(testName);

            var steps = file.Steps.Select(dto => TestSuiteMapper.ToTestStep(dto, file.Target)).ToList();
            var variables = file.Variables.Select(TestSuiteMapper.ToVariable).ToList();
            var template = new TemplateRun(variables);
            var started = DateTime.Now;

            try
            {
                var record = await _executionService.RunAsync(
                    testName, file.Target, steps, file.CategoryId ?? "", pack.Browser, template, isScheduled);

                // Hibásnak számít, ha volt hibás lépés, vagy ha a futás idő előtt megszakadt
                // (pl. a driver nem indult el): ilyenkor lépések maradnak "nem futott" állapotban.
                var incomplete = record.PassedCount + record.SkippedCount < record.TotalSteps;
                var failed = record.HasFailures || incomplete;

                string? message = null;
                if (record.HasFailures)
                    message = $"{record.FailedCount} hibás lépés";
                else if (incomplete)
                    message = "A futás idő előtt megszakadt.";

                results.Add(new PackTestResult(fileName, testName,
                    failed ? PackTestOutcome.Failed : PackTestOutcome.Passed, DateTime.Now - started, message));

                if (failed && !pack.ContinueOnFailure)
                    stopped = true;
            }
            catch (Exception ex)
            {
                results.Add(new PackTestResult(fileName, testName, PackTestOutcome.Failed, DateTime.Now - started, ex.Message));
                if (!pack.ContinueOnFailure)
                    stopped = true;
            }

            // A számláló új állása a teszt fájljába (a futás sikerétől függetlenül: az érték elfogyott).
            try
            {
                await _fileService.UpdateCounterAsync(path, template.CounterNextValues);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Nem kritikus: a következő mentés úgyis kiírja az aktuális állást.
            }
        }

        var failedTests = results.Count(r => r.Outcome == PackTestOutcome.Failed);
        packProgress.SetProgress(pack.TestFiles.Count, failedTests);
        packProgress.Finish(failedTests > 0);

        return new PackRunResult(pack, results, aborted);
    }
}
