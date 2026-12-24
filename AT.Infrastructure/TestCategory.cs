using System.IO;
using System.Linq;
using System.Text.Json;
using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>
/// Egy teszt-kategória (pl. "Vevői megrendelés", "Betárolás") — a tesztek (Web/Desktop/
/// Mobil lépéssorok és az ebből létrehozott ütemezések) ebbe sorolhatók be, hogy az
/// Ütemezett feladatok és Előzmények nézeteken platform+kategória szerint lehessen szűrni.
/// </summary>
public sealed class TestCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>A kategória saját neve (alkategóriánál csak a név, a szülő nélkül).</summary>
    public string Name { get; set; } = "";

    /// <summary>A szülő kategória azonosítója; null = főkategória.</summary>
    public string? ParentId { get; set; }

    /// <summary>Teljes név a szülőkkel, pl. "Számlázás › Bejövő". A szolgáltatás tölti ki betöltéskor és
    /// minden módosítás után, nem kerül a fájlba. Ezt kell megjeleníteni mindenhol (választók, riport, szűrők).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName { get; set; } = "";

    /// <summary>Hányadik szinten van a fában (0 = főkategória).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Depth { get; set; }

    /// <summary>Mely platformokon (Web/Desktop/Android) választható ez a kategória a teszt
    /// létrehozásakor. Legalább egy elemet kell tartalmaznia.</summary>
    public List<AutomationTarget> AllowedTargets { get; set; } = new();

    /// <summary>
    /// A ComboBox (Web/Desktop/Mobil "Kategória" választó) néhány esetben a kiválasztott
    /// (de nem legördített) állapot megjelenítésénél nem a DisplayMemberPath-ot, hanem az
    /// elem ToString()-ját használja — enélkül a felülírás nélkül a teljes típusnév
    /// ("AT.Infrastructure.TestCategory") jelenne meg a mezőben kiválasztás után.
    /// </summary>
    public override string ToString() => string.IsNullOrEmpty(DisplayName) ? Name : DisplayName;

    /// <summary>A legmélyebb szint indexe: 0 = főkategória, 1 = alkategória, 2 = csoport (összesen 3 szint).</summary>
    public const int MaxDepth = 2;
}

public interface ITestCategoryService
{
    /// <summary>A memóriában tartott, betöltött kategóriák.</summary>
    IReadOnlyList<TestCategory> Categories { get; }

    Task LoadAsync();
    Task SaveAsync();

    Task AddAsync(TestCategory category);
    Task UpdateAsync(TestCategory category);
    Task DeleteAsync(string id);

    /// <summary>Az adott platformon választható kategóriák — ezt használja a Web/Desktop/Mobil
    /// nézetek kategória-választója, illetve az Ütemezett feladatok/Előzmények szűrője.</summary>
    IReadOnlyList<TestCategory> GetCategoriesForTarget(AutomationTarget target);

    /// <summary>Igaz, ha a kategória maga az ancestorId, vagy annak (bármilyen mélységű) alkategóriája.
    /// A szűrők így a főkategória választásakor az alkategóriák elemeit is mutatják.</summary>
    bool IsSameOrDescendant(string? categoryId, string ancestorId);
}

/// <summary>
/// A kategóriákat egyetlen JSON-fájlban tárolja — ugyanazt a mintát követi, mint a
/// ScheduledTaskService. Ha még nincs egyetlen kategória sem (pl. friss telepítés), az
/// első LoadAsync automatikusan létrehoz egy "Általános" alap-kategóriát minden
/// platformra érvényesként, hogy a kategória-választás kötelező volta ne akassza el
/// azonnal a használatot.
/// </summary>
public sealed class TestCategoryService : ITestCategoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly ISettingsService _settingsService;
    private readonly List<TestCategory> _categories = new();

    public IReadOnlyList<TestCategory> Categories => _categories;

    public TestCategoryService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    private string ResolveFilePath()
    {
        // A mappa külön megadható a Beállításokban; a régi (lapos) szerkezetet a HistoryFolders migrálja.
        var folder = HistoryFolders.CategoriesFolder(_settingsService);
        return Path.Combine(folder, "test-categories.json");
    }

    public async Task LoadAsync()
    {
        _categories.Clear();

        var path = ResolveFilePath();
        if (File.Exists(path))
        {
            try
            {
                await using var stream = File.OpenRead(path);
                var loaded = await JsonSerializer.DeserializeAsync<List<TestCategory>>(stream, JsonOptions);
                if (loaded is not null)
                    _categories.AddRange(loaded);
            }
            catch (Exception)
            {
                // Sérült/olvashatatlan fájl esetén üres listával indulunk — az alábbi
                // alap-kategória létrehozás ilyenkor is lefut, hogy a program használható maradjon.
            }
        }

        if (_categories.Count == 0)
        {
            _categories.Add(new TestCategory
            {
                Name = "Általános",
                AllowedTargets = new List<AutomationTarget> { AutomationTarget.Web, AutomationTarget.Desktop, AutomationTarget.Android }
            });
            Rebuild();
            await SaveAsync();
            return;
        }

        Rebuild();
    }

    /// <summary>Rendbe teszi a fát: érvénytelen/ciklikus szülőket főkategóriává alakít, fa-sorrendbe rendezi a listát
    /// (szülő, alatta a gyerekei, testvérek között névsorban), és kitölti a DisplayName/Depth értékeket.</summary>
    private void Rebuild()
    {
        foreach (var category in _categories)
            if (string.IsNullOrWhiteSpace(category.ParentId))
                category.ParentId = null;

        var byId = new Dictionary<string, TestCategory>();
        foreach (var category in _categories)
            byId.TryAdd(category.Id, category);

        foreach (var category in _categories)
        {
            if (category.ParentId is not null && (category.ParentId == category.Id || !byId.ContainsKey(category.ParentId)))
                category.ParentId = null;
        }

        foreach (var category in _categories)
        {
            var seen = new HashSet<string> { category.Id };
            var parentId = category.ParentId;
            while (parentId is not null)
            {
                if (!seen.Add(parentId))
                {
                    category.ParentId = null;
                    break;
                }

                parentId = byId.TryGetValue(parentId, out var parent) ? parent.ParentId : null;
            }
        }

        var ordered = new List<TestCategory>(_categories.Count);

        // Legfeljebb 3 szint (MaxDepth). Ennél mélyebb (régi vagy importált) elemek a legmélyebb megengedett
        // szintre kerülnek, ugyanazon szülő alá, hogy semmi ne vesszen el.
        void Walk(string? origParentId, string? effParentId, int effDepth, string prefix)
        {
            var children = _categories
                .Where(c => c.ParentId == origParentId)
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            foreach (var category in children)
            {
                category.ParentId = effParentId;
                category.Depth = effDepth;
                category.DisplayName = prefix + category.Name;
                ordered.Add(category);

                if (effDepth < TestCategory.MaxDepth)
                    Walk(category.Id, category.Id, effDepth + 1, category.DisplayName + " › ");
                else
                    Walk(category.Id, effParentId, effDepth, prefix);
            }
        }

        Walk(null, null, 0, "");

        _categories.Clear();
        _categories.AddRange(ordered);
    }

    public bool IsSameOrDescendant(string? categoryId, string ancestorId)
    {
        var current = categoryId;
        var guard = 0;
        while (!string.IsNullOrEmpty(current) && guard++ < 64)
        {
            if (current == ancestorId)
                return true;

            current = _categories.FirstOrDefault(c => c.Id == current)?.ParentId;
        }

        return false;
    }

    public async Task SaveAsync()
    {
        var path = ResolveFilePath();
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, _categories, JsonOptions);
    }

    public async Task AddAsync(TestCategory category)
    {
        _categories.Add(category);
        Rebuild();
        await SaveAsync();
    }

    public async Task UpdateAsync(TestCategory category)
    {
        var index = _categories.FindIndex(c => c.Id == category.Id);
        if (index >= 0)
            _categories[index] = category;
        else
            _categories.Add(category);

        Rebuild();
        await SaveAsync();
    }

    public async Task DeleteAsync(string id)
    {
        var removed = _categories.FirstOrDefault(c => c.Id == id);
        if (removed is not null)
        {
            // Az alkategóriák eggyel feljebb kerülnek (a törölt szülőjéhez), nem vesznek el.
            foreach (var child in _categories.Where(c => c.ParentId == id))
                child.ParentId = removed.ParentId;
        }

        _categories.RemoveAll(c => c.Id == id);
        Rebuild();
        await SaveAsync();
    }

    public IReadOnlyList<TestCategory> GetCategoriesForTarget(AutomationTarget target)
        => _categories.Where(c => c.AllowedTargets.Contains(target)).ToList();
}
