namespace AT.Core.Models;

/// <summary>
/// Mikor küldjön riport-emailt egy ütemezett futtatás után.
/// A sorrend számít: a 0 érték (OnFailureOnly) a korábbi, "csak hibánál" viselkedés,
/// így a régi settings-fájlok változatlanul működnek tovább.
/// </summary>
public enum EmailSendMode
{
    OnFailureOnly = 0,
    Always = 1,
    OnSuccessOnly = 2
}
