using System.Linq;
using System.Collections.Concurrent;
using System.IO;

namespace AT.Infrastructure;

/// <summary>
/// Az "Előzmények" (TestHistoryFolderPath) gyökérmappa almappa-szerkezete — egy helyen,
/// hogy a szolgáltatások ne külön-külön számolgassák az útvonalakat:
///
///   &lt;gyökér&gt;\runs\        testrun_*.json   (futtatási rekordok)
///   &lt;gyökér&gt;\reports\     *.html           (futásonként automatikusan mentett riportok)
///   &lt;gyökér&gt;\categories\  test-categories.json
///   &lt;gyökér&gt;\schedules\   scheduled-tasks.json
///
/// A régi, lapos szerkezetben (minden fájl a gyökérben) mentett fájlokat az első
/// használatkor áthelyezi az új almappába, így az eddigi adatok nem vesznek el.
/// </summary>
public static class HistoryFolders
{
    public const string RunsFolderName = "runs";
    public const string ReportsFolderName = "reports";
    public const string CategoriesFolderName = "categories";
    public const string SchedulesFolderName = "schedules";

    private static readonly ConcurrentDictionary<string, bool> MigratedRoots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A beállított gyökér, vagy ha üres, az Asztal.</summary>
    public static string ResolveRoot(ISettingsService settingsService)
    {
        var folder = settingsService.Current.TestHistoryFolderPath;
        return string.IsNullOrWhiteSpace(folder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : folder;
    }

    /// <summary>Egy adat-típus tényleges mappája: a külön megadott útvonal, ha van, különben a
    /// gyökér megfelelő almappája. A régi, lapos szerkezetű fájlokat csak az alapértelmezett
    /// helyre migrálja (külön megadott mappába nem nyúl).</summary>
    public static string ResolveFolder(ISettingsService settingsService, string? overridePath, string subfolderName, bool create = true)
    {
        string path;
        if (string.IsNullOrWhiteSpace(overridePath))
        {
            var root = ResolveRoot(settingsService);
            MigrateLegacyRunsAndCategories(root);
            path = Path.Combine(root, subfolderName);
        }
        else
        {
            path = overridePath;
        }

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

    /// <summary>Visszaadja (és létrehozza) a gyökér adott almappáját.</summary>
    public static string EnsureSubfolder(string root, string subfolderName)
    {
        var path = Path.Combine(root, subfolderName);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Áthelyezi a régi, a gyökérben lévő futtatási rekordokat és kategória-fájlt az új
    /// almappákba (gyökerenként csak egyszer fut le). A scheduled-tasks.json áthelyezése
    /// SZÁNDÉKOSAN nincs itt — azt a ScheduledTaskService átállításával együtt kell
    /// megtenni (lásd MigrateLegacyFile), különben a feladatok eltűnnének.
    /// </summary>
    public static void MigrateLegacyRunsAndCategories(string root)
    {
        if (!MigratedRoots.TryAdd(root, true))
            return;

        try
        {
            if (!Directory.Exists(root))
                return;

            var runsFolder = EnsureSubfolder(root, RunsFolderName);
            foreach (var file in Directory.EnumerateFiles(root, "testrun_*.json").ToList())
                MoveIfFree(file, Path.Combine(runsFolder, Path.GetFileName(file)));

            MigrateLegacyFile(root, "test-categories.json", CategoriesFolderName);
        }
        catch
        {
            // Az áthelyezés hibája (pl. zárolt fájl) ne akadályozza az indulást — a következő
            // indításkor újra próbálja, a szolgáltatás addig is az új helyen dolgozik.
            MigratedRoots.TryRemove(root, out _);
        }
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