using System.Text.Json;
using AT.Core.Security;

namespace AT.Infrastructure;

public interface ISettingsService
{
    /// <summary>A jelenleg betöltött beállítások — a ViewModel-ek ezt olvassák és módosítják.</summary>
    AppSettings Current { get; }

    Task LoadAsync();
    Task SaveAsync();
}

/// <summary>
/// Egyszerű, fájl-alapú beállítás-tárolás (%AppData%\AT\settings.json).
/// Nem igényel adatbázist — ennyi konfigurációs adathoz ez a legegyszerűbb,
/// megbízható megoldás, és könnyen kicserélhető lesz, ha később mégis kellene SQLite.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AT", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AppSettings Current { get; private set; } = new();

    public async Task LoadAsync()
    {
        try
        {
            if (!File.Exists(FilePath))
                return;

            var json = await File.ReadAllTextAsync(FilePath);
            Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();

            // A jelszó és a PIN a fájlban titkosítva van (Windows DPAPI); a memóriában sima szöveg.
            // A régi, titkosítatlan értékek is betölthetők, a következő mentéskor védetté válnak.
            Current.SmtpPassword = SecretProtector.Unprotect(Current.SmtpPassword);
            Current.PhoneUnlockPin = SecretProtector.Unprotect(Current.PhoneUnlockPin);

            // A korábbi "videófelvétel be/ki" kapcsoló átvétele az új módválasztóba.
            if (Current.RecordVideo == true && Current.VideoMode == VideoRecordMode.Never)
                Current.VideoMode = VideoRecordMode.Always;
            Current.RecordVideo = null;
        }
        catch
        {
            // Sérült vagy olvashatatlan beállítás-fájl esetén inkább alapértelmezettel indulunk,
            // mint hogy elakadjon az alkalmazás induláskor.
            Current = new AppSettings();
        }
    }

    public async Task SaveAsync()
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);

        // Csak a lemezre kerülő másolatban titkosítunk, a memóriabeli értékek változatlanok maradnak.
        var plainPassword = Current.SmtpPassword;
        var plainPin = Current.PhoneUnlockPin;
        string json;
        try
        {
            Current.SmtpPassword = SecretProtector.Protect(plainPassword);
            Current.PhoneUnlockPin = SecretProtector.Protect(plainPin);
            json = JsonSerializer.Serialize(Current, JsonOptions);
        }
        finally
        {
            Current.SmtpPassword = plainPassword;
            Current.PhoneUnlockPin = plainPin;
        }

        await File.WriteAllTextAsync(FilePath, json);
    }
}