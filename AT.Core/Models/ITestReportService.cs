namespace AT.Core.Models;

/// <summary>A változó típusa — azt határozza meg, hogyan készül belőle érték futáskor.</summary>
public enum TestVariableType
{
    /// <summary>Számláló: minden futásnál eggyel nagyobb (előtag + szám + utótag).</summary>
    Counter,

    /// <summary>Az aktuális dátum/idő a megadott formátumban.</summary>
    DateTime,

    /// <summary>Véletlen betűk és számok megadott hosszban.</summary>
    Random,

    /// <summary>Véletlen számjegyek megadott hosszban.</summary>
    RandomNumber,

    /// <summary>Egyedi azonosító (GUID).</summary>
    Uuid,

    /// <summary>Fix érték — több lépésben is ugyanaz, egy helyen módosítható.</summary>
    Fixed,

    /// <summary>Futás közben kiolvasott érték: az „Érték mentése változóba” lépés tölti ki (pl. a rögzítéskor keletkező megrendelés-azonosító).
    /// Csak a név és a leírás kerül a fájlba; az érték sosem mentődik, csak a teszt megnyitott állapotában él.</summary>
    Captured
}

/// <summary>
/// Egy teszthez tartozó, névvel ellátott változó. A lépések értékében {{név}} alakban
/// hivatkozhatók; futáskor a TemplateRun helyettesíti be az aktuális értéket.
/// A definíció (és a számláló állása) a teszt XML-fájljában tárolódik.
/// </summary>
public sealed class TestVariable
{
    public string Name { get; set; } = "";

    /// <summary>Szabad szöveges leírás (pl. honnan és mire használjuk) — csak tájékoztató.</summary>
    public string? Description { get; set; }

    public TestVariableType Type { get; set; } = TestVariableType.Counter;

    public string? Prefix { get; set; }
    public string? Suffix { get; set; }

    /// <summary>Számláló: a KÖVETKEZŐ futásnál használandó szám (futás után eggyel nő).</summary>
    public long NextValue { get; set; } = 1;

    /// <summary>Számláló: minimális számjegyszám, bevezető nullákkal (0 = nincs kitöltés).</summary>
    public int Padding { get; set; }

    /// <summary>Dátum/idő: .NET formátum, pl. yyyyMMdd-HHmmss. Üresen az alapértelmezett.</summary>
    public string? Format { get; set; }

    /// <summary>Véletlen: a generált rész hossza.</summary>
    public int Length { get; set; } = 6;

    /// <summary>Fix érték.</summary>
    public string? FixedValue { get; set; }

    /// <summary>Titkos érték (jelszó, PIN): a fájlban titkosítva tárolódik, a felületen elrejtve
    /// jelenik meg, a riportokban és hibaüzenetekben pedig csillagozva. Csak fix értéknél használható.</summary>
    public bool IsSecret { get; set; }

    /// <summary>Csak betöltéskor kerül beállításra: a titkosított érték ezzel a Windows-felhasználóval
    /// vagy ezen a gépen nem olvasható vissza, ezért újra meg kell adni.</summary>
    public bool SecretUnreadable { get; set; }
}