using System.Linq;
using System.IO;

namespace AT.Infrastructure;

/// <summary>
/// Az adatmappák (futások, riportok, kategóriák, ütemezések) feloldása egy helyen, hogy a
/// szolgáltatások ne külön-külön számolgassák az útvonalakat. Alapértelmezett hely:
///
///   Dokumentumok\AT Studio\runs\        testrun_*.json   (futtatási rekordok)
///   Dokumentumok\AT Studio\reports\     *.html           (futásonként mentett riportok)
///   Dokumentumok\AT Studio\categories\  test-categories.json
///   Dokumentumok\AT Studio\schedules\   scheduled-tasks.json
///
/// Mindegyik külön felülírható a Beállítások → Mappák részen.
/// </summary>
public static class HistoryFolders
{
    public const string RunsFolderName = "runs";
    public const string ReportsFolderName = "reports";
    public const string CategoriesFolderName = "categories";
    public const string SchedulesFolderName = "schedules";

    private const int CurrentLayoutVersion = 1;
    private static readonly object MigrationLock = new();

    /// <summary>Az alapértelmezett adat-gyökér: Dokumentumok\AT Studio.</summary>
    public static string DefaultRoot
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AT Studio");

    /// <summary>Az alapértelmezett adat-gyökér (a régi "Előzmények gyökérmappája" beállítás megszűnt).</summary>
    public static string ResolveRoot(ISettingsService settingsService)
    {
        EnsureMigrated(settingsService);
        return DefaultRoot;
    }

    /// <summary>Egy adat-típus tényleges mappája: a külön megadott útvonal, ha van, különben az
    /// alapértelmezett gyökér megfelelő almappája.</summary>
    public static string ResolveFolder(ISettingsService settingsService, string? overridePath, string subfolderName, bool create = true)
    {
        EnsureMigrated(settingsService);

        var path = string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(DefaultRoot, subfolderName)
            : overridePath;

        if (create)
            Directory.CreateDirectory(path);
        return path;
    }

    public static string RunsFolder(ISettingsService s, bool create = true)
        => ResolveFolder(s, s.Current.RunsFolderPath, RunsFolderName, create);

    public static string ReportsFolder(ISettingsService s, bool create = true)
        => ResolveFolder(s, s.Current.ReportsFolderPath, ReportsFolderName, create);

    public static string CategoriesFolder(ISettingsService s, bool create = true)
        => ResolveFolder(s, s.Current.CategoriesFolderPath, CategoriesFolderName, create);

    public static string SchedulesFolder(ISettingsService s, bool create = true)
        => ResolveFolder(s, s.Current.SchedulesFolderPath, SchedulesFolderName, create);

    /// <summary>
    /// Átmeneti megoldás a régi "Előzmények gyökérmappája" beállításról. A frissítés utáni első
    /// használatkor (egyszer) a régi gyökér (a megadott mappa, vagy az Asztal) adatait a négy
    /// mappa saját beállításába "rögzíti", így a meglévő futások, riportok, kategóriák és
    /// ütemezések ugyanott maradnak, ahol eddig voltak, és semmi nem vész el:
    ///  - ha a régi gyökeret a felhasználó kifejezetten megadta, mind a négy mappa oda mutat tovább;
    ///  - ha az Asztal volt az alap, csak azok a mappák rögzítődnek, ahol már van adat.
    /// Ami így üres marad, az az új alapértelmezett helyre (Dokumentumok\AT Studio) kerül.
    /// A régi lapos szerkezetű fájlokat (a gyökérben) az almappába helyezi.
    /// </summary>
    public static void EnsureMigrated(ISettingsService settingsService)
    {
        lock (MigrationLock)
        {
            var settings = settingsService.Current;
            if (settings.FolderLayoutVersion >= CurrentLayoutVersion)
                return;

            settings.FolderLayoutVersion = CurrentLayoutVersion;

            try
            {
                var explicitRoot = !string.IsNullOrWhiteSpace(settings.TestHistoryFolderPath);
                var legacyRoot = explicitRoot
                    ? settings.TestHistoryFolderPath!
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

                if (Directory.Exists(legacyRoot))
                {
                    MigrateLegacyRunsAndCategories(legacyRoot);
                    MigrateLegacyFile(legacyRoot, "scheduled-tasks.json", SchedulesFolderName);
                }

                settings.RunsFolderPath = Pin(settings.RunsFolderPath, legacyRoot, RunsFolderName, explicitRoot);
                settings.ReportsFolderPath = Pin(settings.ReportsFolderPath, legacyRoot, ReportsFolderName, explicitRoot);
                settings.CategoriesFolderPath = Pin(settings.CategoriesFolderPath, legacyRoot, CategoriesFolderName, explicitRoot);
                settings.SchedulesFolderPath = Pin(settings.SchedulesFolderPath, legacyRoot, SchedulesFolderName, explicitRoot);
                settings.TestHistoryFolderPath = null;
            }
            catch
            {
                // Az átállás hibája (pl. zárolt fájl) ne akadályozza az indulást.
            }

            _ = settingsService.SaveAsync();
        }
    }

    private static string? Pin(string? current, string legacyRoot, string subfolderName, bool explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(current))
            return current;

        var path = Path.Combine(legacyRoot, subfolderName);
        if (explicitRoot)
            return path;

        return Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() ? path : null;
    }

    /// <summary>Visszaadja (és létrehozza) a gyökér adott almappáját.</summary>
    public static string EnsureSubfolder(string root, string subfolderName)
    {
        var path = Path.Combine(root, subfolderName);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Áthelyezi a régi, a gyökérben lévő futtatási rekordokat és kategória-fájlt az almappákba.</summary>
    public static void MigrateLegacyRunsAndCategories(string root)
    {
        if (!Directory.Exists(root))
            return;

        var legacyRuns = Directory.EnumerateFiles(root, "testrun_*.json").ToList();
        if (legacyRuns.Count > 0)
        {
            var runsFolder = EnsureSubfolder(root, RunsFolderName);
            foreach (var file in legacyRuns)
                MoveIfFree(file, Path.Combine(runsFolder, Path.GetFileName(file)));
        }

        MigrateLegacyFile(root, "test-categories.json", CategoriesFolderName);
    }

    /// <summary>Egy gyökérben lévő fájl áthelyezése az adott almappába, ha ott még nincs ilyen.</summary>
    public static void MigrateLegacyFile(string root, string fileName, string subfolderName)
    {
        var oldPath = Path.Combine(root, fileName);
        if (!File.Exists(oldPath))
            return;

        var folder = EnsureSubfolder(root, subfolderName);
        MoveIfFree(oldPath, Path.Combine(folder, fileName));
    }

    private static void MoveIfFree(string source, string destination)
    {
        if (File.Exists(destination))
            return;

        File.Move(source, destination);
    }
}