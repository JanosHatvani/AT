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
        new TestVariableTypeOption(TestVariableType.Fixed, "Fix érték")
    };

    private static readonly HashSet<string> DerivedNames = new()
    {
        nameof(Token), nameof(Preview), nameof(IsNameInvalid),
        nameof(IsCounter), nameof(IsDateTime), nameof(IsRandom), nameof(IsFixed), nameof(HasPrefixSuffix), nameof(IsSecretFixed), nameof(IsPlainFixed), nameof(ShowUnreadable)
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

    /// <summary>A lépésekbe beírandó helyőrző, pl. {{cikkszam}}.</summary>
    public string Token => string.IsNullOrWhiteSpace(Name) ? "" : "{{" + Name.Trim() + "}}";

    /// <summary>Mintaérték: mit adna a változó, ha most futna a teszt.</summary>
    public string Preview => IsNameInvalid ? "" : IsSecretFixed ? "Titkos érték: a riportban és a naplóban *** jelenik meg." : "Következő érték: " + TemplateRun.Preview(ToModel());

    public bool IsNameInvalid => !TemplateRun.IsValidName(Name);
    public bool IsCounter => Type == TestVariableType.Counter;
    public bool IsDateTime => Type == TestVariableType.DateTime;
    public bool IsRandom => Type is TestVariableType.Random or TestVariableType.RandomNumber;
    public bool IsFixed => Type == TestVariableType.Fixed;
    public bool IsSecretFixed => IsFixed && IsSecret;
    public bool IsPlainFixed => IsFixed && !IsSecret;
    public bool ShowUnreadable => IsSecretFixed && SecretUnreadable;
    public bool HasPrefixSuffix => Type != TestVariableType.Fixed;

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
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(Header));
        };
    }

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
    }

    public void Clear() => Items.Clear();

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
