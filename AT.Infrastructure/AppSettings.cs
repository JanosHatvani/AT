using System.Text.Json.Serialization;
using AT.Core.Models;

namespace AT.Infrastructure;

public enum ScreenshotCaptureMode
{
    Never,
    OnErrorOnly,
    Always
}

/// <summary>Mikor készüljön (és maradjon meg) videófelvétel a futásról.</summary>
public enum VideoRecordMode
{
    /// <summary>Soha.</summary>
    Never,

    /// <summary>Mindig készül, de csak a hibás futás videója marad meg.</summary>
    OnErrorOnly,

    /// <summary>Minden futásról készül és megmarad.</summary>
    Always
}

/// <summary>A videófelvétel minősége — a fájlméretet határozza meg (képkockaszám, tömörítés). A felbontás mindig a teljes képernyő.</summary>
public enum VideoQuality
{
    /// <summary>Kicsi fájl: 5 kép/mp, erős tömörítés.</summary>
    Small,

    /// <summary>Kiegyensúlyozott (alapértelmezett): 8 kép/mp, közepes tömörítés.</summary>
    Balanced,

    /// <summary>Jó minőség: 10 kép/mp, gyengébb tömörítés (nagyobb fájl).</summary>
    High
}

/// <summary>
/// Perzisztens, helyi alapértelmezések a Web/Desktop/Mobil modulokhoz.
/// Ez váltja ki a régi kódban hardcode-olt útvonalakat (pl. C:\TesztApp\app-debug.apk).
/// </summary>
public sealed class AppSettings
{
    /// <summary>Android SDK gyökérmappa — ha üres, a modul az ANDROID_SDK_ROOT/ANDROID_HOME
    /// környezeti változóra esik vissza.</summary>
    public string? AndroidSdkRoot { get; set; }

    public string? MacrosFolderPath { get; set; }

    /// <summary>Az Elemtár (elemtar.xml) mappája; üres esetén a mentett tesztek "Elemtár" almappája.</summary>
    public string? ElementCatalogFolderPath { get; set; }
    public bool ShowRunOverlay { get; set; } = true;

    public string? SavedTestsFolderPath { get; set; }

    public string DefaultBrowser { get; set; } = "Chrome";

    public int DefaultTimeoutSeconds { get; set; } = 10;

    public EmailSendMode EmailSendMode { get; set; } = EmailSendMode.OnFailureOnly;

    public string? DefaultAvdName { get; set; }

    public string? DefaultApkPath { get; set; }

    public string? DefaultDesktopAppPath { get; set; }

    public string? PhoneUnlockPin { get; set; }

    /// <summary>Soha / csak hiba esetén / minden lépés után készítsen-e képernyőképet.</summary>
    public ScreenshotCaptureMode ScreenshotCaptureMode { get; set; } = ScreenshotCaptureMode.Never;

    /// <summary>Ha üres, a képernyőképek az Asztalra kerülnek.</summary>
    public string? ScreenshotFolderPath { get; set; }

    /// <summary>
    /// RÉGI beállítás (megszűnt "Előzmények gyökérmappája"), csak a frissítés utáni egyszeri
    /// átállításhoz marad meg — lásd HistoryFolders.EnsureMigrated. Utána mindig üres.
    /// </summary>
    public string? TestHistoryFolderPath { get; set; }

    /// <summary>Az adatmappák elrendezésének verziója (az egyszeri átállás jelzésére).</summary>
    public int FolderLayoutVersion { get; set; }

    // Az alábbi mappák egyenként megadhatók. Ha üresek, az alapértelmezett helyet használjuk:
    // Dokumentumok\AT Studio\runs / reports / categories / schedules.

    /// <summary>A futtatási rekordok (testrun_*.json) mappája.</summary>
    public string? RunsFolderPath { get; set; }

    /// <summary>Az automatikusan mentett HTML riportok mappája.</summary>
    public string? ReportsFolderPath { get; set; }

    /// <summary>A kategória-lista (test-categories.json) mappája.</summary>
    public string? CategoriesFolderPath { get; set; }

    /// <summary>Az ütemezett feladatok (scheduled-tasks.json) mappája.</summary>
    public string? SchedulesFolderPath { get; set; }

    /// <summary>Igaz, ha a felhasználó a sötét témát választotta a Beállításokban.</summary>
    public bool IsDarkTheme { get; set; }

    // ===================== RIPORT-EMAIL (ütemezett futtatás hibája esetén) =====================

    /// <summary>Ha be van kapcsolva, egy ütemezett (automatikus) futtatás hibája esetén
    /// riport-emailt küld a lenti SMTP-beállításokkal. Kézi futtatás hibája esetén NEM küld.</summary>
    public bool EmailNotificationsEnabled { get; set; } = false;

    /// <summary>SMTP szerver címe, pl. "smtp.gmail.com" vagy a vállalati SMTP host neve.</summary>
    public string? SmtpHost { get; set; }

    /// <summary>SMTP port — jellemzően 587 (STARTTLS) vagy 465 (SSL).</summary>
    public int SmtpPort { get; set; } = 587;

    /// <summary>SMTP-authentikáció felhasználóneve — ha üres, a kliens hitelesítés nélkül próbál csatlakozni.</summary>
    public string? SmtpUsername { get; set; }

    /// <summary>
    /// SMTP-authentikáció jelszava. MEGJEGYZÉS: ez a beállítás-fájlban (settings.json)
    /// jelenleg egyszerű, olvasható szövegként tárolódik, ugyanúgy mint a többi mező —
    /// nincs külön titkosítás rajta. Ez a fájl a saját %AppData%-dban van, helyi,
    /// egyfelhasználós gépi használatra; ha ez a szint nem elég, Gmail-nél és a legtöbb
    /// szolgáltatónál App Password (nem a tényleges fiók-jelszó) használható helyette,
    /// ami bármikor önállóan visszavonható.
    /// </summary>
    public string? SmtpPassword { get; set; }

    // ---------- Videófelvétel ----------

    /// <summary>Mikor készüljön videófelvétel futás közben (alapból soha).</summary>
    public VideoRecordMode VideoMode { get; set; } = VideoRecordMode.Never;

    /// <summary>Ennyi napnál régebbi videókat (az AT Studio által készítetteket) törli a program. 0 = soha nem töröl.</summary>
    public int VideoRetentionDays { get; set; } = 30;

    /// <summary>A videó minősége / fájlmérete (alapból Kiegyensúlyozott).</summary>
    public VideoQuality VideoQuality { get; set; } = VideoQuality.Balanced;

    /// <summary>Régi, kapcsolós beállítás (csak a korábbi settings.json átvételére szolgál; betöltés után a VideoMode váltja).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RecordVideo { get; set; }

    /// <summary>Ebbe a mappába kerülnek a felvételek. Üres: Dokumentumok\AT Studio\Videók.</summary>
    public string? VideoFolderPath { get; set; }

    /// <summary>Az ffmpeg.exe elérési útja. Üres: az alkalmazás mellett vagy a PATH-ban keresi.</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>SSL/TLS titkosítás használata a kapcsolathoz.</summary>
    public bool SmtpUseSsl { get; set; } = true;

    /// <summary>A riport-emailek feladó címe (pl. "at-framework@cegneved.hu").</summary>
    public string? EmailFrom { get; set; }

    /// <summary>Címzettek, vesszővel/pontosvesszővel/soronként elválasztva (pl. "a@x.hu, b@y.hu").</summary>
    public string? EmailRecipients { get; set; }
}
