using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy legördülő-listás típusválasztó elem (érték + magyar felirat).</summary>
public sealed record TestVariableTypeOption(TestVariableType Type, string Label);

/// <summary>Egy változó szerkeszthető, megjeleníthető mása a felületen.</summary>
public sealed partial class TestVariableItem : ObservableObject
{
    public static IReadOnlyList<TestVariableTypeOption> TypeOptions { get; } = new[]
    {
        new TestVariableTypeOption(TestVariableType.Counter, "Számláló (futásonként nő)"),
        new TestVariableTypeOption(TestVariableType.DateTime, "Dátum / idő"),
        new TestVariableTypeOption(TestVariableType.Random, "Véletlen betű + szám"),
        new TestVariableTypeOption(TestVariableType.RandomNumber, "Véletlen szám"),
        new TestVariableTypeOption(TestVariableType.Uuid, "Egyedi azonosító (GUID)"),
        new TestVariableTypeOption(TestVariableType.Fixed, "Fix érték"),
        new TestVariableTypeOption(TestVariableType.Captured, "Futás közben kiolvasott (lépés tölti ki)")
    };

    private static readonly HashSet<string> DerivedNames = new()
    {
        nameof(Token), nameof(Preview), nameof(IsNameInvalid),
        nameof(IsCounter), nameof(IsDateTime), nameof(IsRandom), nameof(IsFixed), nameof(HasPrefixSuffix), nameof(IsSecretFixed), nameof(IsPlainFixed), nameof(ShowUnreadable),
        nameof(IsCaptured), nameof(HasCurrentValue), nameof(CurrentValueText)
    };

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private TestVariableType _type = TestVariableType.Counter;
    [ObservableProperty] private string? _prefix;
    [ObservableProperty] private string? _suffix;
    [ObservableProperty] private long _nextValue = 1;
    [ObservableProperty] private int _padding;
    [ObservableProperty] private string? _format;
    [ObservableProperty] private int _length = 6;
    [ObservableProperty] private string? _fixedValue;
    [ObservableProperty] private bool _isSecret;
    [ObservableProperty] private bool _secretUnreadable;
    [ObservableProperty] private string? _description;

    /// <summary>Csak futás közben kiolvasott változónál: a teszt megnyitott állapotában eddig kiolvasott érték (nem mentődik fájlba).</summary>
    [ObservableProperty] private string? _currentValue;

    public bool IsCaptured => Type == TestVariableType.Captured;
    public bool HasCurrentValue => IsCaptured && !string.IsNullOrEmpty(CurrentValue);
    public string CurrentValueText => HasCurrentValue
        ? "Most: " + CurrentValue
        : "Még nincs kiolvasott érték — az „Érték mentése változóba” lépés tölti ki futás közben.";

    /// <summary>A lépésekbe beírandó helyőrző, pl. {{cikkszam}}.</summary>
    public string Token => string.IsNullOrWhiteSpace(Name) ? "" : "{{" + Name.Trim() + "}}";

    /// <summary>Mintaérték: mit adna a változó, ha most futna a teszt.</summary>
    public string Preview => IsNameInvalid || IsCaptured ? "" : IsSecretFixed ? "Titkos érték: a riportban és a naplóban *** jelenik meg." : "Következő érték: " + TemplateRun.Preview(ToModel());

    public bool IsNameInvalid => !TemplateRun.IsValidName(Name);
    public bool IsCounter => Type == TestVariableType.Counter;
    public bool IsDateTime => Type == TestVariableType.DateTime;
    public bool IsRandom => Type is TestVariableType.Random or TestVariableType.RandomNumber;
    public bool IsFixed => Type == TestVariableType.Fixed;
    public bool IsSecretFixed => IsFixed && IsSecret;
    public bool IsPlainFixed => IsFixed && !IsSecret;
    public bool ShowUnreadable => IsSecretFixed && SecretUnreadable;
    public bool HasPrefixSuffix => Type is not (TestVariableType.Fixed or TestVariableType.Captured);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // Bármelyik szerkeszthető mező változása újraszámolja a származtatott értékeket.
        if (e.PropertyName is not null && !DerivedNames.Contains(e.PropertyName))
        {
            foreach (var name in DerivedNames)
                OnPropertyChanged(name);
        }
    }

    public TestVariable ToModel() => new()
    {
        Name = Name.Trim(),
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        Type = Type,
        Prefix = string.IsNullOrEmpty(Prefix) ? null : Prefix,
        Suffix = string.IsNullOrEmpty(Suffix) ? null : Suffix,
        NextValue = NextValue,
        Padding = Padding,
        Format = string.IsNullOrWhiteSpace(Format) ? null : Format.Trim(),
        Length = Length,
        FixedValue = FixedValue,
        IsSecret = IsFixed && IsSecret
    };

    public static TestVariableItem FromModel(TestVariable v) => new()
    {
        Name = v.Name,
        Description = v.Description,
        Type = v.Type,
        Prefix = v.Prefix,
        Suffix = v.Suffix,
        NextValue = v.NextValue,
        Padding = v.Padding,
        Format = v.Format,
        Length = v.Length,
        FixedValue = v.FixedValue,
        IsSecret = v.IsSecret,
        SecretUnreadable = v.SecretUnreadable
    };
}

/// <summary>
/// Egy teszt változóinak listája (Web / Desktop / Mobil nézetenként egy példány). A
/// VariablesEditor vezérlő ehhez kötődik; a nézetmodellek innen kérik le a futtatáshoz és a
/// mentéshez a változókat, és ide jelentik vissza a futás utáni számláló-állást.
/// </summary>
public sealed partial class TestVariablesViewModel : ObservableObject
{
    public ObservableCollection<TestVariableItem> Items { get; } = new();

    public bool HasItems => Items.Count > 0;
    public string Header => Items.Count == 0 ? "Változók" : $"Változók ({Items.Count})";

    public TestVariablesViewModel()
    {
        Items.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(Header));

            if (e.OldItems is not null)
                foreach (TestVariableItem old in e.OldItems)
                    old.PropertyChanged -= OnItemPropertyChanged;
            if (e.NewItems is not null)
                foreach (TestVariableItem added in e.NewItems)
                    added.PropertyChanged += OnItemPropertyChanged;

            RefreshCapturedNames();
        };
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TestVariableItem.Name) or nameof(TestVariableItem.Type))
            RefreshCapturedNames();
    }

    // ===================== FUTÁS KÖZBEN KIOLVASOTT VÁLTOZÓK =====================

    /// <summary>A „Futás közben kiolvasott” típusú változók nevei — az „Érték mentése változóba” lépés választólistája.</summary>
    public ObservableCollection<string> CapturedNames { get; } = new();

    /// <summary>Az összes felvett változó neve típustól függetlenül — az Érték mezőbe való „Változó beszúrása” választólistához.</summary>
    public ObservableCollection<string> AllNames { get; } = new();

    private void RefreshCapturedNames()
    {
        var all = Items
            .Where(i => TemplateRun.IsValidName(i.Name))
            .Select(i => i.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (!all.SequenceEqual(AllNames))
        {
            AllNames.Clear();
            foreach (var n in all)
                AllNames.Add(n);
        }

        var names = Items
            .Where(i => i.Type == TestVariableType.Captured && TemplateRun.IsValidName(i.Name))
            .Select(i => i.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (names.SequenceEqual(CapturedNames))
            return;

        CapturedNames.Clear();
        foreach (var n in names)
            CapturedNames.Add(n);
    }

    /// <summary>Ha a lépésben megadott névvel még nincs változó, felveszi „Futás közben kiolvasott” típusúként.</summary>
    public void EnsureCaptured(string? name)
    {
        if (!TemplateRun.IsValidName(name))
            return;

        var trimmed = name!.Trim();
        if (Items.Any(i => string.Equals(i.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
            return;

        Items.Add(new TestVariableItem { Name = trimmed, Type = TestVariableType.Captured });
    }

    // A teszt megnyitott állapotában kiolvasott értékek (név → érték). SOHA nem kerül fájlba; a teszt betöltésekor,
    // új teszt kezdésekor vagy az „Értékek törlése” gombra törlődik. Teljes futás tiszta lappal indul, a részleges
    // futás (Innentől, egy lépés) ebből indul.
    private readonly Dictionary<string, string> _session = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> SessionValues => _session;

    /// <summary>A futás végén: a kiolvasott értékek átvétele a teszt megnyitott állapotába.</summary>
    public void StoreSession(TemplateRun run)
    {
        foreach (var (name, value) in run.RuntimeValues)
            _session[name] = value;

        RefreshCurrentValues();
    }

    /// <summary>Részleges futás előtt: a már kiolvasott értékek visszaadása a futásnak.</summary>
    public void SeedSession(TemplateRun run) => run.SeedRuntimeValues(_session);

    [RelayCommand]
    public void ClearSession()
    {
        _session.Clear();
        RefreshCurrentValues();
    }

    private void RefreshCurrentValues()
    {
        foreach (var item in Items)
            item.CurrentValue = item.Type == TestVariableType.Captured && _session.TryGetValue(item.Name?.Trim() ?? "", out var value) ? value : null;

        OnPropertyChanged(nameof(HasSession));
    }

    public bool HasSession => _session.Count > 0;

    [RelayCommand]
    private void Add()
    {
        var index = Items.Count + 1;
        string name;
        do
        {
            name = "valtozo" + index++;
        }
        while (Items.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)));

        Items.Add(new TestVariableItem { Name = name });
    }

    [RelayCommand]
    private void Remove(TestVariableItem? item)
    {
        if (item is not null)
            Items.Remove(item);
    }

    [RelayCommand]
    private void CopyToken(TestVariableItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.Token))
            return;

        try
        {
            System.Windows.Clipboard.SetText(item.Token);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // A vágólap épp foglalt — a másolás nem kritikus, kihagyjuk.
        }
    }

    /// <summary>A mentéshez/futtatáshoz használható változók (érvénytelen vagy ismétlődő nevűek nélkül).</summary>
    public IReadOnlyList<TestVariable> ToModels()
    {
        var result = new List<TestVariable>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in Items)
        {
            if (!TemplateRun.IsValidName(item.Name) || !seen.Add(item.Name.Trim()))
                continue;

            result.Add(item.ToModel());
        }

        return result;
    }

    public void Load(IEnumerable<TestVariable> variables)
    {
        Items.Clear();
        foreach (var v in variables)
            Items.Add(TestVariableItem.FromModel(v));

        ClearSession();
    }

    public void Clear()
    {
        Items.Clear();
        ClearSession();
    }

    /// <summary>
    /// A futás végén hívandó: a felhasznált számlálók új állását beírja a felületre, és — ha a
    /// teszt már el van mentve egy fájlba — a fájlban is átírja, hogy a következő futás (akár
    /// program-újraindítás után, akár más gépen) a következő számmal induljon.
    /// </summary>
    public async Task CommitAsync(TemplateRun run, string? filePath, ITestSuiteFileService fileService)
    {
        if (run.CounterNextValues.Count == 0)
            return;

        foreach (var item in Items)
        {
            if (item.Type == TestVariableType.Counter
                && run.CounterNextValues.TryGetValue(item.Name.Trim(), out var next))
            {
                item.NextValue = next;
            }
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return;

        try
        {
            await fileService.UpdateCounterAsync(filePath, run.CounterNextValues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A számláló a felületen frissült; a fájlba írás nem sikerült (pl. csak olvasható) —
            // a következő "Mentés" úgyis kiírja az aktuális állást.
        }
    }
}
