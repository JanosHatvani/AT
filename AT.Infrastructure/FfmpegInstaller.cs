using System.IO.Compression;
using System.Net.Http;

namespace AT.Infrastructure;

/// <summary>
/// Az ffmpeg letöltése és telepítése a felhasználó saját mappájába (%AppData%\AT\tools\ffmpeg.exe) — admin jog nem kell.
/// A VideoRecorder.FindFfmpeg ezt a helyet is ellenőrzi, ezért telepítés után külön beállítás nem szükséges.
/// </summary>
public static class FfmpegInstaller
{
    /// <summary>Windows 64 bites ffmpeg build (BtbN, a legfrissebb kiadás). Ha a hivatkozás megváltozna, itt kell átírni.</summary>
    public const string DownloadUrl =
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

    public static string InstallFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AT", "tools");

    public static string InstalledPath => Path.Combine(InstallFolder, "ffmpeg.exe");

    /// <summary>
    /// Letölti a zip-et, kicsomagolja belőle az ffmpeg.exe-t. A <paramref name="progress"/> 0..1 közötti értéket jelent
    /// (a letöltés a haladás 90%-a), a <paramref name="status"/> a felhasználónak szóló szöveg.
    /// </summary>
    public static async Task InstallAsync(IProgress<double> progress, IProgress<string> status, CancellationToken ct)
    {
        Directory.CreateDirectory(InstallFolder);
        var tempZip = Path.Combine(Path.GetTempPath(), "atstudio_ffmpeg_" + Guid.NewGuid().ToString("N") + ".zip");

        try
        {
            status.Report("Letöltés…");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ATStudio");
                using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(tempZip);

                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total is > 0)
                    {
                        progress.Report(0.9 * read / total.Value);
                        status.Report($"Letöltés… {read / 1048576} / {total.Value / 1048576} MB");
                    }
                    else
                    {
                        status.Report($"Letöltés… {read / 1048576} MB");
                    }
                }
            }

            status.Report("Kicsomagolás…");
            progress.Report(0.92);

            using (var zip = ZipFile.OpenRead(tempZip))
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.FirstOrDefault(e => e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("A letöltött csomagban nincs ffmpeg.exe.");

                entry.ExtractToFile(InstalledPath, overwrite: true);

                var license = zip.Entries.FirstOrDefault(e => e.Name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase));
                license?.ExtractToFile(Path.Combine(InstallFolder, "ffmpeg-LICENSE.txt"), overwrite: true);
            }

            progress.Report(1);
            status.Report("Kész.");
        }
        finally
        {
            try { File.Delete(tempZip); } catch { /* ideiglenes fájl */ }
        }
    }
}
