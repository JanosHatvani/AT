using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;
using AT.Core.Models;
using AT.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AT.App.Services;

/// <summary>
/// Parancssori (ablak nélküli) futtatás. Az ATStudio.Cli.exe indítja a főprogramot a --cli kapcsolóval:
///   --run &lt;teszt.xml&gt;   egy mentett teszt futtatása
///   --pack &lt;csomag&gt;     egy tesztcsomag futtatása
/// és a kimenetét/kilépési kódját továbbítja. Kilépési kód: 0 = minden sikeres, 1 = hibás/kihagyott lépés vagy teszt,
/// 2 = használati vagy futtatási hiba (pl. nem található fájl).
/// </summary>
public static class CliRunner
{
    public const int ExitOk = 0;
    public const int ExitTestFailed = 1;
    public const int ExitError = 2;

    /// <summary>Igaz, ha a program parancssori módban indult (nem jelenik meg főablak).</summary>
    public static bool IsCliMode { get; } =
        Environment.GetCommandLineArgs().Skip(1).Any(a => a is "--run" or "--pack" or "--cli");

    private sealed class CliOptions
    {
        public string? Run, Pack, Report, Junit, Browser, Screenshots;
        public bool Headless, Email, Help;
        public List<(string Name, string Value)> Vars { get; } = new();
        public string? Error;
    }

    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }

    public static async Task<int> RunAsync(string[] args, IServiceProvider services)
    {
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Log(string message) => stdout.WriteLine(message);

        var options = Parse(args);

        if (options.Help || options.Error is not null || (options.Run is null && options.Pack is null))
        {
            if (options.Error is not null)
                Log("HIBA: " + options.Error);
            PrintUsage(Log);
            return options.Help && options.Error is null ? ExitOk : ExitError;
        }

        try
        {
            return await ExecuteAsync(options, services, Log);
        }
        catch (Exception ex)
        {
            Log("HIBA: " + ex.Message);
            return ExitError;
        }
    }

    // ===================== FUTTATÁS =====================

    private static async Task<int> ExecuteAsync(CliOptions o, IServiceProvider sp, Action<string> log)
    {
        var settings = sp.GetRequiredService<ISettingsService>();
        if (!string.IsNullOrWhiteSpace(o.Screenshots))
        {
            // Csak a memóriában: a mentett beállításfájlt nem írja át.
            settings.Current.ScreenshotFolderPath = Path.GetFullPath(o.Screenshots);
        }

        sp.GetRequiredService<AT.Automation.Web.WebAutomationDriver>().Headless = o.Headless;

        var startedAt = DateTime.Now.AddSeconds(-2);
        var stopwatch = Stopwatch.StartNew();
        var forcedProblems = false;
        List<TestRunRecord> records;

        if (o.Run is not null)
        {
            var fileService = sp.GetRequiredService<ITestSuiteFileService>();
            var exec = sp.GetRequiredService<ITestExecutionService>();

            var path = ResolveTestPath(o.Run, sp.GetRequiredService<ISavedTestsService>());
            var file = await fileService.LoadAnyAsync(path);
            var testName = string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(path) : file.Name!;
            log($"Teszt indítása: {testName} ({file.Target})");

            var steps = file.Steps.Select(dto => TestSuiteMapper.ToTestStep(dto, file.Target)).ToList();
            var variables = file.Variables.Select(TestSuiteMapper.ToVariable).ToList();
            foreach (var (name, value) in o.Vars)
            {
                variables.RemoveAll(v => string.Equals(v.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
                variables.Add(new TestVariable { Name = name, Type = TestVariableType.Fixed, FixedValue = value });
            }

            var template = new TemplateRun(variables);
            var record = await exec.RunAsync(testName, file.Target, steps, file.CategoryId ?? "", o.Browser, template, o.Email);

            try { await fileService.UpdateCounterAsync(path, template.CounterNextValues); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { /* nem kritikus */ }

            records = new List<TestRunRecord> { record };
        }
        else
        {
            var packService = sp.GetRequiredService<ITestPackService>();
            var packRun = sp.GetRequiredService<IPackRunService>();

            var packs = (await packService.LoadAllAsync()).Packs;
            var pack = FindPack(packs, o.Pack!);
            log($"Csomag indítása: {pack.Name} ({pack.TestFiles.Count} teszt)");

            var progress = new SyncProgress<PackRunProgress>(p => log($"[{p.Index}/{p.Total}] {p.TestName}"));
            var result = await packRun.RunAsync(pack, progress, null, o.Email);

            records = (await sp.GetRequiredService<ITestRunHistoryService>().GetAllRunsAsync())
                .Where(r => r.StartedAt >= startedAt)
                .OrderBy(r => r.StartedAt)
                .ToList();

            if (result.WasAborted || result.HasFailures || result.SkippedCount > 0)
                forcedProblems = true;

            log($"Csomag kész: {result.PassedCount} sikeres, {result.FailedCount} hibás, {result.SkippedCount} kihagyott teszt.");
        }

        foreach (var record in records)
            PrintRecord(record, log);

        var anyFailed = forcedProblems || records.Any(IsFailed);
        var exitCode = anyFailed ? ExitTestFailed : ExitOk;

        // ----- riport -----
        if (o.Report is not null)
        {
            var reportService = sp.GetRequiredService<ITestReportService>();
            var reportFailed = false;

            if (records.Count == 0)
            {
                log("Riport: nincs futási eredmény, amiből riport készülhetne.");
                reportFailed = true;
            }

            for (var i = 0; i < records.Count; i++)
            {
                var path = records.Count == 1 ? o.Report : NumberedPath(o.Report, i + 1, records[i].TestName);
                var r = await ReportExporter.WriteAsync(records[i], reportService, Path.GetFullPath(path));
                if (r.Success) log("Riport: " + Path.GetFullPath(path));
                else { log("Riport HIBA: " + r.Message); reportFailed = true; }
            }

            if (reportFailed && exitCode == ExitOk)
                exitCode = ExitError;
        }

        // ----- JUnit XML -----
        if (o.Junit is not null)
        {
            try
            {
                WriteJunit(o.Junit, records, stopwatch.Elapsed);
                log("JUnit: " + Path.GetFullPath(o.Junit));
            }
            catch (Exception ex)
            {
                log("JUnit HIBA: " + ex.Message);
                if (exitCode == ExitOk) exitCode = ExitError;
            }
        }

        log(exitCode == ExitOk ? "EREDMÉNY: SIKERES" : exitCode == ExitTestFailed ? "EREDMÉNY: HIBÁS" : "EREDMÉNY: HIBA A FUTTATÁSBAN");
        return exitCode;
    }

    private static bool IsFailed(TestRunRecord r) =>
        r.HasFailures || r.PassedCount + r.SkippedCount < r.TotalSteps;

    private static void PrintRecord(TestRunRecord record, Action<string> log)
    {
        log($"== {record.TestName} [{record.Target}]: {record.PassedCount} sikeres, {record.FailedCount} hibás, {record.SkippedCount} kihagyott / {record.TotalSteps} lépés");
        var index = 0;
        foreach (var step in record.StepResults)
        {
            index++;
            var tag = step.Status switch
            {
                TestStatus.Passed => "OK    ",
                TestStatus.Failed => "HIBA  ",
                TestStatus.Skipped => "KIHAG.",
                _ => "NEM FUT"
            };
            var line = $"  {index,3}. {tag} {step.StepName}";
            if (step.Status == TestStatus.Failed && !string.IsNullOrWhiteSpace(step.Message))
                line += " — " + step.Message;
            log(line);
        }
    }

    // ===================== SEGÉDEK =====================

    private static string ResolveTestPath(string arg, ISavedTestsService saved)
    {
        var candidates = new List<string> { Path.GetFullPath(arg) };
        if (!Path.HasExtension(arg))
            candidates.Add(Path.GetFullPath(arg + ".xml"));

        var folder = saved.ResolveFolder();
        candidates.Add(Path.Combine(folder, arg));
        if (!Path.HasExtension(arg))
            candidates.Add(Path.Combine(folder, arg + ".xml"));

        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException($"A teszt nem található: {arg} (keresve a megadott helyen és a mentett tesztek mappájában is).");
    }

    private static TestPack FindPack(IReadOnlyList<TestPack> packs, string arg)
    {
        string Norm(string s) => s.Trim();
        var full = File.Exists(arg) ? Path.GetFullPath(arg) : null;
        var fileName = Path.GetFileName(arg);
        var withXml = Path.HasExtension(arg) ? fileName : fileName + ".xml";

        var match =
            (full is null ? null : packs.FirstOrDefault(p => string.Equals(Path.GetFullPath(p.FilePath), full, StringComparison.OrdinalIgnoreCase)))
            ?? packs.FirstOrDefault(p => string.Equals(Path.GetFileName(p.FilePath), withXml, StringComparison.OrdinalIgnoreCase))
            ?? packs.FirstOrDefault(p => string.Equals(Norm(p.Name), Norm(arg), StringComparison.OrdinalIgnoreCase));

        if (match is not null)
            return match;

        var names = packs.Count == 0 ? "(nincs csomag)" : string.Join(", ", packs.Select(p => $"„{p.Name}”"));
        throw new FileNotFoundException($"A csomag nem található: {arg}. Elérhető csomagok: {names}");
    }

    private static string NumberedPath(string basePath, int number, string? testName)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(basePath)) ?? ".";
        var name = Path.GetFileNameWithoutExtension(basePath);
        var ext = Path.GetExtension(basePath);
        if (string.IsNullOrEmpty(ext)) ext = ".html";
        var safe = string.Concat((testName ?? "teszt").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        return Path.Combine(dir, $"{name}-{number:00}-{safe}{ext}");
    }

    private static void WriteJunit(string path, IReadOnlyList<TestRunRecord> records, TimeSpan elapsed)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var root = new XElement("testsuites", new XAttribute("name", "AT Studio"),
            new XAttribute("time", elapsed.TotalSeconds.ToString("0.###", inv)));

        var totalTests = 0; var totalFailures = 0;
        foreach (var record in records)
        {
            var suite = new XElement("testsuite",
                new XAttribute("name", record.TestName ?? "teszt"),
                new XAttribute("time", record.TotalDuration.TotalSeconds.ToString("0.###", inv)),
                new XAttribute("timestamp", record.StartedAt.ToString("s", inv)));

            var tests = 0; var failures = 0; var skipped = 0;
            var n = 0;
            foreach (var step in record.StepResults)
            {
                n++; tests++;
                var tc = new XElement("testcase",
                    new XAttribute("classname", record.TestName ?? "teszt"),
                    new XAttribute("name", $"{n:00}. {step.StepName}"),
                    new XAttribute("time", (step.Duration?.TotalSeconds ?? 0).ToString("0.###", inv)));

                if (step.Status == TestStatus.Failed)
                {
                    failures++;
                    var msg = string.IsNullOrWhiteSpace(step.Message) ? "A lépés hibás." : step.Message!;
                    tc.Add(new XElement("failure", new XAttribute("message", msg), msg));
                }
                else if (step.Status is TestStatus.Skipped or TestStatus.NotRun)
                {
                    skipped++;
                    tc.Add(new XElement("skipped"));
                }
                suite.Add(tc);
            }

            suite.SetAttributeValue("tests", tests);
            suite.SetAttributeValue("failures", failures);
            suite.SetAttributeValue("skipped", skipped);
            root.Add(suite);
            totalTests += tests; totalFailures += failures;
        }

        root.SetAttributeValue("tests", totalTests);
        root.SetAttributeValue("failures", totalFailures);

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(full);
    }

    // ===================== ARGUMENTUMOK =====================

    private static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? inlineValue = null;
            var eq = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=') : -1;
            if (eq > 0) { inlineValue = arg[(eq + 1)..]; arg = arg[..eq]; }

            string? Value()
            {
                if (inlineValue is not null) return inlineValue;
                if (i + 1 < args.Length) return args[++i];
                o.Error ??= $"A(z) {arg} kapcsolóhoz érték kell.";
                return null;
            }

            switch (arg.ToLowerInvariant())
            {
                case "--cli": break;
                case "--run": o.Run = Value(); break;
                case "--pack": o.Pack = Value(); break;
                case "--report": o.Report = Value(); break;
                case "--junit": o.Junit = Value(); break;
                case "--browser": o.Browser = Value(); break;
                case "--screenshots": o.Screenshots = Value(); break;
                case "--headless": o.Headless = true; break;
                case "--email": o.Email = true; break;
                case "--help": case "-h": case "-?": o.Help = true; break;
                case "--var":
                    var v = Value();
                    if (v is null) break;
                    var sep = v.IndexOf('=');
                    if (sep <= 0) { o.Error ??= $"A --var kapcsoló alakja név=érték (kapott: {v})."; break; }
                    o.Vars.Add((v[..sep].Trim(), v[(sep + 1)..]));
                    break;
                default:
                    o.Error ??= $"Ismeretlen kapcsoló: {args[i]}";
                    break;
            }
        }

        if (o.Run is not null && o.Pack is not null)
            o.Error ??= "A --run és a --pack egyszerre nem adható meg.";
        if (o.Vars.Count > 0 && o.Pack is not null)
            o.Error ??= "A --var csak a --run mellett használható (csomagnál a tesztek saját változói érvényesek).";
        if (o.Browser is not null && o.Pack is not null)
            o.Error ??= "A --browser csak a --run mellett használható (a csomag a saját böngészőjét használja).";

        return o;
    }

    private static void PrintUsage(Action<string> log)
    {
        log("AT Studio parancssori futtató");
        log("");
        log("  ATStudio.Cli.exe --run <teszt.xml>  [kapcsolók]");
        log("  ATStudio.Cli.exe --pack <csomag>    [kapcsolók]");
        log("");
        log("Kapcsolók:");
        log("  --report <fájl>       riport mentése (.html vagy .pdf); csomagnál tesztenként külön fájl");
        log("  --junit <fájl>        JUnit XML eredmény (Jenkins, Azure DevOps)");
        log("  --var név=érték       változó felülírása (többször is megadható, csak --run mellett)");
        log("  --browser <név>       Chrome, Firefox vagy Edge (csak --run mellett)");
        log("  --headless            Web teszt ablak nélkül");
        log("  --screenshots <mappa> a képernyőképek mappája (csak erre a futásra)");
        log("  --email               riport-email küldése a Beállítások szerint");
        log("  --help                ez a súgó");
        log("");
        log("A teszt megadható elérési úttal vagy a mentett tesztek mappájában lévő fájlnévvel.");
        log("A csomag megadható fájlnévvel, elérési úttal vagy a csomag nevével.");
        log("");
        log("Kilépési kód: 0 = sikeres, 1 = hibás teszt/lépés, 2 = használati vagy futtatási hiba.");
    }
}
