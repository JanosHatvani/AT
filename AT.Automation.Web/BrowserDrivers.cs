using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AT.Automation.Web;

/// <summary>A böngésző/meghajtó páros állapota.</summary>
public enum DriverState
{
    /// <summary>Minden rendben: a böngésző és a hozzá illő meghajtó is megvan.</summary>
    Ok,

    /// <summary>A böngésző nincs telepítve ezen a gépen.</summary>
    BrowserMissing,

    /// <summary>A böngésző megvan, de a meghajtója (chromedriver / msedgedriver / geckodriver) nincs telepítve.</summary>
    DriverMissing,

    /// <summary>A meghajtó főverziója nem egyezik a böngészőével — frissíteni kell.</summary>
    VersionMismatch
}

/// <summary>Egy böngésző és meghajtója állapota (a Beállítások „Böngészők és meghajtók” része ezt jeleníti meg).</summary>
public sealed record BrowserSetupStatus(
    BrowserType Browser,
    string DisplayName,
    string? BrowserPath,
    string? BrowserVersion,
    string? DriverPath,
    string? DriverVersion,
    DriverState State,
    string Message);

/// <summary>
/// A Web teszteléshez szükséges böngészők és meghajtók (chromedriver, msedgedriver, geckodriver) ellenőrzése és telepítése.
/// A meghajtókat az AT Studio a felhasználó saját mappájába (%AppData%\AT\drivers) tölti le — admin jog nem kell.
/// A böngésző indítása előtt a <see cref="RequireDriverDirectory"/> ellenőrzi az állapotot, és ha valami hiányzik,
/// érthető hibaüzenettel áll meg (a Selenium Manager automatikus letöltésére nem támaszkodunk).
/// </summary>
public static class BrowserDrivers
{
    public static string InstallFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AT", "drivers");

    public static string DisplayName(BrowserType browser) => browser switch
    {
        BrowserType.Chrome => "Chrome",
        BrowserType.Edge => "Edge",
        BrowserType.Firefox => "Firefox",
        _ => browser.ToString()
    };

    public static string DriverFileName(BrowserType browser) => browser switch
    {
        BrowserType.Chrome => "chromedriver.exe",
        BrowserType.Edge => "msedgedriver.exe",
        BrowserType.Firefox => "geckodriver.exe",
        _ => throw new NotSupportedException()
    };

    // ---------- állapot ----------

    public static BrowserSetupStatus GetStatus(BrowserType browser)
    {
        var name = DisplayName(browser);
        var browserPath = FindBrowser(browser);
        var browserVersion = browserPath is null ? null : ReadBrowserVersion(browserPath);

        var driverPath = FindDriver(browser);
        var driverVersion = driverPath is null ? null : ReadDriverVersion(driverPath);

        if (browserPath is null)
        {
            return new BrowserSetupStatus(browser, name, null, null, driverPath, driverVersion, DriverState.BrowserMissing,
                $"A(z) {name} böngésző nincs telepítve ezen a gépen. Telepítsd a böngészőt, utána a Beállítások → Böngészők és meghajtók résznél telepítsd a meghajtóját.");
        }

        if (driverPath is null)
        {
            return new BrowserSetupStatus(browser, name, browserPath, browserVersion, null, null, DriverState.DriverMissing,
                $"A(z) {name} meghajtója ({DriverFileName(browser)}) nincs telepítve. Előbb telepíteni kell: Beállítások → Böngészők és meghajtók → „Meghajtó letöltése és telepítése”.");
        }

        // Chrome/Edge: a meghajtó főverziójának egyeznie kell a böngészőével. (A geckodriver nem verzió-kötött.)
        if (browser != BrowserType.Firefox
            && Major(browserVersion) is { } bm && Major(driverVersion) is { } dm && bm != dm)
        {
            return new BrowserSetupStatus(browser, name, browserPath, browserVersion, driverPath, driverVersion, DriverState.VersionMismatch,
                $"A(z) {name} meghajtója ({driverVersion}) nem egyezik a böngésző verziójával ({browserVersion}). " +
                "Frissítsd: Beállítások → Böngészők és meghajtók → „Meghajtó letöltése és telepítése”.");
        }

        return new BrowserSetupStatus(browser, name, browserPath, browserVersion, driverPath, driverVersion, DriverState.Ok, "Rendben.");
    }

    /// <summary>
    /// A meghajtó mappája a böngésző indításához. Ha a böngésző vagy a meghajtó hiányzik, vagy nem illik össze,
    /// <see cref="InvalidOperationException"/>-t dob a teendőt leíró (magyar) üzenettel.
    /// </summary>
    public static string RequireDriverDirectory(BrowserType browser)
    {
        var status = GetStatus(browser);
        if (status.State != DriverState.Ok || status.DriverPath is null)
            throw new InvalidOperationException(status.Message);

        return Path.GetDirectoryName(status.DriverPath)!;
    }

    // ---------- keresés ----------

    private static string? FindBrowser(BrowserType browser)
    {
        // 1. Windows-regisztráció (App Paths) — ez találja meg a nem szokásos helyre telepített böngészőt is.
        var exeName = browser switch
        {
            BrowserType.Chrome => "chrome.exe",
            BrowserType.Edge => "msedge.exe",
            _ => "firefox.exe"
        };

        if (OperatingSystem.IsWindows())
        {
            var registered = FindInRegistry(exeName, browser);
            if (registered is not null)
                return registered;
        }

        // 2. szokásos telepítési helyek
        var pf = Environment.GetEnvironmentVariable("ProgramFiles");
        var pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");

        var candidates = new List<string?>();
        switch (browser)
        {
            case BrowserType.Chrome:
                candidates.Add(Combine(pf, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Combine(local, "Google", "Chrome", "Application", "chrome.exe"));
                break;
            case BrowserType.Edge:
                candidates.Add(Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"));
                candidates.Add(Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"));
                break;
            case BrowserType.Firefox:
                candidates.Add(Combine(pf, "Mozilla Firefox", "firefox.exe"));
                candidates.Add(Combine(pf86, "Mozilla Firefox", "firefox.exe"));
                candidates.Add(Combine(local, "Mozilla Firefox", "firefox.exe"));
                break;
        }

        return candidates.FirstOrDefault(p => p is not null && File.Exists(p));
    }

    [SupportedOSPlatform("windows")]
    private static string? FindInRegistry(string exeName, BrowserType browser)
    {
        var appPathKeys = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\" + exeName
        };

        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);

                    foreach (var keyPath in appPathKeys)
                    {
                        using var key = baseKey.OpenSubKey(keyPath);
                        var value = key?.GetValue(null) as string;
                        value = value?.Trim().Trim('"');
                        if (!string.IsNullOrEmpty(value) && File.Exists(value))
                            return value;
                    }

                    // Firefox: a Mozilla saját bejegyzése (aktuális verzió → Main → PathToExe)
                    if (browser == BrowserType.Firefox)
                    {
                        using var mozilla = baseKey.OpenSubKey(@"SOFTWARE\Mozilla\Mozilla Firefox");
                        var current = mozilla?.GetValue("CurrentVersion") as string;
                        if (!string.IsNullOrEmpty(current))
                        {
                            using var main = baseKey.OpenSubKey($@"SOFTWARE\Mozilla\Mozilla Firefox\{current}\Main");
                            var path = (main?.GetValue("PathToExe") as string)?.Trim().Trim('"');
                            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                                return path;
                        }
                    }
                }
                catch
                {
                    // a regisztrációs hivatal nem olvasható — megyünk tovább a következőre
                }
            }
        }

        return null;
    }

    private static string? Combine(string? root, params string[] parts)
        => string.IsNullOrEmpty(root) ? null : Path.Combine(new[] { root }.Concat(parts).ToArray());

    private static string? FindDriver(BrowserType browser)
    {
        var exe = DriverFileName(browser);

        var own = Path.Combine(InstallFolder, exe);
        if (File.Exists(own))
            return own;

        var beside = Path.Combine(AppContext.BaseDirectory, exe);
        if (File.Exists(beside))
            return beside;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { /* hibás PATH-elem */ }
        }

        return null;
    }

    private static string? ReadBrowserVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return FirstNonEmpty(info.ProductVersion, info.FileVersion);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadDriverVersion(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path, "--version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(psi);
            if (process is null)
                return null;

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(true); } catch { }
                return null;
            }

            var m = Regex.Match(output.GetAwaiter().GetResult(), @"\d+(\.\d+)+");
            return m.Success ? m.Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static int? Major(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;

        var m = Regex.Match(version, @"^\d+");
        return m.Success && int.TryParse(m.Value, out var n) ? n : null;
    }

    // ---------- telepítés ----------

    /// <summary>Letölti és telepíti a böngészőhöz illő meghajtót a <see cref="InstallFolder"/> mappába.</summary>
    public static async Task InstallAsync(BrowserType browser, IProgress<double> progress, IProgress<string> status, CancellationToken ct)
    {
        var name = DisplayName(browser);
        var browserPath = FindBrowser(browser);

        // A chromedriver/msedgedriver a böngésző verziójához kötött, ezért ott a böngésző kell. A geckodriver nem verzió-kötött.
        if (browserPath is null && browser != BrowserType.Firefox)
            throw new InvalidOperationException($"A(z) {name} böngésző nincs telepítve, ezért a meghajtó sem telepíthető. Előbb telepítsd a böngészőt.");

        var version = browserPath is null ? null : ReadBrowserVersion(browserPath);
        Directory.CreateDirectory(InstallFolder);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ATStudio");

        var tempZip = Path.Combine(Path.GetTempPath(), "atstudio_driver_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            status.Report($"A(z) {name} meghajtójának keresése…");
            progress.Report(0.05);

            var urls = browser switch
            {
                BrowserType.Chrome => await ResolveChromeUrlsAsync(http, version, ct),
                BrowserType.Edge => await ResolveEdgeUrlsAsync(http, version, ct),
                BrowserType.Firefox => await ResolveFirefoxUrlsAsync(http, ct),
                _ => throw new NotSupportedException()
            };

            await DownloadFirstAvailableAsync(http, urls, tempZip, progress, status, ct);

            status.Report("Kicsomagolás…");
            progress.Report(0.95);

            var exe = DriverFileName(browser);
            using (var zip = ZipFile.OpenRead(tempZip))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals(exe, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"A letöltött csomagban nincs {exe}.");

                try
                {
                    entry.ExtractToFile(Path.Combine(InstallFolder, exe), overwrite: true);
                }
                catch (IOException)
                {
                    throw new InvalidOperationException(
                        $"A(z) {exe} használatban van (fut egy teszt vagy meghajtó-folyamat). Zárd be, és próbáld újra.");
                }
            }

            progress.Report(1);
            status.Report("Kész.");
        }
        finally
        {
            try { File.Delete(tempZip); } catch { /* ideiglenes fájl */ }
        }
    }

    private static async Task<List<string>> ResolveChromeUrlsAsync(HttpClient http, string? browserVersion, CancellationToken ct)
    {
        var major = Major(browserVersion);
        var urls = new List<string>();

        // 1. a böngésző főverziójához tartozó legfrissebb meghajtó (Chrome for Testing)
        try
        {
            var json = await http.GetStringAsync(
                "https://googlechromelabs.github.io/chrome-for-testing/latest-versions-per-milestone-with-downloads.json", ct);
            using var doc = JsonDocument.Parse(json);
            if (major is not null
                && doc.RootElement.GetProperty("milestones").TryGetProperty(major.Value.ToString(), out var milestone))
            {
                AddChromeDriverUrl(milestone, urls);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* tovább a tartalék forrásra */ }

        // 2. tartalék: a legfrissebb stabil kiadás meghajtója
        if (urls.Count == 0)
        {
            try
            {
                var json = await http.GetStringAsync(
                    "https://googlechromelabs.github.io/chrome-for-testing/last-known-good-versions-with-downloads.json", ct);
                using var doc = JsonDocument.Parse(json);
                AddChromeDriverUrl(doc.RootElement.GetProperty("channels").GetProperty("Stable"), urls);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* lent kezeljük */ }
        }

        if (urls.Count == 0)
            throw new InvalidOperationException("A chromedriver letöltési címe nem érhető el (internetkapcsolat?).");

        return urls;
    }

    private static void AddChromeDriverUrl(JsonElement versionNode, List<string> urls)
    {
        if (!versionNode.TryGetProperty("downloads", out var downloads)
            || !downloads.TryGetProperty("chromedriver", out var list))
            return;

        foreach (var item in list.EnumerateArray())
        {
            if (item.GetProperty("platform").GetString() == "win64")
            {
                var url = item.GetProperty("url").GetString();
                if (!string.IsNullOrEmpty(url))
                    urls.Add(url);
            }
        }
    }

    private static readonly string[] EdgeHosts =
    {
        "https://msedgedriver.microsoft.com",
        "https://msedgedriver.azureedge.net"
    };

    private static async Task<List<string>> ResolveEdgeUrlsAsync(HttpClient http, string? browserVersion, CancellationToken ct)
    {
        var urls = new List<string>();

        // 1. pontosan a böngésző verziójának megfelelő meghajtó
        if (!string.IsNullOrEmpty(browserVersion))
            foreach (var host in EdgeHosts)
                urls.Add($"{host}/{browserVersion}/edgedriver_win64.zip");

        // 2. a főverzió legfrissebb meghajtója (a LATEST_RELEASE_<főverzió>_WINDOWS fájlból)
        var major = Major(browserVersion);
        if (major is not null)
        {
            foreach (var host in EdgeHosts)
            {
                try
                {
                    var bytes = await http.GetByteArrayAsync($"{host}/LATEST_RELEASE_{major}_WINDOWS", ct);
                    var text = (bytes.Length > 1 && bytes[0] == 0xFF && bytes[1] == 0xFE
                        ? Encoding.Unicode.GetString(bytes)
                        : Encoding.UTF8.GetString(bytes)).Trim('\uFEFF', '\r', '\n', ' ', '\0');

                    if (Regex.IsMatch(text, @"^\d+(\.\d+)+$"))
                    {
                        foreach (var h in EdgeHosts)
                            urls.Add($"{h}/{text}/edgedriver_win64.zip");
                        break;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* következő szerver */ }
            }
        }

        return urls.Distinct().ToList();
    }

    private static async Task<List<string>> ResolveFirefoxUrlsAsync(HttpClient http, CancellationToken ct)
    {
        var urls = new List<string>();
        try
        {
            var json = await http.GetStringAsync("https://api.github.com/repos/mozilla/geckodriver/releases/latest", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var assetName = asset.GetProperty("name").GetString() ?? "";
                if (assetName.EndsWith("win64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    var url = asset.GetProperty("browser_download_url").GetString();
                    if (!string.IsNullOrEmpty(url))
                        urls.Add(url);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* lent kezeljük */ }

        if (urls.Count == 0)
            throw new InvalidOperationException("A geckodriver letöltési címe nem érhető el (internetkapcsolat, vagy a GitHub korlátozza a lekérdezést).");

        return urls;
    }

    private static async Task DownloadFirstAvailableAsync(
        HttpClient http, List<string> urls, string destination, IProgress<double> progress, IProgress<string> status, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            try
            {
                status.Report("Letöltés…");
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(destination);

                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total is > 0)
                    {
                        progress.Report(0.1 + 0.8 * read / total.Value);
                        status.Report($"Letöltés… {read / 1048576} / {Math.Max(1, total.Value / 1048576)} MB");
                    }
                    else
                    {
                        status.Report($"Letöltés… {read / 1048576} MB");
                    }
                }

                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                last = ex;   // próbáljuk a következő címet
            }
        }

        throw new InvalidOperationException(
            "A meghajtó letöltése nem sikerült" + (last is null ? "." : ": " + last.Message), last);
    }
}
