using System.IO;
using System.Net.Sockets;
using AT.App.Models;
using AT.Core.Models;
using AT.Infrastructure;
using MailKit;
using MailKit.Security;
using MimeKit;

namespace AT.App.Services;

public interface IEmailNotificationService
{
    // Riport-email egy ütemezett futtatásról. A Beállítások "Mikor küldjön emailt" értéke
    // (csak hiba / mindig / csak siker) dönti el, hogy az adott eredménynél megy-e levél.
    // Nem dob kivételt: bool-t ad vissza, hogy elküldte-e (egy rossz SMTP-jelszó ne állítson
    // meg éjszakai futtatást).
    // abortReason: ha a futás nem fejeződött be rendesen (pl. a driver el sem indult),
    // az is hibásnak számít, akkor is, ha egyetlen lépés sem futott le hibával.
    Task<bool> SendRunReportAsync(TestRunRecord record, string? abortReason = null);

    // Rövid teszt email a Beállítások "Teszt email küldése" gombjához.
    Task<bool> SendTestEmailAsync();
}

/// <summary>
/// MailKit-alapú SMTP-küldés. NuGet: MailKit (az AT.App projektben).
/// </summary>
public sealed class EmailNotificationService : IEmailNotificationService
{
    private const int TimeoutMilliseconds = 20_000;

    private readonly ISettingsService _settingsService;
    private readonly ITestCategoryService _categoryService;
    private readonly INotificationService _notificationService;
    private readonly ITestReportService _reportService;

    public EmailNotificationService(
        ISettingsService settingsService,
        ITestCategoryService categoryService,
        INotificationService notificationService,
        ITestReportService reportService)
    {
        _settingsService = settingsService;
        _categoryService = categoryService;
        _notificationService = notificationService;
        _reportService = reportService;
    }

    public async Task<bool> SendRunReportAsync(TestRunRecord record, string? abortReason = null)
    {
        var settings = _settingsService.Current;

        if (!settings.EmailNotificationsEnabled)
            return false;

        var isFailure = record.HasFailures || !string.IsNullOrWhiteSpace(abortReason);

        var shouldSend = settings.EmailSendMode switch
        {
            EmailSendMode.Always => true,
            EmailSendMode.OnSuccessOnly => !isFailure,
            _ => isFailure
        };

        if (!shouldSend)
            return false;

        var subject = isFailure
            ? $"[AT Studio] Ütemezett teszt HIBÁVAL futott le: {record.TestName}"
            : $"[AT Studio] Ütemezett teszt sikeresen lefutott: {record.TestName}";

        // A teszt HTML-riportját csatoljuk a levélhez. Ha a riport generálása elromlik, a levél
        // akkor is kimegy (csatolmány nélkül) — az értesítés fontosabb, mint a melléklet.
        (string FileName, string Html)? attachment = null;
        try
        {
            var html = _reportService.GenerateHtml(record);
            attachment = (BuildReportFileName(record), html);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A riport csatolása kimaradt (generálási hiba): {ex.Message}", NotificationType.Warning);
        }

        var textBody = BuildReportBody(record, isFailure, abortReason);
        var failureShots = CollectFailureScreenshots(record);

        return await TrySendAsync(subject, textBody, attachment,
            failureShots.Count > 0 ? BuildHtmlBody(textBody, failureShots) : null, failureShots);
    }

    // A hibás lépések képernyőképei (csak a ténylegesen létező fájlok) — ezek kerülnek a levél törzsébe is.
    private static List<(string Cid, string Path, string Caption)> CollectFailureScreenshots(TestRunRecord record)
    {
        var result = new List<(string, string, string)>();
        var index = 0;
        foreach (var step in record.StepResults.Where(s => s.Status == TestStatus.Failed))
        {
            if (string.IsNullOrWhiteSpace(step.ScreenshotPath) || !File.Exists(step.ScreenshotPath))
                continue;

            index++;
            result.Add(($"hiba{index}", step.ScreenshotPath, step.StepName));
            if (index >= 10) // ne legyen óriási a levél, ha minden lépés hibás
                break;
        }
        return result;
    }

    private static string BuildHtmlBody(string textBody, List<(string Cid, string Path, string Caption)> shots)
    {
        Func<string, string> enc = System.Net.WebUtility.HtmlEncode;
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1f2937\">");
        sb.Append("<pre style=\"font-family:inherit;white-space:pre-wrap\">").Append(enc(textBody)).Append("</pre>");
        sb.Append("<h3 style=\"margin-top:20px\">Hibás lépések képernyőképei</h3>");
        foreach (var (cid, _, caption) in shots)
        {
            sb.Append("<p style=\"margin:14px 0 4px\"><b>").Append(enc(caption)).Append("</b></p>");
            sb.Append("<img src=\"cid:").Append(cid).Append("\" style=\"max-width:720px;border:1px solid #e3e7eb;border-radius:6px\" />");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static string BuildReportFileName(TestRunRecord record)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safeName = new string(record.TestName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrEmpty(safeName))
            safeName = "teszt";
        if (safeName.Length > 60)
            safeName = safeName[..60];

        return $"{safeName}-riport-{record.StartedAt:yyyyMMdd-HHmmss}.html";
    }

    public async Task<bool> SendTestEmailAsync()
    {
        const string subject = "[AT Studio] Teszt email";
        const string body = "Ez egy teszt email az AT Studio riport-email beállításainak ellenőrzésére.\r\n\r\nHa ezt megkaptad, az SMTP-beállítások helyesek.";
        return await TrySendAsync(subject, body);
    }

    private async Task<bool> TrySendAsync(
        string subject,
        string body,
        (string FileName, string Html)? attachment = null,
        string? htmlBody = null,
        IReadOnlyList<(string Cid, string Path, string Caption)>? inlineImages = null)
    {
        var settings = _settingsService.Current;

        if (string.IsNullOrWhiteSpace(settings.SmtpHost)
            || string.IsNullOrWhiteSpace(settings.EmailFrom)
            || string.IsNullOrWhiteSpace(settings.EmailRecipients))
        {
            _notificationService.Show("Riport-email kihagyva: az SMTP-beállítások hiányosak (Beállítások oldal).", NotificationType.Warning);
            return false;
        }

        var recipients = ParseRecipients(settings.EmailRecipients);
        if (recipients.Count == 0)
        {
            _notificationService.Show("Riport-email kihagyva: nincs érvényes címzett megadva.", NotificationType.Warning);
            return false;
        }

        MimeMessage message;
        try
        {
            message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(settings.EmailFrom.Trim()));
            foreach (var recipient in recipients)
                message.To.Add(MailboxAddress.Parse(recipient));
            message.Subject = subject;

            var builder = new BodyBuilder { TextBody = body };
            if (htmlBody is not null)
            {
                builder.HtmlBody = htmlBody;
                foreach (var (cid, path, _) in inlineImages ?? Array.Empty<(string, string, string)>())
                {
                    try
                    {
                        var image = builder.LinkedResources.Add(path, File.ReadAllBytes(path), MimeKit.ContentType.Parse("image/png"));
                        image.ContentId = cid;
                    }
                    catch (IOException)
                    {
                        // a kép menet közben elérhetetlenné vált — a levél kép nélkül is menjen ki
                    }
                }
            }
            if (attachment is { } file)
            {
                builder.Attachments.Add(
                    file.FileName,
                    System.Text.Encoding.UTF8.GetBytes(file.Html),
                    MimeKit.ContentType.Parse("text/html; charset=utf-8"));
            }
            message.Body = builder.ToMessageBody();
        }
        catch (ParseException)
        {
            _notificationService.Show("Riport-email kihagyva: érvénytelen feladó vagy címzett e-mail cím.", NotificationType.Warning);
            return false;
        }

        var host = settings.SmtpHost.Trim();
        var port = settings.SmtpPort <= 0 ? 587 : settings.SmtpPort;

        // Diagnosztikai napló a kapcsolat lépéseiről (a jelszó/titkos adatok kitakarva). Hiba esetén
        // innen látszik, melyik SMTP-lépésnél szakadt meg a kapcsolat.
        var logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AT Studio", "smtp-log.txt");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            using var protocolLogger = new ProtocolLogger(logPath) { RedactSecrets = true };
            using var client = new MailKit.Net.Smtp.SmtpClient(protocolLogger)
            {
                Timeout = TimeoutMilliseconds,
                // Az EHLO-ban küldött gépnév: a számítógép nevében lévő ékezet/speciális karakter
                // miatt egyes szerverek (pl. Gmail) bontják a kapcsolatot — fix, érvényes név kell.
                LocalDomain = "localhost",
                // Offline / szűrt hálózaton a tanúsítvány-visszavonás ellenőrzése is megszakíthatja a kézfogást.
                CheckCertificateRevocation = false
            };

            await client.ConnectAsync(host, port, ResolveSecurity(port, settings.SmtpUseSsl));

            if (!string.IsNullOrWhiteSpace(settings.SmtpUsername))
                await client.AuthenticateAsync(settings.SmtpUsername.Trim(), settings.SmtpPassword ?? "");

            await client.SendAsync(message);
            await client.DisconnectAsync(true);
            return true;
        }
        catch (MailKit.Security.AuthenticationException ex)
        {
            Fail($"Hitelesítési hiba — hibás felhasználónév/jelszó. Gmailnél/Office 365-nél alkalmazásjelszó kell. ({ex.Message})");
        }
        catch (MailKit.Net.Smtp.SmtpCommandException ex)
        {
            Fail($"Az SMTP-szerver elutasította a kérést ({(int)ex.StatusCode}): {ex.Message}");
        }
        catch (MailKit.Security.SslHandshakeException)
        {
            Fail("TLS/SSL kézfogás sikertelen. Ellenőrizd a portot és az SSL beállítást (587 = STARTTLS, 465 = SSL).");
        }
        catch (SocketException ex)
        {
            Fail($"Nem érhető el a szerver ({host}:{port}): {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            Fail($"Időtúllépés a szerverhez kapcsolódáskor ({host}:{port}). Tűzfal vagy rossz port?");
        }
        catch (Exception ex)
        {
            Fail($"{ex.Message} (SMTP-napló: {logPath})");
        }

        return false;
    }

    private void Fail(string reason)
        => _notificationService.Show($"Riport-email küldése sikertelen: {reason}", NotificationType.Warning);

    // 465 → implicit SSL; egyébként SSL bekapcsolva → STARTTLS (587);
    // SSL kikapcsolva → STARTTLS ha a szerver tudja, különben titkosítatlan.
    private static SecureSocketOptions ResolveSecurity(int port, bool useSsl)
    {
        if (port == 465)
            return SecureSocketOptions.SslOnConnect;

        return useSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.StartTlsWhenAvailable;
    }

    private static List<string> ParseRecipients(string raw)
    {
        return raw
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r.Contains('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string BuildReportBody(TestRunRecord record, bool isFailure, string? abortReason)
    {
        var categoryName = _categoryService.Categories.FirstOrDefault(c => c.Id == record.CategoryId)?.DisplayName;

        var lines = new List<string>
        {
            isFailure ? "Eredmény: HIBÁS" : "Eredmény: SIKERES",
            "",
            $"Teszt neve: {record.TestName}",
            $"Kategória: {(string.IsNullOrWhiteSpace(categoryName) ? "—" : categoryName)}",
            $"Modul: {TargetLabel(record.Target)}",
            $"Indult: {record.StartedAt:yyyy.MM.dd. HH:mm:ss}",
            $"Befejeződött: {record.FinishedAt:yyyy.MM.dd. HH:mm:ss}",
            $"Összegzés: {record.PassedCount}/{record.TotalSteps} sikeres, {record.FailedCount} hibás, {record.SkippedCount} kihagyva"
        };

        if (!string.IsNullOrWhiteSpace(record.VideoPath))
            lines.Add($"Videófelvétel: {record.VideoPath}");

        if (!string.IsNullOrWhiteSpace(abortReason))
        {
            lines.Add("");
            lines.Add($"A futtatás megszakadt / nem indult el: {abortReason}");
        }

        var failedSteps = record.StepResults.Where(s => s.Status == TestStatus.Failed).ToList();
        if (failedSteps.Count > 0)
        {
            lines.Add("");
            lines.Add("Hibás lépések:");
            foreach (var step in failedSteps)
            {
                var attemptSuffix = step.AttemptCount > 1 ? $" ({step.AttemptCount} próbálkozás után)" : "";
                lines.Add($"  - {step.StepName}{attemptSuffix}");
                if (!string.IsNullOrWhiteSpace(step.Message))
                    lines.Add($"    Hiba: {step.Message}");
            }
        }

        lines.Add("");
        lines.Add("Ez egy automatikus üzenet az AT Studio ütemezett futtatásától.");

        return string.Join("\r\n", lines);
    }

    private static string TargetLabel(AutomationTarget target) => target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        _ => target.ToString()
    };
}
