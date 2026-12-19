using System.Diagnostics;
using System.IO;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public sealed record ReportExportResult(bool Success, string Message, string? FilePath);

/// <summary>
/// Egy futás riportjának exportálása HTML vagy PDF fájlba (a fájltípust a mentési párbeszédablakban
/// választott kiterjesztés dönti el). A PDF-et a gépen lévő Microsoft Edge (vagy Chrome) készíti
/// fej nélküli módban a HTML-ből — külön csomag vagy telepítés nem kell.
/// </summary>
public static class ReportExporter
{
    /// <returns>Null, ha a felhasználó megszakította a mentést.</returns>
    public static async Task<ReportExportResult?> ExportAsync(TestRunRecord record, ITestReportService reportService, string? testName)
    {
        var baseName = string.IsNullOrWhiteSpace(testName) ? "riport" : $"{Sanitize(testName!)}-riport";

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Riport exportálása",
            Filter = "HTML fájl (*.html)|*.html|PDF fájl (*.pdf)|*.pdf",
            FilterIndex = 1,
            DefaultExt = ".html",
            FileName = baseName
        };

        if (dialog.ShowDialog() != true)
            return null;

        var result = await WriteAsync(record, reportService, dialog.FileName);
        if (result.Success && result.FilePath is not null)
            Open(result.FilePath);
        return result;
    }

    /// <summary>
    /// Riport írása a megadott útvonalra, párbeszédablak és megnyitás nélkül (a parancssori futtató is ezt használja).
    /// A fájltípust a kiterjesztés dönti el: .pdf → PDF, minden más → HTML.
    /// </summary>
    public static async Task<ReportExportResult> WriteAsync(TestRunRecord record, ITestReportService reportService, string path)
    {
        var isPdf = string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);

            var html = reportService.GenerateHtml(record);

            if (!isPdf)
            {
                await File.WriteAllTextAsync(path, html);
                return new ReportExportResult(true, "Riport elmentve (HTML).", path);
            }

            var error = await TryWritePdfAsync(html, path);
            if (error is not null)
                return new ReportExportResult(false, error, null);

            return new ReportExportResult(true, "Riport elmentve (PDF).", path);
        }
        catch (Exception ex)
        {
            return new ReportExportResult(false, $"Riport exportálása sikertelen: {ex.Message}", null);
        }
    }

    private static async Task<string?> TryWritePdfAsync(string html, string pdfPath)
    {
        var browser = FindBrowser();
        if (browser is null)
            return "PDF-exporthoz Microsoft Edge vagy Google Chrome szükséges, de egyik sem található. Mentsd HTML-ként, és nyomtasd PDF-be a böngészőből.";

        var folder = Path.GetDirectoryName(pdfPath) ?? Path.GetTempPath();
        var tempHtml = Path.Combine(folder, $"~at-riport-{Guid.NewGuid():N}.html");
        var profile = Path.Combine(Path.GetTempPath(), "AT Studio", "pdf-profile-" + Guid.NewGuid().ToString("N"));

        try
        {
            await File.WriteAllTextAsync(tempHtml, html);
            if (File.Exists(pdfPath))
                File.Delete(pdfPath);

            var info = new ProcessStartInfo(browser)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("--headless=new");
            info.ArgumentList.Add("--disable-gpu");
            info.ArgumentList.Add("--no-pdf-header-footer");
            info.ArgumentList.Add("--allow-file-access-from-files");
            info.ArgumentList.Add("--user-data-dir=" + profile);
            info.ArgumentList.Add("--print-to-pdf=" + pdfPath);
            info.ArgumentList.Add(new Uri(tempHtml).AbsoluteUri);

            using var process = Process.Start(info);
            if (process is null)
                return "A PDF-készítő böngésző nem indult el.";

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* már leállt */ }
                return "A PDF készítése túl sokáig tartott, megszakítva.";
            }

            return File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 0
                ? null
                : "A PDF nem készült el. Próbáld HTML-ként menteni, és nyomtasd PDF-be a böngészőből.";
        }
        finally
        {
            TryDelete(tempHtml);
            try { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); } catch { /* nem kritikus */ }
        }
    }

    private static string? FindBrowser()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new[]
        {
            Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { /* a megnyitás nem kritikus */ }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* nem kritikus */ }
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}
