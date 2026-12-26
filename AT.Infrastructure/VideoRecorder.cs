using System.Diagnostics;

namespace AT.Infrastructure;

/// <summary>
/// Képernyő-videófelvétel futás közben az ffmpeg segítségével (gdigrab, az elsődleges képernyő).
/// Csak akkor készül felvétel, ha a Beállításokban be van kapcsolva; ha az ffmpeg nem található,
/// a futás zavartalanul megy tovább, és a hívó megkapja a hiba szövegét.
/// </summary>
public sealed class VideoRecorder : IDisposable
{
    private Process? _process;
    private string? _ffmpegPath;

    // Fejezetjelölők: a lépések kezdete a felvételhez képest.
    private readonly Stopwatch _procWatch = new();
    private TimeSpan _videoOffset;
    private readonly List<VideoChapter> _chapters = new();
    private TimeSpan _endElapsed;

    /// <summary>Egy lépés a videóban: mikor kezdődött (a videó elejétől) és hibás lett-e.</summary>
    public sealed class VideoChapter
    {
        public required int StepIndex { get; init; }
        public required string Title { get; init; }
        public required TimeSpan RawStart { get; init; }
        public TimeSpan Start { get; set; }
        public bool Failed { get; set; }
    }

    /// <summary>A rögzített lépés-időpontok (a felvétel leállítása után a videó idejében).</summary>
    public IReadOnlyList<VideoChapter> Chapters => _chapters;

    /// <summary>A fejezetlista szöveges változata (mm:ss  ✔/✖ lépés) — a videó mellett, ".fejezetek.txt" néven.</summary>
    public string? ChaptersFilePath { get; private set; }

    /// <summary>A kész felvétel fájlja (a Start után ismert).</summary>
    public string? FilePath { get; private set; }

    public bool IsRecording => _process is { HasExited: false };

    /// <summary>Az ffmpeg keresése: beállított útvonal → az alkalmazás mappája → PATH.</summary>
    public static string? FindFfmpeg(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var p = configuredPath.Trim().Trim('"');
            if (Directory.Exists(p))
                p = Path.Combine(p, "ffmpeg.exe");
            if (File.Exists(p))
                return p;
        }

        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local))
            return local;

        // Az alkalmazásból letöltött/telepített példány (%AppData%\AT\tools).
        if (File.Exists(FfmpegInstaller.InstalledPath))
            return FfmpegInstaller.InstalledPath;

        var tools = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe");
        if (File.Exists(tools))
            return tools;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { /* hibás PATH-elem */ }
        }

        return null;
    }

    /// <summary>A beállított mappa (üres esetén Dokumentumok\AT Studio\Videók).</summary>
    public static string ResolveFolder(AppSettings settings)
    {
        var folder = string.IsNullOrWhiteSpace(settings.VideoFolderPath)
            ? Path.Combine(HistoryFolders.DefaultRoot, "Videók")
            : settings.VideoFolderPath.Trim();

        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Elindítja a felvételt, ha be van kapcsolva. Visszatérés: null, ha minden rendben van vagy ki van kapcsolva;
    /// egyébként a hiba szövege (a futást ez nem akadályozza).
    /// </summary>
    public string? TryStart(AppSettings settings, string testName)
    {
        // Minden futás elején kitakarítjuk a lejárt videókat (a felvétel kikapcsolt állapotában is).
        CleanupOld(settings);

        if (settings.VideoMode == VideoRecordMode.Never)
            return null;

        try
        {
            var ffmpeg = FindFfmpeg(settings.FfmpegPath);
            if (ffmpeg is null)
                return "A videófelvételhez az ffmpeg.exe nem található. Add meg az útvonalát a Beállításokban, vagy tedd az alkalmazás mellé.";

            var folder = ResolveFolder(settings);
            var safeName = string.Concat((string.IsNullOrWhiteSpace(testName) ? "futas" : testName.Trim())
                .Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            FilePath = Path.Combine(folder, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");

            // A minőség a fájlméretet a képkockaszámmal és a tömörítéssel szabályozza (CRF: nagyobb = kisebb fájl);
            // a felbontást NEM csökkentjük, a felvétel mindig a képernyő teljes méretén készül.
            // Képernyőtartalomnál (kevés mozgás) a veryfast + magas CRF a szokásos ultrafast-nál sokkal kisebb fájlt ad.
            var (fps, crf) = settings.VideoQuality switch
            {
                VideoQuality.Small => (5, 34),
                VideoQuality.High => (10, 26),
                _ => (8, 30)
            };

            var psi = new ProcessStartInfo(ffmpeg)
            {
                // Páros felbontás kell az yuv420p-hez, ezért a scale szűrő (a méretet csak szükség esetén 1 képponttal igazítja).
                Arguments = $"-y -f gdigrab -framerate {fps} -i desktop -vf \"scale=trunc(iw/2)*2:trunc(ih/2)*2\" " +
                            $"-c:v libx264 -preset veryfast -crf {crf} -pix_fmt yuv420p \"{FilePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            _process = Process.Start(psi);
            if (_process is null)
                return "Az ffmpeg nem indítható.";

            // A kimenetet el kell nyelni, különben a puffer megtelik és az ffmpeg megáll.
            _ffmpegPath = ffmpeg;
            _procWatch.Restart();
            _videoOffset = TimeSpan.Zero;

            // Az ffmpeg indulása és az első képkocka között eltelik némi idő; az "Output #0" sor az indulás végét jelzi,
            // ehhez igazítjuk a lépések időpontjait, hogy a jelölők a videóban pontosabban essenek a lépésekre.
            var offsetSet = false;
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!offsetSet && e.Data is { } line && line.StartsWith("Output #0", StringComparison.Ordinal))
                {
                    offsetSet = true;
                    _videoOffset = _procWatch.Elapsed;
                }
            };
            _process.OutputDataReceived += (_, _) => { };
            _process.BeginErrorReadLine();
            _process.BeginOutputReadLine();
            return null;
        }
        catch (Exception ex)
        {
            _process = null;
            FilePath = null;
            return "A videófelvétel nem indítható: " + ex.Message;
        }
    }

    /// <summary>
    /// Törli az AT Studio által készített, <see cref="AppSettings.VideoRetentionDays"/> napnál régebbi videókat a videómappából.
    /// Csak a saját elnevezésű fájlokhoz nyúl (…_20261221_183015.mp4), más fájlhoz soha. Visszatérés: a törölt fájlok száma.
    /// </summary>
    public static int CleanupOld(AppSettings settings)
    {
        if (settings.VideoRetentionDays <= 0)
            return 0;

        var deleted = 0;
        try
        {
            var folder = string.IsNullOrWhiteSpace(settings.VideoFolderPath)
                ? Path.Combine(HistoryFolders.DefaultRoot, "Videók")
                : settings.VideoFolderPath.Trim();

            if (!Directory.Exists(folder))
                return 0;

            var limit = DateTime.Now.AddDays(-settings.VideoRetentionDays);
            foreach (var file in Directory.EnumerateFiles(folder, "*.mp4"))
            {
                try
                {
                    if (!OwnFileName.IsMatch(Path.GetFileName(file)))
                        continue;

                    if (File.GetLastWriteTime(file) < limit)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch
                {
                    // zárolt vagy nem törölhető fájl — kihagyjuk, a törlés nem akaszthatja meg a futást
                }
            }
        }
        catch
        {
            // a takarítás sosem buktathatja el a futást
        }

        return deleted;
    }

    private static readonly System.Text.RegularExpressions.Regex OwnFileName =
        new(@"_\d{8}_\d{6}\.mp4$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Egy lépés kezdetének rögzítése (fejezetjelölő). Ha nincs felvétel, nem csinál semmit.</summary>
    public void MarkStep(int stepIndex, string title)
    {
        if (_process is null)
            return;

        lock (_chapters)
            _chapters.Add(new VideoChapter { StepIndex = stepIndex, Title = title, RawStart = _procWatch.Elapsed });
    }

    /// <summary>A futás végén: megjelöli a hibás lépések fejezeteit (a lépések sorszáma a lépéslistában).</summary>
    public void MarkFailedSteps(IEnumerable<int> failedStepIndexes)
    {
        var failed = failedStepIndexes.ToHashSet();
        lock (_chapters)
        {
            foreach (var chapter in _chapters.Where(ch => failed.Contains(ch.StepIndex)))
                chapter.Failed = true;
        }
    }

    /// <summary>Rövid összegzés az értesítéshez: az első hibás lépés ideje a videóban (üres, ha nincs hiba vagy fejezet).</summary>
    public string ChapterSummary
    {
        get
        {
            var first = _chapters.FirstOrDefault(ch => ch.Failed);
            return first is null
                ? ""
                : $"\nElső hibás lépés a videóban: {FormatTime(first.Start)} — {first.Title}" + (ChaptersFilePath is null ? "" : "\nFejezetlista: " + ChaptersFilePath);
        }
    }

    private static string FormatTime(TimeSpan time)
        => time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";

    private void ComputeChapterTimes()
    {
        lock (_chapters)
        {
            foreach (var chapter in _chapters)
                chapter.Start = chapter.RawStart > _videoOffset ? chapter.RawStart - _videoOffset : TimeSpan.Zero;
        }
    }

    // Szöveges fejezetlista a videó mellé + beágyazott fejezetek az MP4-be (a lejátszók fejezetmenüje; a hibás lépések "✖" jelzéssel).
    private async Task WriteChaptersAsync(string videoPath)
    {
        List<VideoChapter> chapters;
        lock (_chapters)
            chapters = _chapters.OrderBy(ch => ch.Start).ToList();

        if (chapters.Count == 0)
            return;

        try
        {
            var lines = chapters.Select(ch => $"{FormatTime(ch.Start)}  {(ch.Failed ? "✖ HIBA" : "✔")}  {ch.Title}");
            var listPath = Path.ChangeExtension(videoPath, ".fejezetek.txt");
            await File.WriteAllLinesAsync(listPath, lines, new System.Text.UTF8Encoding(true));
            ChaptersFilePath = listPath;
        }
        catch { /* a fejezetlista sosem buktathatja el a futást */ }

        if (_ffmpegPath is null)
            return;

        try
        {
            var total = _endElapsed > _videoOffset ? _endElapsed - _videoOffset : TimeSpan.Zero;
            var meta = new System.Text.StringBuilder(";FFMETADATA1\n");
            for (var i = 0; i < chapters.Count; i++)
            {
                var start = (long)chapters[i].Start.TotalMilliseconds;
                var end = i + 1 < chapters.Count ? (long)chapters[i + 1].Start.TotalMilliseconds : (long)Math.Max(total.TotalMilliseconds, start + 1000);
                if (end <= start)
                    end = start + 1;

                var title = (chapters[i].Failed ? "✖ HIBA — " : "✔ ") + chapters[i].Title;
                title = title.Replace("\\", "\\\\").Replace("=", "\\=").Replace(";", "\\;").Replace("#", "\\#").Replace("\n", " ").Replace("\r", " ");
                meta.Append("[CHAPTER]\nTIMEBASE=1/1000\nSTART=").Append(start).Append("\nEND=").Append(end).Append("\ntitle=").Append(title).Append('\n');
            }

            var metaPath = Path.ChangeExtension(videoPath, ".meta.tmp");
            var tempVideo = Path.ChangeExtension(videoPath, ".chapters.tmp.mp4");
            await File.WriteAllTextAsync(metaPath, meta.ToString(), new System.Text.UTF8Encoding(false));

            var psi = new ProcessStartInfo(_ffmpegPath)
            {
                Arguments = $"-y -i \"{videoPath}\" -i \"{metaPath}\" -map 0 -map_metadata 1 -map_chapters 1 -c copy \"{tempVideo}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            using var process = Process.Start(psi);
            if (process is not null)
            {
                process.ErrorDataReceived += (_, _) => { };
                process.OutputDataReceived += (_, _) => { };
                process.BeginErrorReadLine();
                process.BeginOutputReadLine();

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await process.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { try { process.Kill(true); } catch { } }

                if (process.HasExited && process.ExitCode == 0 && File.Exists(tempVideo) && new FileInfo(tempVideo).Length > 0)
                    File.Move(tempVideo, videoPath, overwrite: true);
            }

            try { File.Delete(metaPath); } catch { }
            try { if (File.Exists(tempVideo)) File.Delete(tempVideo); } catch { }
        }
        catch { /* ha a beágyazás nem sikerül, marad a szöveges lista */ }
    }

    /// <summary>Leállítja a felvételt (az ffmpeg szabályosan lezárja a fájlt). A kész fájl útját adja vissza, vagy null-t.</summary>
    /// <param name="keep">Hamis esetén a felvétel törlődik (pl. „csak hiba esetén” módban a sikeres futásé).</param>
    public async Task<string?> StopAsync(bool keep = true)
    {
        var process = _process;
        _process = null;
        if (process is null)
            return null;

        _endElapsed = _procWatch.Elapsed;

        try
        {
            if (!process.HasExited)
            {
                try { await process.StandardInput.WriteAsync("q"); await process.StandardInput.FlushAsync(); }
                catch { /* már leállt */ }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await process.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { try { process.Kill(true); } catch { } }
            }
        }
        catch { /* a felvétel leállítása sosem buktathatja el a futást */ }
        finally
        {
            process.Dispose();
        }

        if (FilePath is null || !File.Exists(FilePath))
            return null;

        if (!keep)
        {
            try { File.Delete(FilePath); } catch { /* ha nem törölhető, marad */ }
            return null;
        }

        ComputeChapterTimes();
        await WriteChaptersAsync(FilePath);

        return FilePath;
    }

    public void Dispose()
    {
        try { _process?.Kill(true); } catch { }
        _process?.Dispose();
        _process = null;
    }
}
