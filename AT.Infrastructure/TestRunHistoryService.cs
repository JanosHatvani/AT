using System.Linq;
using System.IO;
using System.Text.Json;

namespace AT.Infrastructure;

/// <summary>
/// Fájl-alapú history-tárolás: minden futtatás egy önálló JSON fájlba kerül az
/// előzmény-mappa "runs" almappájába ("testrun_" prefixszel), a hozzá tartozó HTML riport
/// pedig automatikusan a "reports" almappába (lásd HistoryFolders).
/// </summary>
public sealed class TestRunHistoryService : ITestRunHistoryService
{
    private const string FilePrefix = "testrun_";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ISettingsService _settingsService;
    private readonly ITestReportService _reportService;

    public TestRunHistoryService(ISettingsService settingsService, ITestReportService reportService)
    {
        _settingsService = settingsService;
        _reportService = reportService;
    }

    private string ResolveRoot()
    {
        var root = HistoryFolders.ResolveRoot(_settingsService);
        HistoryFolders.MigrateLegacyRunsAndCategories(root);
        return root;
    }

    private string RunsFolder() => Path.Combine(ResolveRoot(), HistoryFolders.RunsFolderName);
    private string ReportsFolder() => Path.Combine(ResolveRoot(), HistoryFolders.ReportsFolderName);

    public async Task SaveRunAsync(TestRunRecord record)
    {
        var root = ResolveRoot();
        var runsFolder = HistoryFolders.EnsureSubfolder(root, HistoryFolders.RunsFolderName);

        var stem = $"{record.StartedAt:yyyyMMdd_HHmmss}_{record.Id}";
        var fullPath = Path.Combine(runsFolder, $"{FilePrefix}{stem}.json");

        var json = JsonSerializer.Serialize(record, JsonOptions);
        await File.WriteAllTextAsync(fullPath, json);

        await TrySaveReportAsync(root, record, stem);
    }

    // A HTML riportot a futtatás mentésekor automatikusan elkészíti a "reports" mappába.
    // A riport hibája (pl. zárolt/elérhetetlen mappa) nem akadályozhatja meg a futtatási
    // rekord mentését, ezért itt minden kivételt lenyelünk.
    private async Task TrySaveReportAsync(string root, TestRunRecord record, string stem)
    {
        try
        {
            var reportsFolder = HistoryFolders.EnsureSubfolder(root, HistoryFolders.ReportsFolderName);
            var html = _reportService.GenerateHtml(record);
            var fileName = $"{SanitizeFileName(record.TestName)}_{stem}.html";
            await File.WriteAllTextAsync(Path.Combine(reportsFolder, fileName), html);
        }
        catch
        {
            // Szándékosan üres — lásd fent.
        }
    }

    public async Task<IReadOnlyList<TestRunRecord>> GetAllRunsAsync()
    {
        var folder = RunsFolder();
        if (!Directory.Exists(folder))
            return Array.Empty<TestRunRecord>();

        var results = new List<TestRunRecord>();

        foreach (var file in Directory.EnumerateFiles(folder, $"{FilePrefix}*.json"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file);
                var record = JsonSerializer.Deserialize<TestRunRecord>(json, JsonOptions);
                if (record is not null)
                    results.Add(record);
            }
            catch
            {
                // Sérült/olvashatatlan egyedi rekord esetén kihagyjuk, nem szakítjuk
                // meg a teljes lista betöltését emiatt.
            }
        }

        return results.OrderByDescending(r => r.StartedAt).ToList();
    }

    public Task DeleteRunAsync(string id)
    {
        var runsFolder = RunsFolder();
        if (Directory.Exists(runsFolder))
        {
            var match = Directory.EnumerateFiles(runsFolder, $"{FilePrefix}*.json")
                .FirstOrDefault(f => f.Contains(id, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
                File.Delete(match);
        }

        // A futtatáshoz automatikusan mentett riport is törlődik.
        var reportsFolder = ReportsFolder();
        if (Directory.Exists(reportsFolder))
        {
            try
            {
                var report = Directory.EnumerateFiles(reportsFolder, "*.html")
                    .FirstOrDefault(f => f.Contains(id, StringComparison.OrdinalIgnoreCase));

                if (report is not null)
                    File.Delete(report);
            }
            catch
            {
                // A riport törlésének hibája ne akadályozza a rekord törlését.
            }
        }

        return Task.CompletedTask;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? "").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (cleaned.Length == 0)
            cleaned = "teszt";
        return cleaned.Length > 50 ? cleaned[..50] : cleaned;
    }
}
