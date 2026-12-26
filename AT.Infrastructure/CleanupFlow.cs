using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>
/// Takarító lépések: a "Mindig lefut" (AlwaysRun) jelölésű lépések akkor is lefutnak, ha a teszt egy korábbi
/// lépésen hibával leállt (pl. kijelentkezés, teszt-adat törlése). Sikeres futásnál a lépés a helyén, a
/// többi lépéssel együtt fut. Felhasználói leállításnál (Leállítás gomb) nem futnak.
/// </summary>
public static class CleanupFlow
{
    /// <summary>A megadott index UTÁNI első takarító lépés indexe (kihagyott és blokk-lépés nem számít), vagy null.</summary>
    public static int? NextCleanupIndex(IReadOnlyList<TestStep> steps, int afterIndex)
    {
        for (var i = afterIndex + 1; i < steps.Count; i++)
        {
            if (steps[i].AlwaysRun && !steps[i].Skip && !BlockFlow.IsBlockAction(steps[i].Action))
                return i;
        }

        return null;
    }
}
