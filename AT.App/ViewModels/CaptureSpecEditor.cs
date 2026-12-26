using AT.Core.Assertions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AT.App.ViewModels;

/// <summary>
/// Az „Érték mentése változóba” lépés Érték mezőjének (valtozonev[@attributum][#sorszam][;regex]) kényelmes szerkesztője:
/// változó neve, elem szövege VAGY attribútuma, opcionális sor/cella sorszáma és reguláris kifejezés.
/// Az összeállított szöveg a <see cref="Spec"/>; módosításkor a <see cref="Changed"/> esemény jelez, a nézetmodell
/// ezt írja az Érték mezőbe. A <see cref="Load"/> a meglévő lépés értékét bontja vissza a mezőkre.
/// </summary>
public sealed partial class CaptureSpecEditor : ObservableObject
{
    private bool _loading;

    public CaptureSpecEditor(IEnumerable<string> attributeSuggestions)
    {
        AttributeSuggestions = attributeSuggestions.ToList();
    }

    /// <summary>Gyakori attribútumnevek az adott modulhoz (a mező szabadon szerkeszthető).</summary>
    public IReadOnlyList<string> AttributeSuggestions { get; }

    public event Action? Changed;

    [ObservableProperty] private string _variableName = "";

    /// <summary>A „már felvett változók” listából választott név — kiválasztáskor átkerül a Változó neve mezőbe.</summary>
    [ObservableProperty] private string? _pickedName;

    partial void OnPickedNameChanged(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;

        VariableName = value;
        PickedName = null;
    }
    [ObservableProperty] private bool _useAttribute;
    [ObservableProperty] private string _attribute = "";
    [ObservableProperty] private string _lineIndex = "";
    [ObservableProperty] private string _pattern = "";

    /// <summary>Az összeállított Érték mező (pl. megrendelesszam@value#2;BT-\d+).</summary>
    public string Spec
    {
        get
        {
            var name = (VariableName ?? "").Trim();
            if (name.Length == 0)
                return "";

            var text = name;
            if (UseAttribute && !string.IsNullOrWhiteSpace(Attribute))
                text += "@" + Attribute.Trim();

            if (int.TryParse((LineIndex ?? "").Trim(), out var index) && index > 0)
                text += "#" + index;

            if (!string.IsNullOrWhiteSpace(Pattern))
                text += ";" + Pattern.Trim();

            return text;
        }
    }

    /// <summary>Élő magyarázat: mi kerül a változóba a jelenlegi beállítással.</summary>
    public string Summary
    {
        get
        {
            var name = (VariableName ?? "").Trim();
            if (name.Length == 0)
                return "Add meg a változó nevét — a későbbi lépésekben {{név}} alakban használhatod.";

            var source = UseAttribute && !string.IsNullOrWhiteSpace(Attribute)
                ? $"az elem „{Attribute.Trim()}” attribútuma"
                : "az elem látható szövege";

            var text = $"A {{{{{name}}}}} változóba {source} kerül";

            if (int.TryParse((LineIndex ?? "").Trim(), out var index) && index > 0)
                text += $", abból a(z) {index}. sor/cella";

            if (!string.IsNullOrWhiteSpace(Pattern))
                text += $", ebből a(z) „{Pattern.Trim()}” mintára illeszkedő rész";

            return text + ".";
        }
    }

    /// <summary>Hibaszöveg, ha a megadott név vagy minta érvénytelen (egyébként null).</summary>
    public string? Problem
    {
        get
        {
            var name = (VariableName ?? "").Trim();
            if (name.Length > 0 && !name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                return "A név csak betűt, számot és alávonást tartalmazhat.";

            if (!string.IsNullOrWhiteSpace(LineIndex) && !(int.TryParse(LineIndex.Trim(), out var i) && i > 0))
                return "A sor/cella sorszáma 1 vagy nagyobb egész szám legyen.";

            if (!string.IsNullOrWhiteSpace(Pattern))
            {
                try { _ = new System.Text.RegularExpressions.Regex(Pattern.Trim()); }
                catch (ArgumentException) { return "A reguláris kifejezés érvénytelen."; }
            }

            return null;
        }
    }

    public bool HasProblem => Problem is not null;

    /// <summary>A meglévő lépés Érték mezőjének visszabontása a mezőkre (értesítés nélkül).</summary>
    public void Load(string? spec)
    {
        _loading = true;
        try
        {
            var parsed = CaptureEngine.Parse(spec);
            VariableName = parsed.IsValid ? parsed.Name : "";
            UseAttribute = parsed.IsValid && !string.IsNullOrEmpty(parsed.Attribute);
            Attribute = parsed.IsValid ? parsed.Attribute ?? "" : "";
            LineIndex = parsed.IsValid && parsed.Index > 0 ? parsed.Index.ToString() : "";
            Pattern = parsed.IsValid ? parsed.Pattern ?? "" : "";
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(Spec));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (_loading || e.PropertyName is nameof(PickedName) or nameof(Spec) or nameof(Summary) or nameof(Problem) or nameof(HasProblem))
            return;

        OnPropertyChanged(nameof(Spec));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        Changed?.Invoke();
    }
}
