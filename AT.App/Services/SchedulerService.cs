using System.IO;
using System.Windows;
using System.Windows.Threading;
using AT.App.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public interface ISchedulerService
{
    // Elindítja a percenkénti ellenőrzést. Az App.xaml.cs induláskor egyszer hívja meg.

    // Leállítja az időzítőt (pl. az alkalmazás bezárásakor)
    void Stop();
    void Start();

    // Jelzi, hogy egy adott modul jelenleg kézzel foglalt-e (pl. a felhasználó épp futtat
    // valamit a Web nézetben). A ViewModel-ek RunStepsCoreAsync eleje/vége jelentkezik be/ki
    // ezen keresztül — a scheduler ez alapján dönt a sorba állításról.

    // A requestAbort (csak isBusy=true esetén) egy visszahívás, amivel a scheduler — a
    // felhasználó jóváhagyásával — megszakíthatja a kézi futtatást egy esedékes ütemezett
    // feladat kedvéért. A megszakítás a futó lépés befejezése után lép érvénybe.
    void SetModuleBusy(AT.Core.Models.AutomationTarget target, bool isBusy, Action? requestAbort = null);

    // Kényszeríti egy adott feladat NextRunAt mezőjének újraszámítását (pl. létrehozás/szerkesztés után).
    void RecalculateNextRun(ScheduledTask task);
}


// Belső, DispatcherTimer-alapú ütemező: az AT.App-nak futnia/megnyitva kell lennie ahhoz,
// hogy egy ütemezett feladat lefusson (nincs Windows Task Scheduler-integráció, nincs
// külön szolgáltatás-folyamat). Percenként ellenőrzi, van-e esedékes (IsEnabled és
// NextRunAt <= Now) feladat.
//
// SOROS FUTTATÁS: az ütemezett feladatok EGYMÁS UTÁN futnak, egyszerre mindig csak egy.
// A sorrendet az esedékesség ideje adja (az előbb esedékes fut előbb, azonos időpontnál
// a felvételi sorrend). Ha pl. 10:00-ra 3 teszt van ütemezve, 10:20-ra pedig 2, és a
// 10:00-sak 10:20-ig sem végeznek, a 10:20-as tesztek várakoznak a sorban — addig nem
// indulnak el, amíg az összes előttük lévő le nem futott.

public sealed class SchedulerService : ISchedulerService
{
    private sealed record QueuedRun(DateTime DueAt, long Sequence, ScheduledTask Task);

    private readonly DispatcherTimer _timer;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly ITestExecutionService _executionService;
    private readonly ITestPackService _packService;
    private readonly IPackRunService _packRunService;
    private readonly INotificationService _notificationService;

    // Azok a modulok, amelyeken a felhasználó épp kézzel futtat (lásd SetModuleBusy), és a
    // hozzájuk tartozó megszakító visszahívások.
    private readonly HashSet<AT.Core.Models.AutomationTarget> _manuallyBusyModules = new();
    private readonly Dictionary<AT.Core.Models.AutomationTarget, Action> _abortCallbacks = new();

    // Várakozó feladatok, esedékesség szerint rendezve (lásd Enqueue).
    private readonly List<QueuedRun> _queue = new();
    private long _sequence;

    // Igaz, ha a felhasználó azt választotta: "ne szakítsd meg / ne indítsd el most" — a
    // várakozó feladatok a következő kézi futtatás végéig várnak, és akkor újra megkérdezzük.
    private bool _isHeld;

    // Igaz, ha a felhasználó jóváhagyta a kézi futtatás(ok) megszakítását — a megszakítás
    // után az ütemezett feladat további kérdés nélkül indul.
    private bool _abortApproved;

    // Igaz, ha a kézi futtatás úgy ért véget, hogy ütemezett feladat várt rá — ilyenkor
    // indítás előtt megkérdezzük a felhasználót.
    private bool _askBeforeStart;

    // Igaz, amíg egy kérdés-ablak nyitva van (egyszerre csak egy lehet).
    private bool _isAsking;

    // Igaz, amíg egy ütemezett feladat fut — ilyenkor semmi más ütemezett nem indul el.
    private bool _isRunningScheduledTask;

    public SchedulerService(
        IScheduledTaskService scheduledTaskService,
        ITestExecutionService executionService,
        ITestPackService packService,
        IPackRunService packRunService,
        INotificationService notificationService)
    {
        _scheduledTaskService = scheduledTaskService;
        _executionService = executionService;
        _packService = packService;
        _packRunService = packRunService;
        _notificationService = notificationService;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += async (_, _) => await CheckDueTasksAsync();
    }

    public void Start()
    {
        // Induláskor azonnal egy ellenőrzés is lefut (nem csak az első Tick-nél, ami
        // akár egy percet is várathatna) — így egy program-indítás pillanatában is
        // esedékes feladat rögtön elindulhat, kilépés/újranyitás után is helyesen.
        _ = CheckDueTasksAsync();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    public void SetModuleBusy(AT.Core.Models.AutomationTarget target, bool isBusy, Action? requestAbort = null)
    {
        if (isBusy)
        {
            _manuallyBusyModules.Add(target);
            if (requestAbort is not null)
                _abortCallbacks[target] = requestAbort;
            return;
        }

        _manuallyBusyModules.Remove(target);
        _abortCallbacks.Remove(target);

        // Amíg bármelyik modulon még tart kézi futtatás, nincs teendő.
        if (_manuallyBusyModules.Count > 0)
            return;

        // Minden kézi futtatás véget ért: a "ne most" döntés lejárt. Ha ütemezett feladat vár,
        // és nem a felhasználó kérte a megszakítást, indítás előtt rákérdezünk.
        _isHeld = false;
        if (_queue.Count > 0 && !_abortApproved)
            _askBeforeStart = true;

        _ = ProcessQueueAsync();
    }

    public void RecalculateNextRun(ScheduledTask task)
    {
        task.NextRunAt = ComputeNextRunAt(task, DateTime.Now);
    }

    private async Task CheckDueTasksAsync()
    {
        var now = DateTime.Now;

        // Esedékesség szerint sorba rendezve vesszük fel őket, hogy az előbb esedékes
        // feladat kerüljön előrébb a várólistában.
        var due = _scheduledTaskService.Tasks
            .Where(t => t.IsEnabled && t.NextRunAt.HasValue && t.NextRunAt.Value <= now)
            .OrderBy(t => t.NextRunAt!.Value)
            .Select(t => (Task: t, DueAt: t.NextRunAt!.Value))
            .ToList();

        foreach (var (task, dueAt) in due)
        {
            // A NextRunAt-ot MÉG a futtatás előtt előre visszük a következő esedékességre,
            // hogy egy hosszan várakozó/futó teszt alatt a timer következő Tick-je ne
            // állítsa be ugyanazt a feladatot még egyszer esedékesnek.
            task.LastRunAt = now;
            task.NextRunAt = ComputeNextRunAt(task, now);
            await _scheduledTaskService.UpdateAsync(task);

            Enqueue(task, dueAt);
        }

        if (due.Count > 0)
            await ProcessQueueAsync();
    }

    // Felveszi a feladatot a várólistára az esedékessége szerinti helyre (azonos
    // esedékességnél a felvételi sorrend dönt). Ha ugyanaz a feladat már vár, nem
    // kerül be még egyszer.
    private void Enqueue(ScheduledTask task, DateTime dueAt)
    {
        if (_queue.Any(q => ReferenceEquals(q.Task, task) || q.Task.Id == task.Id))
            return;

        var entry = new QueuedRun(dueAt, ++_sequence, task);
        var index = _queue.FindIndex(q => q.DueAt > dueAt);
        if (index < 0)
            _queue.Add(entry);
        else
            _queue.Insert(index, entry);
    }

    // Elindítja a várólista soron következő feladatát, ha éppen nem fut ütemezett feladat.
    // A feladat befejezésekor automatikusan újra meghívja magát, így a várólista egymás
    // után, sorban lefut.
    //
    // MINDEN modult figyelembe vesz: ha bármelyik modulon (Web / Desktop / Mobil) kézi
    // futtatás tart, megkérdezi, megszakítsa-e. Nemet mondva a feladatok a kézi futtatás(ok)
    // végéig várnak, és akkor újra rákérdez (indítás előtt); ha ott is nemet mond, a
    // következő kézi futtatás végén kérdezi újra.
    private async Task ProcessQueueAsync()
    {
        while (true)
        {
            if (_isRunningScheduledTask || _isAsking || _isHeld)
                return;

            var next = _queue.FirstOrDefault();
            if (next is null)
                return;

            if (_manuallyBusyModules.Count > 0)
            {
                // Kézi futtatás tart valamelyik modulon.
                if (_abortApproved)
                    return; // a megszakítás folyamatban — a felszabaduláskor újra jövünk

                _isAsking = true;
                bool abort;
                try
                {
                    abort = AskAbortManualRun(next.Task);
                }
                finally
                {
                    _isAsking = false;
                }

                if (!abort)
                {
                    _isHeld = true;
                    return;
                }

                _abortApproved = true;
                foreach (var callback in _abortCallbacks.Values.ToList())
                    callback();

                if (_manuallyBusyModules.Count == 0)
                    continue; // közben magától befejeződött — indulhat

                return;
            }

            // Nincs kézi futtatás egyik modulon sem.
            if (_askBeforeStart)
            {
                _isAsking = true;
                bool start;
                try
                {
                    start = AskStartAfterManualRun(next.Task);
                }
                finally
                {
                    _isAsking = false;
                }

                _askBeforeStart = false;

                if (!start)
                {
                    _isHeld = true;
                    return;
                }

                // Az ablak nyitva tartása alatt a felhasználó újra indíthatott kézi futtatást.
                if (_manuallyBusyModules.Count > 0)
                    continue;
            }

            _abortApproved = false;
            _queue.Remove(next);
            _isRunningScheduledTask = true;

            try
            {
                if (!string.IsNullOrWhiteSpace(next.Task.PackFileName))
                    await RunPackTaskAsync(next.Task);
                else
                    await _executionService.RunAsync(next.Task.Name, next.Task.Target, next.Task.Steps, next.Task.CategoryId, next.Task.Browser);
            }
            catch
            {
                // Az ITestExecutionService.RunAsync normál esetben nem dob; ha mégis, a hiba
                // ne akassza meg a várólistát — a következő feladat így is elindul.
            }
            finally
            {
                _isRunningScheduledTask = false;
            }
            // A ciklus a következő várakozó feladattal folytatódik.
        }
    }

    // Tesztcsomag-típusú ütemezett feladat: a csomag tesztjeit sorban, egymás után futtatja
    // (a csomag saját hibakezelési beállítása szerint). Az egész csomag EGY várólista-elem, így
    // a soros futtatás szabálya változatlan: amíg a csomag fut, más ütemezett feladat nem indul.
    private async Task RunPackTaskAsync(ScheduledTask task)
    {
        var loaded = await _packService.LoadAllAsync();
        var pack = loaded.Packs.FirstOrDefault(p =>
            string.Equals(Path.GetFileName(p.FilePath), task.PackFileName, StringComparison.OrdinalIgnoreCase));

        if (pack is null)
        {
            _notificationService.Show(
                $"Az ütemezett tesztcsomag nem található: {task.Name} ({task.PackFileName}). Lehet, hogy törölték vagy átnevezték.",
                NotificationType.Error);
            return;
        }

        var result = await _packRunService.RunAsync(pack, progress: null, shouldAbort: null, isScheduled: true);

        _notificationService.Show(
            $"Ütemezett csomag lefutott: {pack.Name} — {result.PassedCount} sikeres, {result.FailedCount} hibás, {result.SkippedCount} kihagyott.",
            result.HasFailures ? NotificationType.Error : NotificationType.Success);
    }

    private static string TargetLabel(AT.Core.Models.AutomationTarget target) => target switch
    {
        AT.Core.Models.AutomationTarget.Web => "Web",
        AT.Core.Models.AutomationTarget.Desktop => "Windows desktop",
        AT.Core.Models.AutomationTarget.Android => "Mobil (Android)",
        AT.Core.Models.AutomationTarget.Ios => "Mobil (iOS)",
        _ => target.ToString()
    };

    private static bool AskAbortManualRun(ScheduledTask task) =>
        AT.App.Views.ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Ütemezett feladat esedékes",
            $"Esedékes az ütemezett feladat: \"{task.Name}\" ({TargetLabel(task.Target)}), de most kézi futtatás tart.\n\n" +
            "Megszakítsam a folyamatban lévő tesztet (a jelenlegi lépés befejezése után), hogy az ütemezett feladat lefusson?\n\n" +
            "Ha nem szakítod meg, a feladat sorban vár a kézi futtatás végéig, és utána újra rákérdezek.",
            confirmButtonText: "Megszakítás és indítás",
            isDestructive: true);

    private static bool AskStartAfterManualRun(ScheduledTask task) =>
        AT.App.Views.ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Ütemezett feladat vár",
            $"A kézi futtatás befejeződött, de ütemezett feladat vár: \"{task.Name}\" ({TargetLabel(task.Target)}).\n\n" +
            "Elindítsam most?\n\n" +
            "Ha nem indítod el, a feladat tovább vár, és a következő kézi futtatás után újra rákérdezek.",
            confirmButtonText: "Indítás",
            isDestructive: false);


    // Kiszámítja a cadence, óra:perc és nap-specifikáció alapján a legközelebbi jövőbeli
    // időpontot, amikor a feladatnak le kell futnia — mindig szigorúan 'from' után.

    public static DateTime ComputeNextRunAt(ScheduledTask task, DateTime from)
    {
        switch (task.Cadence)
        {
            case ScheduleCadence.Hourly:
                {
                    var candidate = new DateTime(from.Year, from.Month, from.Day, from.Hour, task.Minute, 0);
                    if (candidate <= from)
                        candidate = candidate.AddHours(1);
                    return candidate;
                }

            case ScheduleCadence.Daily:
                {
                    var candidate = new DateTime(from.Year, from.Month, from.Day, task.Hour, task.Minute, 0);
                    if (candidate <= from)
                        candidate = candidate.AddDays(1);
                    return candidate;
                }

            case ScheduleCadence.Weekly:
                {
                    if (task.DaysOfWeek.Count == 0)
                    {
                        // Nincs kiválasztott nap — biztonsági tartalék, hogy sose ragadjon be
                        // egy soha esedékessé nem váló feladat: minden nap fusson.
                        var fallback = new DateTime(from.Year, from.Month, from.Day, task.Hour, task.Minute, 0);
                        if (fallback <= from)
                            fallback = fallback.AddDays(1);
                        return fallback;
                    }

                    for (var offset = 0; offset <= 7; offset++)
                    {
                        var day = from.Date.AddDays(offset);
                        if (!task.DaysOfWeek.Contains(day.DayOfWeek))
                            continue;

                        var candidate = new DateTime(day.Year, day.Month, day.Day, task.Hour, task.Minute, 0);
                        if (candidate > from)
                            return candidate;
                    }

                    // Elméletileg nem fordulhat elő (legfeljebb egy hét múlva mindig van találat),
                    // de a fordítónak és a robusztusságnak kedvéért egy explicit tartalék:
                    return from.AddDays(7);
                }

            case ScheduleCadence.Monthly:
                {
                    var day = Math.Clamp(task.DayOfMonth, 1, DateTime.DaysInMonth(from.Year, from.Month));
                    var candidate = new DateTime(from.Year, from.Month, day, task.Hour, task.Minute, 0);

                    if (candidate <= from)
                    {
                        var nextMonth = from.AddMonths(1);
                        var nextDay = Math.Clamp(task.DayOfMonth, 1, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month));
                        candidate = new DateTime(nextMonth.Year, nextMonth.Month, nextDay, task.Hour, task.Minute, 0);
                    }

                    return candidate;
                }

            default:
                return from.AddDays(1);
        }
    }
}