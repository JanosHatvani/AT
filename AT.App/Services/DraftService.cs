using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AT.App.Views;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>A szerkesztés alatt álló teszt pillanatképe (modulonként egy).</summary>
public sealed record DraftSnapshot(
    string Name,
    string Description,
    string? CategoryId,
    IReadOnlyList<TestStep> Steps,
    IReadOnlyList<TestVariable> Variables,
    string? FilePath);

/// <summary>
/// Automatikus mentés (piszkozat) és helyreállítás. A Web/Desktop/Mobil modul szerkesztés alatt álló
/// tesztjét 10 másodpercenként a piszkozat-mappába menti, ha változott az utolsó mentés/betöltés óta.
/// Ha az alkalmazás összeomlik (vagy mentés nélkül zárják be), a következő indításkor felajánlja a
/// visszatöltést. Mentéskor, betöltéskor és "Új teszt"-nél a piszkozat törlődik.
/// A piszkozat-mappa: %LocalAppData%\AT Studio\Drafts
/// </summary>
public sealed class DraftService
{
    public static DraftService Instance { get; } = new();

    private sealed class Participant
    {
        public required AutomationTarget Target { get; init; }
        public required string Label { get; init; }
        public required Func<DraftSnapshot> Capture { get; init; }
        public required Action<TestSuiteFile, string?> Restore { get; init; }
        public string? BaselineSignature { get; set; }
        public string? LastWrittenSignature { get; set; }
    }

    private readonly List<Participant> _participants = new();
    private ITestSuiteFileService? _fileService;
    private DispatcherTimer? _timer;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static string DraftFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AT Studio", "Drafts");

    public void Configure(ITestSuiteFileService fileService) => _fileService = fileService;

    /// <summary>A modul ViewModel-je a konstruktorában regisztrálja magát.</summary>
    public void Register(AutomationTarget target, string label, Func<DraftSnapshot> capture, Action<TestSuiteFile, string?> restore)
    {
        _participants.RemoveAll(p => p.Target == target);
        _participants.Add(new Participant
        {
            Target = target,
            Label = label,
            Capture = capture,
            Restore = restore,
            BaselineSignature = Signature(Empty())
        });
    }

    /// <summary>
    /// A jelenlegi állapot "tiszta" (mentve/betöltve/üres): a piszkozat törlődik, és a jelenlegi
    /// állapot lesz a viszonyítási alap. A modul a Mentés, Betöltés és Új teszt után hívja.
    /// </summary>
    public void MarkClean(AutomationTarget target)
    {
        var p = _participants.FirstOrDefault(x => x.Target == target);
        if (p is null)
            return;

        try { p.BaselineSignature = Signature(p.Capture()); }
        catch { p.BaselineSignature = Signature(Empty()); }

        p.LastWrittenSignature = null;
        DeleteDraft(target);
    }

    /// <summary>Indításkor: felajánlja a megmaradt piszkozatok visszatöltését, majd elindítja az automatikus mentést.</summary>
    public async Task RestoreAndStartAsync()
    {
        try
        {
            foreach (var p in _participants.ToList())
                await TryRestoreAsync(p);
        }
        catch
        {
            // a helyreállítás hibája ne akadályozza az indulást
        }

        Start();
    }

    private async Task TryRestoreAsync(Participant p)
    {
        var path = DraftPath(p.Target);
        if (_fileService is null || !File.Exists(path))
            return;

        TestSuiteFile file;
        try
        {
            file = await _fileService.LoadAsync(path, p.Target);
        }
        catch
        {
            DeleteDraft(p.Target);
            return;
        }

        if (file.Steps.Count == 0)
        {
            DeleteDraft(p.Target);
            return;
        }

        var name = string.IsNullOrWhiteSpace(file.Name) ? "(névtelen teszt)" : file.Name;
        var when = file.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd. HH:mm");

        var restore = ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Mentetlen munka helyreállítása",
            $"{p.Label}: „{name}” — {file.Steps.Count} lépés, automatikusan mentve: {when}.\n\n" +
            "Az alkalmazás a mentés előtt leállt. Visszatöltöd ezt a tesztet?\n(Elvetés esetén a piszkozat törlődik.)",
            confirmButtonText: "Visszatöltés",
            isDestructive: false);

        if (!restore)
        {
            DeleteDraft(p.Target);
            return;
        }

        string? originalPath = null;
        try
        {
            var pathFile = DraftPath(p.Target) + ".path";
            if (File.Exists(pathFile))
                originalPath = File.ReadAllText(pathFile).Trim();
        }
        catch { /* nem kritikus */ }

        p.Restore(file, string.IsNullOrWhiteSpace(originalPath) ? null : originalPath);

        // A visszatöltött állapot továbbra is "mentetlen" a lemezen lévő fájlhoz képest, ezért a
        // piszkozat megmarad; az alap az üres állapot, így a következő ciklus újra elmenti.
        p.BaselineSignature = Signature(Empty());
        p.LastWrittenSignature = null;
    }

    private void Start()
    {
        if (_timer is not null)
            return;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Flush();
        _timer.Start();
    }

    /// <summary>Azonnali mentés (időzítő és kilépés hívja).</summary>
    public void Flush()
    {
        if (_fileService is null)
            return;

        foreach (var p in _participants)
        {
            try
            {
                var snapshot = p.Capture();
                var signature = Signature(snapshot);

                // Nincs mit menteni: üres, vagy megegyezik az utolsó mentéssel/betöltéssel
                if ((snapshot.Steps.Count == 0 && string.IsNullOrWhiteSpace(snapshot.Name)) || signature == p.BaselineSignature)
                {
                    if (p.LastWrittenSignature is not null)
                    {
                        DeleteDraft(p.Target);
                        p.LastWrittenSignature = null;
                    }
                    continue;
                }

                if (signature == p.LastWrittenSignature)
                    continue;

                Directory.CreateDirectory(DraftFolder);
                var path = DraftPath(p.Target);

                // Szinkron várakozás: a mentés kis XML, és kilépéskor is meg kell várni.
                _fileService.SaveAsync(path, p.Target, snapshot.Steps, snapshot.Name, snapshot.CategoryId, snapshot.Description, snapshot.Variables)
                    .GetAwaiter().GetResult();

                var pathFile = path + ".path";
                if (string.IsNullOrWhiteSpace(snapshot.FilePath))
                    TryDelete(pathFile);
                else
                    File.WriteAllText(pathFile, snapshot.FilePath);

                p.LastWrittenSignature = signature;
            }
            catch
            {
                // az automatikus mentés hibája sosem zavarhatja a munkát
            }
        }
    }

    private static DraftSnapshot Empty() =>
        new("", "", null, Array.Empty<TestStep>(), Array.Empty<TestVariable>(), null);

    private static string Signature(DraftSnapshot s)
    {
        var json = JsonSerializer.Serialize(new { s.Name, s.Description, s.CategoryId, s.Steps, s.Variables }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static string DraftPath(AutomationTarget target) => Path.Combine(DraftFolder, $"{target}.draft.xml");

    private static void DeleteDraft(AutomationTarget target)
    {
        var path = DraftPath(target);
        TryDelete(path);
        TryDelete(path + ".path");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* nem kritikus */ }
    }
}
