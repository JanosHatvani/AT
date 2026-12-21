using AT.Automation.Web;

namespace AT.App.ViewModels;

/// <summary>Egy böngésző és meghajtója állapota a Beállítások „Böngészők és meghajtók” listájában.</summary>
public sealed class BrowserSetupItem
{
    public BrowserSetupItem(BrowserSetupStatus status)
    {
        Browser = status.Browser;
        Name = status.DisplayName;

        BrowserLine = status.State == DriverState.BrowserMissing
            ? "Böngésző: nincs telepítve — telepítsd a böngészőt"
            : "Böngésző: " + (status.BrowserVersion ?? "telepítve");

        DriverLine = status.State switch
        {
            DriverState.Ok => "Meghajtó: telepítve (" + (status.DriverVersion ?? "ismeretlen verzió") + ")",
            DriverState.DriverMissing => "Meghajtó: nincs telepítve — telepíteni kell",
            DriverState.VersionMismatch => $"Meghajtó: a verzió eltér ({status.DriverVersion}) — frissíteni kell",
            _ => "Meghajtó: " + (status.DriverVersion is null ? "nincs telepítve" : "telepítve (" + status.DriverVersion + ")")
        };

        InstallLabel = status.State switch
        {
            DriverState.Ok => "Meghajtó újratelepítése",
            DriverState.VersionMismatch => "Meghajtó frissítése",
            _ => "Meghajtó letöltése és telepítése"
        };

        // A geckodriver nem verzió-kötött, ezért a Firefox meghajtója a böngésző felismerése nélkül is telepíthető.
        CanInstall = status.State != DriverState.BrowserMissing || status.Browser == BrowserType.Firefox;
        IsOk = status.State == DriverState.Ok;
        StatusSymbol = IsOk ? "✔" : "✖";
    }

    public BrowserType Browser { get; }
    public string Name { get; }
    public string BrowserLine { get; }
    public string DriverLine { get; }
    public string InstallLabel { get; }
    public bool CanInstall { get; }
    public bool IsOk { get; }
    public string StatusSymbol { get; }
}
