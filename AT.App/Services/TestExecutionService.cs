using System.Diagnostics;
using System.IO;
using AT.App.Models;
using AT.Automation.Desktop;
using AT.Automation.Mobile;
using AT.Automation.Web;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public interface ITestExecutionService
{

    // Lefuttat egy lépéssort a megadott célmodulon — pontosan úgy, mint a Web/Desktop/Mobil
    // nézetek "Futtatás" gombja: driver indítása, lépésenkénti végrehajtás, StepFlowResolver-alapú
    // ugrás-feloldás, opcionális screenshot, majd history-mentés. A hívó (pl. SchedulerService)
    // kapja vissza az eredmény-összegzést, hogy toast-ot vagy egyéb jelzést adhasson.

    /// <param name="browserName">Web célmodul esetén a böngésző neve (pl. "Chrome") — a
    /// BrowserType enum string-alakja. String, nem BrowserType, hogy a hívó (SchedulerService,
    /// ami az AT.Infrastructure-ből kapja a ScheduledTask.Browser stringet) ne függjön az
    /// AT.Automation.Web projekttől.</param>
    /// <param name="template">Egy előre elkészített sablon-kontextus (a teszt változóival, pl. számlálóval) —
    /// a hívó a futás után ebből olvassa ki a számlálók új állását. Ha null, csak a beépített
    /// helyőrzők ({{datum}}, {{uuid}}…) működnek.</param>
    /// <param name="isScheduled">Igaz (alap): ütemezett futás — riport-email is kimegy és a jelzések
    /// "Ütemezett…" szöveggel jelennek meg. Hamis: kézi (pl. csomag-) futtatás, email nélkül.</param>
    /// <param name="categoryId">A teszt-kategória Id-ja (TestCategory.Id) — a TestRunRecord-ba
    /// kerül, hogy az Előzmények nézet platform+kategória szerint tudjon szűrni.</param>
    Task<TestRunRecord> RunAsync(string testName, AutomationTarget target, IReadOnlyList<TestStep> steps, string categoryId, string? browserName = null, TemplateRun? template = null, bool isScheduled = true);
}


// A Web/Desktop/Mobil ViewModel-ekben lévő RunStepsCoreAsync logika modul-független
// kiszervezése. Ezt használja a ScheduledTask-ok automatikus futtatása, hogy a lépéssor
// pontosan úgy fusson le, mintha a felhasználó kézzel indította volna el a megfelelő
// modulban — ugyanaz a driver, ugyanaz az ugrás-feloldás, ugyanaz a history-bejegyzés.

// FONTOS: ez a szolgáltatás nem ismeri a UI-oldali TestStepRow-t (Status/Duration/Message
// megjelenítést) — csak a nyers TestStep-eket hajtja végre és egy TestRunRecord-ot ad
// vissza. Ha egy ütemezett teszt éppen akkor futna, amikor a felhasználó ugyanabban a
// modulban kézzel is dolgozik, a hívó (SchedulerService) felelőssége a sorba állítás.

public sealed class TestExecutionService : ITestExecutionService
{
    private readonly WebAutomationDriver _webDriver;
    private readonly DesktopAutomationDriver _desktopDriver;
    private readonly MobileAutomationDriver _mobileDriver;
    private readonly ISettingsService _settingsService;
    private readonly ITestRunHistoryService _historyService;
    private readonly INotificationService _notificationService;
    private readonly IEmailNotificationService _emailNotificationService;

    public TestExecutionService(
        WebAutomationDriver webDriver,
        DesktopAutomationDriver desktopDriver,
        MobileAutomationDriver mobileDriver,
        ISettingsService settingsService,
        ITestRunHistoryService historyService,
        INotificationService notificationService,
        IEmailNotificationService emailNotificationService)
    {
        _webDriver = webDriver;
        _desktopDriver = desktopDriver;
        _mobileDriver = mobileDriver;
        _settingsService = settingsService;
        _historyService = historyService;
        _notificationService = notificationService;
        _emailNotificationService = emailNotificationService;
    }

    public async Task<TestRunRecord> RunAsync(string testName, AutomationTarget target, IReadOnlyList<TestStep> steps, string categoryId, string? browserName = null, TemplateRun? templateOverride = null, bool isScheduled = true)
    {
        var startedAt = DateTime.Now;
        var screenshotFolder = ResolveRunScreenshotFolder(testName, startedAt);

        var results = steps.Select(s => new StepRunState(s)).ToList();
        var progress = RunProgressService.Instance.Begin(testName, target, results.Count, isScheduled);
        _ = SetRunEstimateAsync(progress, testName, target);

        // Ha a futás nem fejeződik be rendesen (driver-indítási hiba, végtelen ciklus), az is
        // hibásnak számít — enélkül egy el sem indult teszt "sikeresként" mehetne ki emailben.
        string? abortReason = null;
        TemplateRun? runTemplate = null;

        // Videófelvétel (ha a Beállításokban be van kapcsolva).
        var videoRecorder = new VideoRecorder();
        var videoStartError = videoRecorder.TryStart(_settingsService.Current, testName);
        if (videoStartError is not null)
            _notificationService.Show(videoStartError, NotificationType.Warning);

        try
        {
            await StartDriverAsync(target, browserName);

            var currentIndex = 0;
            // Ütemezett futásnál a beépített helyőrzők ({{datum}}, {{ido}}, {{uuid}}, {{veletlen}}…)
            // működnek. A teszt-szintű változók (számláló stb.) az ütemezett feladatban nincsenek
            // eltárolva, ezért azok nyers szövegként maradnának — erre figyelmeztetünk.
            var template = templateOverride ?? new TemplateRun(Array.Empty<TestVariable>());
            runTemplate = template;
            var unresolvedVariables = templateOverride is null
                ? TemplateRun.FindUnknownVariables(steps, Array.Empty<TestVariable>())
                : Array.Empty<string>();
            if (unresolvedVariables.Count > 0)
            {
                _notificationService.Show(
                    "Az ütemezett teszt olyan változókat használ, amelyek itt nem érhetők el: "
                    + string.Join(", ", unresolvedVariables.Select(n => "{{" + n + "}}")),
                    NotificationType.Warning);
            }

            var executionCount = 0;
            var hitExecutionLimit = false;
            var blockState = new BlockFlow.State();
            var cleanupMode = false;   // hiba után: csak a takarító (AlwaysRun) lépések futnak
            var blockSteps = results.Select(r => r.Step).ToList();

            while (currentIndex >= 0 && currentIndex < results.Count)
            {
                // Kis futásablak: szünet (vár) és leállítás kérése
                await progress.WaitIfPausedAsync();
                if (progress.StopRequested)
                {
                    abortReason = "A futtatást a felhasználó leállította.";
                    break;
                }

                executionCount++;
                if (executionCount > StepFlowResolver.MaxStepExecutions)
                {
                    hitExecutionLimit = true;
                    break;
                }

                var state = results[currentIndex];

                // Blokk-lépések (Ha látszik / Ismételd / Amíg látszik / Blokk vége): a futtató maga kezeli.
                if (BlockFlow.IsBlockAction(state.Step.Action))
                {
                    var blockWatch = Stopwatch.StartNew();
                    var blockDecision = await BlockFlow.EvaluateAsync(
                        blockSteps, currentIndex, template.ResolveStep(state.Step), blockState, s => IsElementVisibleAsync(target, s));
                    blockWatch.Stop();

                    state.Duration = blockWatch.Elapsed;
                    state.Message = blockDecision.Message;
                    state.Status = blockDecision.Failed ? TestStatus.Failed : TestStatus.Passed;

                    if (blockDecision.Failed)
                    {
                        var blockFailNext = StepFlowResolver.ResolveNextIndex(
                            blockSteps, currentIndex, false, state.Step.ContinueOnError, out var blockFailStop);
                        if (blockFailStop)
                        {
                            var blockCleanup = CleanupFlow.NextCleanupIndex(blockSteps, currentIndex);
                            if (blockCleanup is null)
                                break;
                            cleanupMode = true;
                            currentIndex = blockCleanup.Value;
                            continue;
                        }
                        currentIndex = blockFailNext ?? results.Count;
                        continue;
                    }

                    currentIndex = blockDecision.NextIndex;
                    continue;
                }

                if (state.Step.Skip)
                {
                    state.Status = TestStatus.Skipped;
                    progress.StepSkipped();
                    currentIndex++;
                    continue;
                }

                progress.StepStarted(state.Step.Name);
                videoRecorder.MarkStep(currentIndex, state.Step.Name);
                var stopwatch = Stopwatch.StartNew();
                var outcome = await StepRetryExecutor.ExecuteWithRetryAsync(
                    () => MacroRunner.ExecuteAsync(state.Step, target, template, s => ExecuteStepAsync(target, s)),
                    state.Step.ExpectFailure ? 0 : state.Step.RetryCount);
                stopwatch.Stop();

                state.Duration = stopwatch.Elapsed;
                state.AttemptCount = outcome.AttemptCount;
                // "Várt hiba": a hibára futás a siker, a váratlan siker a hiba.
                var expectedFailure = state.Step.ExpectFailure && !outcome.Succeeded;
                var unexpectedSuccess = state.Step.ExpectFailure && outcome.Succeeded;
                var wasSuccess = state.Step.ExpectFailure ? expectedFailure : outcome.Succeeded;
                progress.StepFinished(wasSuccess);

                if (wasSuccess)
                {
                    state.Status = TestStatus.Passed;
                    state.Message = expectedFailure
                        ? $"Várt hiba: {template.Mask(outcome.ErrorMessage)}"
                        : template.DescribeCapture(state.Step) ?? state.Message;   // "dokszam = BT-00123"
                    // Self-healing: ha a lépés csak a tartalék lokátorral sikerült, a riportban is látszik.
                    if (!expectedFailure && UsedFallbackLocator(target))
                    {
                        state.Message = (string.IsNullOrEmpty(state.Message) ? "" : state.Message + " — ")
                            + "Tartalék lokátorral sikerült (az elsődleges nem található; érdemes frissíteni).";
                        _notificationService.Show($"{testName}: „{state.Step.Name}” a tartalék lokátorral sikerült.", NotificationType.Warning);
                    }
                    await CaptureScreenshotIfNeededAsync(target, state, screenshotFolder, isFailure: false);
                }
                else
                {
                    state.Status = TestStatus.Failed;
                    state.Message = unexpectedSuccess
                        ? "Váratlanul sikerült — a lépés hibát várt (Várt hiba jelölés)."
                        : template.Mask(outcome.ErrorMessage);
                    await CaptureScreenshotIfNeededAsync(target, state, screenshotFolder, isFailure: true);
                }

                // "Várakozás a lépés után" — csak sikeres lépés után.
                if (wasSuccess && state.Step.DelayAfterSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(state.Step.DelayAfterSeconds));

                var stepList = results.Select(r => r.Step).ToList();

                // Hiba utáni szakasz: hiba után már csak a "Mindig lefut" lépések futnak, egymás után.
                if (cleanupMode)
                {
                    var nextCleanup = CleanupFlow.NextCleanupIndex(stepList, currentIndex);
                    if (nextCleanup is null)
                        break;
                    currentIndex = nextCleanup.Value;
                    continue;
                }

                var nextIndex = StepFlowResolver.ResolveNextIndex(
                    stepList, currentIndex, wasSuccess, state.Step.ContinueOnError, out var shouldStop);

                if (shouldStop)
                {
                    // Hibával leállt a teszt: a hátralévő „mindig lefut” lépések még lefutnak.
                    var cleanupStart = CleanupFlow.NextCleanupIndex(stepList, currentIndex);
                    if (cleanupStart is null)
                        break;
                    cleanupMode = true;
                    currentIndex = cleanupStart.Value;
                    continue;
                }

                currentIndex = nextIndex ?? results.Count;
            }

            if (target == AutomationTarget.Web)
                await AnnotateSlowPageLoadsAsync(testName, target, results);

            if (hitExecutionLimit)
            {
                abortReason = $"több mint {StepFlowResolver.MaxStepExecutions} lépés futott le (valószínűleg végtelen ciklus az ugrások miatt)";
                _notificationService.Show(
                    $"Ütemezett futtatás leállt: több mint {StepFlowResolver.MaxStepExecutions} lépés futott le ({testName}) — valószínűleg végtelen ciklusba került az ugrások miatt.",
                    NotificationType.Error);
            }
        }
        catch (Exception ex)
        {
            abortReason = runTemplate?.Mask(ex.Message) ?? ex.Message;
            _notificationService.Show($"Ütemezett futtatás indítása sikertelen ({testName}): {ex.Message}", NotificationType.Error);
        }

        var runFailed = abortReason is not null || results.Any(r => r.Status == TestStatus.Failed);
        var keepVideo = _settingsService.Current.VideoMode == VideoRecordMode.Always || runFailed;
        videoRecorder.MarkFailedSteps(results.Select((s, i) => (s, i)).Where(x => x.s.Status == TestStatus.Failed).Select(x => x.i));
        var videoFile = await videoRecorder.StopAsync(keepVideo);
        videoRecorder.Dispose();
        if (videoFile is not null)
            _notificationService.Show($"Videófelvétel mentve ({testName}): {videoFile}{videoRecorder.ChapterSummary}", NotificationType.Info);

        var finishedAt = DateTime.Now;
        progress.Finish(abortReason is not null || results.Any(r => r.Status == TestStatus.Failed));

        var record = new TestRunRecord
        {
            TestName = testName,
            CategoryId = categoryId,
            Target = target,
            StartedAt = startedAt,
            FinishedAt = finishedAt,
            TotalSteps = results.Count,
            PassedCount = results.Count(s => s.Status == TestStatus.Passed),
            FailedCount = results.Count(s => s.Status == TestStatus.Failed),
            SkippedCount = results.Count(s => s.Status == TestStatus.Skipped),
            ScreenshotFolderPath = screenshotFolder,
            VideoPath = videoFile,
            StepResults = results.Select(s => new TestStepResult
            {
                StepName = s.Step.Name,
                Status = s.Status,
                Duration = s.Duration,
                Message = s.Message,
                ScreenshotPath = s.ScreenshotPath,
                AttemptCount = s.AttemptCount
            }).ToList()
        };

        try
        {
            await _historyService.SaveRunAsync(record);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Ütemezett futtatás előzményének mentése sikertelen ({testName}): {ex.Message}", NotificationType.Warning);
        }

        var hasFailed = record.HasFailures || abortReason is not null;
        var kindLabel = isScheduled ? "Ütemezett teszt" : "Teszt";
        _notificationService.Show(
            hasFailed
                ? $"{kindLabel} lefutott, de hibával: {testName}."
                : $"{kindLabel} sikeresen lefutott: {testName}.",
            hasFailed ? NotificationType.Error : NotificationType.Success);

        // Riport-email: hogy mikor megy ki (csak hiba / mindig / csak siker), azt az
        // EmailNotificationService.SendRunReportAsync dönti el a Beállítások alapján — itt
        // minden ütemezett futás végén hívjuk. Ez a szolgáltatás kizárólag a SchedulerService-ből
        // hívódik (a kézi futtatás a ViewModel-ek saját RunStepsCoreAsync-jét használja),
        // tehát minden ide érkező futtatás definíció szerint ütemezett.

        try
        {
            // Kézi (csomag-) futtatásnál nem megy riport-email, ugyanúgy mint a Web/Desktop/Mobil
            // nézetek kézi futtatásánál.
            if (isScheduled)
                await _emailNotificationService.SendRunReportAsync(record, abortReason);
        }
        catch (Exception ex)
        {
            // Extra biztonsági háló: egy váratlan email-hiba ne akassza meg az ütemezett futtatást.
            _notificationService.Show($"Riport-email küldése váratlan hibával leállt ({testName}): {ex.Message}", NotificationType.Warning);
        }

        return record;
    }

    private async Task StartDriverAsync(AutomationTarget target, string? browserName)
    {
        switch (target)
        {
            case AutomationTarget.Web:
                if (!string.IsNullOrWhiteSpace(browserName) && Enum.TryParse<BrowserType>(browserName, ignoreCase: true, out var browser))
                    _webDriver.Browser = browser;
                await _webDriver.StartAsync();
                break;

            case AutomationTarget.Desktop:
                await _desktopDriver.StartAsync();
                break;

            case AutomationTarget.Android:
                // A Beállításokból frissen olvassuk (nem a ViewModel induláskori másolatából),
                // hogy egy utólag módosított SDK-útvonal / feloldó PIN is érvényesüljön.
                _mobileDriver.SdkRootOverride = _settingsService.Current.AndroidSdkRoot;
                _mobileDriver.UnlockPin = _settingsService.Current.PhoneUnlockPin;
                await _mobileDriver.StartAsync();
                break;
        }
    }

    private Task<bool> IsElementVisibleAsync(AutomationTarget target, TestStep step) => target switch
    {
        AutomationTarget.Web => _webDriver.IsElementVisibleAsync(step),
        AutomationTarget.Desktop => _desktopDriver.IsElementVisibleAsync(step),
        AutomationTarget.Android => _mobileDriver.IsElementVisibleAsync(step),
        _ => Task.FromResult(false)
    };

    private bool UsedFallbackLocator(AutomationTarget target) => target switch
    {
        AutomationTarget.Web => _webDriver.LastStepUsedFallbackLocator,
        AutomationTarget.Desktop => _desktopDriver.LastStepUsedFallbackLocator,
        AutomationTarget.Android => _mobileDriver.LastStepUsedFallbackLocator,
        _ => false
    };

    private Task ExecuteStepAsync(AutomationTarget target, TestStep step) => target switch
    {
        AutomationTarget.Web => _webDriver.ExecuteStepAsync(step),
        AutomationTarget.Desktop => _desktopDriver.ExecuteStepAsync(step),
        AutomationTarget.Android => _mobileDriver.ExecuteStepAsync(step),
        _ => Task.CompletedTask
    };

    private async Task<(byte[]? Bytes, string? Error)> TryGetScreenshotAsync(AutomationTarget target)
    {
        try
        {
            byte[]? bytes = target switch
            {
                AutomationTarget.Web => await _webDriver.GetScreenshotAsync(),
                AutomationTarget.Desktop => await _desktopDriver.GetScreenshotAsync(),
                AutomationTarget.Android => await _mobileDriver.GetScreenshotAsync(),
                _ => null
            };
            return (bytes, bytes is null ? "a driver nem adott vissza képet" : null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private string? ResolveRunScreenshotFolder(string testName, DateTime startedAt)
    {
        if (_settingsService.Current.ScreenshotCaptureMode == ScreenshotCaptureMode.Never)
            return null;

        var baseFolder = string.IsNullOrWhiteSpace(_settingsService.Current.ScreenshotFolderPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : _settingsService.Current.ScreenshotFolderPath!;

        return ScreenshotFolderResolver.CreateRunFolder(baseFolder, testName, startedAt);
    }

    private async Task CaptureScreenshotIfNeededAsync(AutomationTarget target, StepRunState state, string? screenshotFolder, bool isFailure)
    {
        var mode = _settingsService.Current.ScreenshotCaptureMode;
        var shouldCapture = mode == ScreenshotCaptureMode.Always
            || (isFailure && mode == ScreenshotCaptureMode.OnErrorOnly);

        if (!shouldCapture)
            return;

        // A képernyőkép hiányának okát a lépés üzenetébe írjuk (riport, e-mail), hogy ne kelljen találgatni.
        if (screenshotFolder is null)
        {
            if (isFailure)
                state.Message += " [A képernyőkép nem készült el: nincs elérhető képernyőkép-mappa.]";
            return;
        }

        var (bytes, captureError) = await TryGetScreenshotAsync(target);
        if (bytes is null)
        {
            if (isFailure)
                state.Message += $" [A képernyőkép nem készült el: {captureError}]";
            return;
        }

        try
        {
            var fileName = $"{SanitizeFileName(state.Step.Name)}_{DateTime.Now:HHmmss_fff}.png";
            var fullPath = Path.Combine(screenshotFolder, fileName);
            await File.WriteAllBytesAsync(fullPath, bytes);
            state.ScreenshotPath = fullPath;
        }
        catch (Exception ex)
        {
            // Ütemezett, felügyelet nélküli futtatásnál a képmentés hibája nem szakíthatja
            // meg a tesztet — legfeljebb az adott lépéshez nem lesz képernyőkép.
            if (isFailure)
                state.Message += $" [A képernyőkép mentése sikertelen: {ex.Message}]";
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return sanitized.Length > 40 ? sanitized[..40] : sanitized;
    }

    // Egy lépés futásközbeni állapota — a UI-independens megfelelője a TestStepRow-nak.
    private async Task SetRunEstimateAsync(RunProgressHandle progress, string testName, AutomationTarget target)
    {
        try
        {
            progress.SetEstimate(await RunEstimator.EstimateAsync(_historyService, testName, target));
        }
        catch
        {
            // a becslés nem kritikus
        }
    }

    /// <summary>A lefutott Navigate (oldalbetöltés) lépéseknél jelzi, ha a betöltés a korábbiaknál lényegesen lassabb.</summary>
    private async Task AnnotateSlowPageLoadsAsync(string testName, AutomationTarget target, List<StepRunState> results)
    {
        try
        {
            var recent = RunEstimator.RecentRuns(await _historyService.GetAllRunsAsync(), testName, target);
            foreach (var state in results)
            {
                if (state.Step.Action != "Navigate" || state.Status != TestStatus.Passed || state.Duration is not { } duration)
                    continue;

                var warning = SlowdownDetector.Check(recent, state.Step.Name, duration);
                if (warning is null)
                    continue;

                state.Message = string.IsNullOrEmpty(state.Message) ? warning : state.Message + " — " + warning;
                _notificationService.Show($"{testName}: „{state.Step.Name}” — {warning}", NotificationType.Warning);
            }
        }
        catch
        {
            // a lassulás-jelzés nem kritikus
        }
    }

    private sealed class StepRunState
    {
        public StepRunState(TestStep step) => Step = step;

        public TestStep Step { get; }
        public TestStatus Status { get; set; } = TestStatus.NotRun;
        public TimeSpan? Duration { get; set; }
        public string? Message { get; set; }
        public string? ScreenshotPath { get; set; }
        public int AttemptCount { get; set; } = 1;
    }
}
