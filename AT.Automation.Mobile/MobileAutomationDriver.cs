using System;
using System.Linq;
using AT.Core.Assertions;
using AT.Core.Contracts;
using AT.Core.Models;
using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using OpenQA.Selenium.Appium.Android;
using OpenQA.Selenium.Appium.Interactions;
using OpenQA.Selenium.Appium.Service;
using OpenQA.Selenium.Interactions;
using OpenQA.Selenium.Support.UI;
using System.Diagnostics;

namespace AT.Automation.Mobile;

/// <summary>
/// Appium (UiAutomator2) alapú Android automatizálás. A régi kódban ez csak
/// részben volt kész (emulátor-indítás + pár alap metódus) — ez fejezi be:
/// teljes lépéskészlet, és a korábban törött élő kijelző-tükrözés valódi alapja
/// (GetScreenshotAsync ténylegesen visszaad egy PNG-t, amit a UI ki tud rajzolni).
/// A StartAsync az Appium szervert indítja el helyben (AppiumLocalService) — nem
/// kell külön, kézzel elindított "appium" parancssori folyamat, mint régen.
/// </summary>
public sealed class MobileAutomationDriver : IAutomationDriver, IDisposable
{
    private AppiumLocalService? _appiumService;
    private AndroidDriver? _driver;
    private Process? _emulatorProcess;

    public string PlatformName => "Mobile (Android)";

    /// <summary>A Beállítások oldalról jövő Android SDK-gyökér felülírása - ha üres, a környezeti változóra esik vissza.</summary>
    public string? SdkRootOverride { get; set; }

    /// <summary>A telefon képernyőzárának PIN-kódja / jelszava (opcionális). Ha meg van adva,
    /// a LaunchApp előtt az EnsureDeviceUnlockedAsync ezzel oldja fel a zárolt telefont, és az
    /// Appium-session is megkapja unlockType/unlockKey opcióként. Csak betűk és számjegyek.
    /// Minta/ujjlenyomat nem támogatott.</summary>
    public string? UnlockPin { get; set; }

    public bool IsRunning => _driver is not null;

    /// <summary>Igaz, ha a LEGUTÓBB végrehajtott lépésnél az elsődleges lokátor nem volt
    /// megtalálható, és a driver a tartalék (FallbackLocator) lokátorral tudta csak
    /// megtalálni az elemet — a ViewModel ezt ellenőrzi minden sikeres ExecuteStepAsync
    /// után, hogy figyelmeztető üzenetet mutasson ("frissítsd az elsődleges lokátort").
    /// Minden ExecuteStepAsync hívás elején false-ra áll vissza.</summary>
    public bool LastStepUsedFallbackLocator { get; private set; }

    // ===================== ÉLETCIKLUS =====================

    /// <summary>
    /// A becsomagolt, önálló Node.js + Appium runtime várt helye a kimeneti mappához
    /// képest (lásd AT.App.csproj: az AT.AppiumRuntime tartalma ide másolódik build
    /// közben). Ha ez a mappa hiányzik (pl. fejlesztői gépen még nem futtatták le az
    /// npm install-t az AT.AppiumRuntime mappában), a StartAsync visszaesik a rendszer
    /// PATH-jára — így a régi, kézzel telepített Node.js/Appium-mal dolgozó fejlesztői
    /// gépek is tovább működnek.
    /// </summary>
    private static readonly string BundledRuntimeRoot =
        Path.Combine(AppContext.BaseDirectory, "AppiumRuntime");

    private static readonly string BundledNodePath =
        Path.Combine(BundledRuntimeRoot, "node", "node.exe");

    private static readonly string BundledAppiumMainJsPath =
        Path.Combine(BundledRuntimeRoot, "node_modules", "appium", "build", "lib", "main.js");

    /// <summary>Ellenőrzi és — ha szükséges — kijavítja a UiAutomator2 driver manifest-
    /// bejegyzését a megadott Appium-runtime gyökérmappában, HÁLÓZAT NÉLKÜL — magával a
    /// VALÓDI "appium driver install" paranccsal, "--source=local" móddal, ami a
    /// becsomagolt, MÁR OTT LÉVŐ driver-mappát használja forrásként (nem próbál letölteni
    /// semmit az internetről). Ez megbízhatóbb, mint egy kézzel összeállított YAML-fájl —
    /// garantáltan az Appium saját, elvárt formátumában íródik meg a manifest, elkerülve
    /// bármilyen apró formátumbeli eltérésből fakadó, csendes visszaesést egy másik,
    /// gyorsítótárazott forrásra. Ha a driver fájljai maguk hiányoznak (nem csak a
    /// manifest elavult), ez a metódus csendben visszatér — ilyenkor a StartAsync alább
    /// lévő, régi, PATH-alapú fallback-ja próbálkozik tovább.</summary>
    private static void EnsureUiAutomator2DriverManifest(string appiumHome)
    {
        try
        {
            var driverDir = Path.Combine(appiumHome, "node_modules", "appium-uiautomator2-driver");
            if (!File.Exists(Path.Combine(driverDir, "package.json")))
                return; // a driver fájljai maguk hiányoznak — ezt itt nem tudjuk orvosolni

            var extensionsYmlPath = Path.Combine(appiumHome, "node_modules", ".cache", "appium", "extensions.yml");
            if (IsUiAutomator2ManifestUpToDate(extensionsYmlPath, driverDir))
                return; // már helyes, nincs teendő

            var nodePath = Path.Combine(appiumHome, "node", "node.exe");
            var mainJsPath = Path.Combine(appiumHome, "node_modules", "appium", "build", "lib", "main.js");

            if (!File.Exists(nodePath) || !File.Exists(mainJsPath))
                return; // a becsomagolt runtime maga hiányos — a normál fallback próbálkozik tovább

            var startInfo = new ProcessStartInfo
            {
                FileName = nodePath,
                Arguments = $"\"{mainJsPath}\" driver install --source=local \"{driverDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            // Explicit is beállítjuk (a ProcessStartInfo.EnvironmentVariables az
            // aktuális folyamat env-jéből épül fel, ami már tartalmazza a StartAsync
            // elején beállított APPIUM_HOME-ot, de erre a lépésre itt sincs ráhagyva
            // semmi a véletlenre).
            startInfo.EnvironmentVariables["APPIUM_HOME"] = appiumHome;

            using var process = Process.Start(startInfo);
            process?.WaitForExit(30000);
        }
        catch
        {
            // Ha bármi hiba történne (pl. jogosultsági probléma, vagy a "driver install"
            // parancs maga hibázna), inkább hagyjuk, hogy a normál (PATH-alapú) fallback
            // próbálkozzon tovább — ne akasszuk el emiatt az egész indítást.
        }
    }

    private static bool IsUiAutomator2ManifestUpToDate(string extensionsYmlPath, string expectedInstallPath)
    {
        if (!File.Exists(extensionsYmlPath))
            return false;

        var content = File.ReadAllText(extensionsYmlPath);

        // Egyszerű, de megbízható ellenőrzés: szerepel-e a manifestben PONTOSAN a várt,
        // jelenlegi installPath — ha igen, nincs teendő; ha nem (mert hiányzik a fájl,
        // vagy egy MÁSIK, elavult útvonalra mutat), újra kell generálni.
        return content.Contains($"installPath: {expectedInstallPath}", StringComparison.OrdinalIgnoreCase);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_appiumService is not null)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            // Az Appium driver-nyilvántartása (extensions.yml) a becsomagolt
            // runtime mappájában él, nem a felhasználó globális %APPDATA%\.appium
            // mappájában — így a végfelhasználónak sosem kell driver-t telepítenie.
            Environment.SetEnvironmentVariable("APPIUM_HOME", BundledRuntimeRoot);

            // TELEPÍTÉS-BIZTOS JAVÍTÁS: az Appium a driver-telepítéseket egy manifest-
            // fájlban (node_modules\.cache\appium\extensions.yml) tartja nyilván, ami
            // ABSZOLÚT elérési utat tartalmaz arra, hova lett a UiAutomator2 driver
            // telepítve. Ha ezt a runtime-mappát (a node_modules-t is beleértve) sima
            // fájlmásolással/telepítővel egy MÁSIK gépre/mappába másolják át (ahelyett,
            // hogy ott futtatnák le a "driver install"-t), ez a manifest a RÉGI, már nem
            // létező útvonalra fog mutatni — az Appium ekkor "Could not read the driver
            // manifest..." hibával elutasítja a session-létrehozást, annak ellenére, hogy
            // a driver fájljai FIZIKAILAG a helyükön vannak. Ez a hívás minden induláskor
            // ellenőrzi és — hálózat nélkül, a driver saját package.json-jából kiolvasott
            // adatok alapján — szükség esetén újraírja ezt a manifestet a JELENLEGI
            // (AppContext.BaseDirectory-hoz képesti) elérési úttal.
            EnsureUiAutomator2DriverManifest(BundledRuntimeRoot);

            // A UiAutomator2 driver saját (Node.js-oldali) folyamatában olvassa ki
            // ezeket — teljesen független attól, hogy a C# kód honnan tudja az SDK
            // útvonalát. Enélkül a driver "Neither ANDROID_HOME nor ANDROID_SDK_ROOT..."
            // hibával elszáll, még akkor is, ha az SdkRootOverride be van állítva.
            var sdkRoot = AndroidSdkLocator.ResolveSdkRoot(SdkRootOverride);
            Environment.SetEnvironmentVariable("ANDROID_HOME", sdkRoot);
            Environment.SetEnvironmentVariable("ANDROID_SDK_ROOT", sdkRoot);

            var builder = new AppiumServiceBuilder()
                .WithIPAddress("127.0.0.1")
                .UsingAnyFreePort();

            if (File.Exists(BundledNodePath) && File.Exists(BundledAppiumMainJsPath))
            {
                // Becsomagolt runtime használata — a végfelhasználónak nem kell
                // semmit telepítenie, teljesen önállóan működik.
                builder = builder
                    .UsingDriverExecutable(new FileInfo(BundledNodePath))
                    .WithAppiumJS(new FileInfo(BundledAppiumMainJsPath));
            }
            // Ha a becsomagolt runtime hiányzik, a builder a rendszer PATH-ján
            // keresi a node-ot és a globálisan telepített appium-ot (a korábbi,
            // "telepítsd magad" viselkedés) — ez a fallback fejlesztői gépeken hasznos.

            _appiumService = builder.Build();
            _appiumService.Start();
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        var driver = _driver;
        var service = _appiumService;
        _driver = null;
        _appiumService = null;
        _rawMirrorUnsupported = false;

        return Task.Run(() =>
        {
            try { driver?.Quit(); } catch { /* ignore */ }
            driver?.Dispose();
            service?.Dispose();
        }, cancellationToken);
    }

    /// <summary>Android emulátor indítása AVD név alapján, várakozás amíg teljesen elindul — a "StartEmulator" lépés hívja.</summary>
    public Task StartEmulatorAsync(string avdName, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var emulatorPath = AndroidSdkLocator.ResolveEmulatorPath(SdkRootOverride);
            var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);

            _emulatorProcess = Process.Start(new ProcessStartInfo
            {
                FileName = emulatorPath,
                Arguments = $"-avd \"{avdName}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            }) ?? throw new InvalidOperationException("Nem sikerült elindítani az emulátor folyamatot.");

            WaitForDevice(adbPath, TimeSpan.FromSeconds(120), cancellationToken);
            WaitForBootCompleted(adbPath, TimeSpan.FromSeconds(120), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>APK telepítése (ha kell) és az alkalmazás indítása — az "LaunchApp" lépés hívja.</summary>
    public Task LaunchAppAsync(string apkPath, CancellationToken cancellationToken = default)
    {
        if (_appiumService is null)
            throw new InvalidOperationException("Az Appium szerver nincs elindítva — hívd meg előbb a StartAsync-et.");

        return Task.Run(() =>
        {
            if (!File.Exists(apkPath))
                throw new FileNotFoundException("Nem található az APK a megadott elérési úton.", apkPath);

            // Felügyelet nélküli (ütemezett) futásnál a telefon képernyője elalhatott/zárolódhatott —
            // ébresztés + feloldás a session indítása ELŐTT, vagy érthető hibaüzenet, ha nem megy.
            EnsureDeviceUnlockedAsync(cancellationToken).GetAwaiter().GetResult();

            var options = new AppiumOptions
            {
                PlatformName = "Android",
                AutomationName = "UiAutomator2",
                App = apkPath
            };
            options.AddAdditionalAppiumOption("noReset", false);

            // Tartalék: ha az ADB-s feloldás után a telefon mégis zárolt lenne, az Appium
            // maga is megpróbálja feloldani a session indításakor.
            if (!string.IsNullOrEmpty(UnlockPin))
            {
                options.AddAdditionalAppiumOption("unlockType", UnlockPin.All(char.IsDigit) ? "pin" : "password");
                options.AddAdditionalAppiumOption("unlockKey", UnlockPin);
            }

            _driver = new AndroidDriver(_appiumService!.ServiceUrl, options, TimeSpan.FromSeconds(90));
        }, cancellationToken);
    }


    // ===================== TELEFON ÉBRESZTÉS / FELOLDÁS =====================

    /// <summary>
    /// Biztosítja, hogy a csatlakoztatott telefon ébren van és fel van oldva, mielőtt a teszt
    /// használná (az ütemezett, felügyelet nélküli futásnál a képernyő elalhat és lezárulhat):
    ///  1. nincs csatlakoztatott eszköz → érthető hiba;
    ///  2. alvó képernyő → KEYCODE_WAKEUP;
    ///  3. zárolás → "wm dismiss-keyguard", MENU gomb és felfelé húzás (zár nélküli/húzós zár);
    ///  4. ha ez nem elég és van megadva PIN/jelszó (UnlockPin) → beírja és Entert nyom;
    ///  5. ha utána is zárolva van → "a telefon zárolva van" hiba, a teendőkkel.
    /// Minta és ujjlenyomat nem oldható fel így — ahhoz a zárat ki kell kapcsolni a teszttelefonon.
    /// </summary>
    public async Task EnsureDeviceUnlockedAsync(CancellationToken cancellationToken = default)
    {
        var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);

        var devicesOutput = await RunAdbTextAsync(adbPath, "devices", cancellationToken);
        var hasReadyDevice = devicesOutput
            .Split('\n')
            .Skip(1)
            .Select(l => l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            .Any(p => p.Length >= 2 && p[1].Trim() == "device");

        if (!hasReadyDevice)
        {
            throw new InvalidOperationException(
                "Nincs csatlakoztatott, engedélyezett Android eszköz. Ellenőrizd az USB-kábelt, a USB-hibakeresés bekapcsolását és az engedélyező ablakot a telefonon.");
        }

        var state = await GetDeviceLockStateAsync(adbPath, cancellationToken);

        if (!state.Awake)
        {
            await RunAdbTextAsync(adbPath, "shell input keyevent KEYCODE_WAKEUP", cancellationToken);
            await Task.Delay(800, cancellationToken);
            state = await GetDeviceLockStateAsync(adbPath, cancellationToken);
        }

        if (!state.Locked)
            return;

        // 1. lépés: nem biztonságos (zár nélküli / húzós) zár feloldása.
        var (width, height) = await ResolveDeviceScreenSizeAsync(adbPath, cancellationToken);
        if (width <= 0 || height <= 0)
            (width, height) = (720, 1480);

        await RunAdbTextAsync(adbPath, "shell wm dismiss-keyguard", cancellationToken);
        await RunAdbTextAsync(adbPath, "shell input keyevent 82", cancellationToken);
        await RunAdbTextAsync(adbPath,
            $"shell input swipe {width / 2} {(int)(height * 0.85)} {width / 2} {(int)(height * 0.25)} 300",
            cancellationToken);
        await Task.Delay(900, cancellationToken);

        state = await GetDeviceLockStateAsync(adbPath, cancellationToken);
        if (!state.Locked)
            return;

        // 2. lépés: PIN/jelszó beírása (a felhúzás után a PIN-bekérő látszik).
        if (!string.IsNullOrEmpty(UnlockPin))
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(UnlockPin, "^[A-Za-z0-9]{1,32}$"))
            {
                throw new InvalidOperationException(
                    "A telefon feloldó PIN/jelszó csak betűket és számjegyeket tartalmazhat (Beállítások).");
            }

            await RunAdbTextAsync(adbPath, $"shell input text {UnlockPin}", cancellationToken);
            await Task.Delay(300, cancellationToken);
            await RunAdbTextAsync(adbPath, "shell input keyevent 66", cancellationToken);
            await Task.Delay(1500, cancellationToken);

            state = await GetDeviceLockStateAsync(adbPath, cancellationToken);
            if (!state.Locked)
                return;

            throw new InvalidOperationException(
                "A telefon zárolva van, és a megadott PIN/jelszóval sem sikerült feloldani. Ellenőrizd a Beállításokban a telefon feloldó PIN-t (minta vagy ujjlenyomat nem támogatott).");
        }

        throw new InvalidOperationException(
            "A telefon zárolva van. Add meg a telefon feloldó PIN-t a Beállításokban, vagy kapcsold ki a képernyőzárat a teszttelefonon.");
    }

    /// <summary>Lekérdezi ADB-vel, hogy a képernyő ébren van-e, és a zárolás (keyguard) látszik-e.
    /// A dumpsys kimenet formátuma Android-verziónként eltér, ezért több ismert jelzőt is keres.
    /// Ha egyik jelző sem található, "ébren és nincs zárolva" feltételezéssel él, hogy egy
    /// felismerhetetlen kimenet ne akadályozzon feleslegesen egy működő tesztet.</summary>
    private static async Task<(bool Awake, bool Locked)> GetDeviceLockStateAsync(string adbPath, CancellationToken cancellationToken)
    {
        var power = await RunAdbTextAsync(adbPath, "shell dumpsys power", cancellationToken);
        var awake = !System.Text.RegularExpressions.Regex.IsMatch(power, @"mWakefulness=(Asleep|Dozing)");

        var window = await RunAdbTextAsync(adbPath, "shell dumpsys window", cancellationToken);
        var locked = System.Text.RegularExpressions.Regex.IsMatch(
            window,
            @"(isKeyguardShowing|mKeyguardShowing|mShowingLockscreen|mDreamingLockscreen)\s*[=:]\s*true|KeyguardServiceDelegate[\s\S]{0,300}?showing=true",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Alvó képernyő = zárolt képernyő is, ha a készülék zárolását kéri alváskor.
        return (awake, locked);
    }

    /// <summary>
    /// Csatlakozik ahhoz az alkalmazáshoz, ami ÉPP ELŐTÉRBEN FUT a telefonon — SEM nem
    /// telepít, SEM nem indít el semmit (ellentétben a LaunchApp-pal, ami az "app"
    /// capability-n keresztül mindig telepít/(újra)indít egy konkrét APK-t). Ez a Felvevő
    /// módhoz kell: a felhasználó KÉZZEL, közvetlenül a telefonon nyitja meg az
    /// alkalmazást, mi csak "belecsatlakozunk" a már futó session-be, hogy az automatikus
    /// szövegfelismerés (TryReadElementTextAsync — ehhez aktív Appium-session kell) is
    /// működjön, LaunchApp lépés futtatása nélkül.
    ///
    /// ELŐBB explicit lekérdezzük ADB-vel, MELYIK csomag/activity fut épp előtérben
    /// ("dumpsys activity" / tartalékként "dumpsys window windows"), és AZZAL a konkrét
    /// csomagnévvel csatlakozunk (appPackage/appActivity + noReset=true, hogy NE
    /// telepítsen/indítson újra semmit) — ez megbízhatóbb, mint egy teljesen "app"
    /// nélküli, "csupasz" session, ami némely UiAutomator2-verzióban csendben
    /// hibázhatna.
    /// </summary>
    public async Task AttachToRunningAppAsync(CancellationToken cancellationToken = default)
    {
        if (_appiumService is null)
            throw new InvalidOperationException("Az Appium szerver nincs elindítva — hívd meg előbb a StartAsync-et.");

        if (_driver is not null)
            return;

        var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);
        var (package, activity) = await ResolveForegroundAppAsync(adbPath, cancellationToken);

        await Task.Run(() =>
        {
            var options = new AppiumOptions
            {
                PlatformName = "Android",
                AutomationName = "UiAutomator2"
            };

            if (!string.IsNullOrEmpty(package))
            {
                options.AddAdditionalAppiumOption("appPackage", package);
                if (!string.IsNullOrEmpty(activity))
                    options.AddAdditionalAppiumOption("appActivity", activity);

                // noReset + dontStopAppOnReset: NEM telepít/reinstallál, NEM zárja be —
                // egyszerűen "rákapcsolódik" a MÁR FUTÓ, megadott csomagra/activity-re.
                options.AddAdditionalAppiumOption("noReset", true);
                options.AddAdditionalAppiumOption("dontStopAppOnReset", true);
            }
            // Ha nem sikerült megállapítani, melyik app fut (package == null), "app"
            // capability nélküli, "csupasz" session-nel próbálkozunk — ez a korábbi,
            // tartalék viselkedés, ha az ADB-lekérdezés bármiért nem adott eredményt.

            options.AddAdditionalAppiumOption("autoLaunch", false);

            _driver = new AndroidDriver(_appiumService!.ServiceUrl, options, TimeSpan.FromSeconds(30));
        }, cancellationToken);
    }

    /// <summary>Megpróbálja megállapítani ADB-vel, melyik csomag/activity fut épp
    /// előtérben — két egymást követő próbálkozással (eltérő Android-verziók eltérő
    /// "dumpsys" kimeneti formátumot használhatnak). Ha egyik sem sikerül, (null, null)-t
    /// ad vissza — a hívó ekkor "app" nélküli, "csupasz" session-nel próbálkozik
    /// tartalékként.</summary>
    private static async Task<(string? Package, string? Activity)> ResolveForegroundAppAsync(string adbPath, CancellationToken cancellationToken)
    {
        try
        {
            var output = await RunAdbTextAsync(adbPath, "shell dumpsys activity activities", cancellationToken);
            var match = System.Text.RegularExpressions.Regex.Match(
                output, @"m(?:Resumed|Focused)Activity:.*?\s([a-zA-Z0-9_.]+)/([a-zA-Z0-9_.]+)");
            if (match.Success)
                return NormalizeForegroundApp(match.Groups[1].Value, match.Groups[2].Value);
        }
        catch
        {
            // Folytatjuk a tartalék próbálkozással.
        }

        try
        {
            var output = await RunAdbTextAsync(adbPath, "shell dumpsys window windows", cancellationToken);
            var match = System.Text.RegularExpressions.Regex.Match(
                output, @"mCurrentFocus=Window\{[^ ]+ [^ ]+ ([a-zA-Z0-9_.]+)/([a-zA-Z0-9_.]+)\}");
            if (match.Success)
                return NormalizeForegroundApp(match.Groups[1].Value, match.Groups[2].Value);
        }
        catch
        {
            // Ha ez sem sikerül, a hívó "app" nélküli, "csupasz" session-nel próbálkozik.
        }

        return (null, null);
    }

    /// <summary>A dumpsys kimenetében az activity-név gyakran rövidített, pont-kezdetű
    /// formában szerepel (pl. ".MainActivity") — ilyenkor a csomagnévvel egészítjük ki
    /// a teljes, minősített névhez (pl. "com.companyname.gameon.MainActivity").</summary>
    private static (string? Package, string? Activity) NormalizeForegroundApp(string package, string activityRaw)
    {
        var activity = activityRaw.StartsWith('.') ? package + activityRaw : activityRaw;
        return (package, activity);
    }


    /// <summary>Az IAutomationDriver szerződés kötelező tagja — a mobil modulban ez a LaunchApp-ra delegál.</summary>
    public Task NavigateAsync(string target, CancellationToken cancellationToken = default)
        => LaunchAppAsync(target, cancellationToken);

    public Task ClickAsync(string locator, LocatorType locatorType, CancellationToken cancellationToken = default)
        => RunOnDriver(d => FindElement(d, locator, locatorType, DefaultTimeout).Click(), cancellationToken);

    public Task SendKeysAsync(string locator, LocatorType locatorType, string text, CancellationToken cancellationToken = default)
        => RunOnDriver(d => FindElement(d, locator, locatorType, DefaultTimeout).SendKeys(KeyTokens.ToSeleniumKeys(text)), cancellationToken);

    public Task<byte[]> GetScreenshotAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d => ((ITakesScreenshot)d).GetScreenshot().AsByteArray, cancellationToken);

    /// <summary>Ugyanaz, csak nem dobja el a session-t, ha épp nem fut — az élő kijelző-tükrözés ezt hívja csendben.</summary>
    public async Task<byte[]?> TryGetScreenshotAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is null)
            return null;

        try
        {
            return await GetScreenshotAsync(cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Képernyőkép közvetlenül adb-vel ("adb exec-out screencap -p") — NEM igényel Appium-
    /// session-t, ezért már LaunchApp ELŐTT is meghívható, amint a telefon "device"
    /// állapotban van. A élő kijelző ezt hívja, amíg nincs aktív session; utána átvált a
    /// TryGetScreenshotAsync-re (Appium), ami session közben pontosabb/gyorsabb, mert nem
    /// indít külön folyamatot minden képkockához.
    /// </summary>
    public async Task<byte[]?> TryGetScreenshotViaAdbAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);
            return await RunAdbBinaryAsync(adbPath, "exec-out screencap -p", cancellationToken);
        }
        catch
        {
            return null;
        }
    }


    // ===================== GYORS KÉPKOCKA + HIERARCHIA-LEKÉRÉS ADB-VEL =====================

    private bool _rawMirrorUnsupported;

    /// <summary>
    /// Gyors tükrör-képkocka: az "adb exec-out screencap" NYERS (tömörítetlen) kimenetét
    /// olvassa, ezért a telefonnak nem kell PNG-be tömörítenie minden képkockát (ez a PNG-s
    /// változat fő lassúsága). A kimenet fejléce: szélesség, magasság, formátum (+ újabb
    /// Androidokon színtér), utána RGBA pixelek. Ha az eszköz más pixelformátumot ad (pl.
    /// széles színtér), vagy a nyers kimenet nem értelmezhető, null-t ad, és a hívó a PNG-s
    /// változatra esik vissza — ezt egyszer megjegyzi, hogy ne ismételje feleslegesen.
    /// </summary>
    public async Task<MirrorFrame?> TryGetMirrorFrameViaAdbAsync(CancellationToken cancellationToken = default)
    {
        if (_rawMirrorUnsupported)
            return null;

        try
        {
            var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);
            var data = await RunAdbBinaryAsync(adbPath, "exec-out screencap", cancellationToken);
            if (data is null || data.Length < 16)
                return null;

            var width = BitConverter.ToInt32(data, 0);
            var height = BitConverter.ToInt32(data, 4);
            var format = BitConverter.ToInt32(data, 8);

            if (width <= 0 || height <= 0 || width > 10000 || height > 10000 || format != 1)
            {
                _rawMirrorUnsupported = true;
                return null;
            }

            var pixelBytes = (long)width * height * 4;
            var headerSize = data.Length - pixelBytes;
            if (headerSize < 12 || headerSize > 64)
            {
                _rawMirrorUnsupported = true;
                return null;
            }

            var bgra = new byte[pixelBytes];
            Buffer.BlockCopy(data, (int)headerSize, bgra, 0, (int)pixelBytes);

            // RGBA -> BGRA (a WPF Bgr32 formátumához), az alfa-csatornát figyelmen kívül hagyja.
            for (var i = 0; i < bgra.Length; i += 4)
                (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);

            return new MirrorFrame(width, height, bgra);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// UI-hierarchia lekérése ADB-vel egyetlen hívásban ("exec-out uiautomator dump /dev/tty"):
    /// a kimenetről közvetlenül olvassa az XML-t, nincs külön fájlírás, pull és törlés
    /// (ez 2-3 adb-hívással kevesebb kattintásonként). Ha ez az eszközön nem működik, a régi,
    /// fájl-alapú módszerre esik vissza.
    /// </summary>
    private static async Task<string?> DumpHierarchyAsync(string adbPath, CancellationToken cancellationToken)
    {
        var bytes = await RunAdbBinaryAsync(adbPath, "exec-out uiautomator dump /dev/tty", cancellationToken);
        if (bytes is not null)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            const string endTag = "</hierarchy>";
            var start = text.IndexOf("<?xml", StringComparison.Ordinal);
            var end = text.LastIndexOf(endTag, StringComparison.Ordinal);
            if (start >= 0 && end > start)
                return text.Substring(start, end + endTag.Length - start);
        }

        return await DumpHierarchyViaFileAsync(adbPath, cancellationToken);
    }

    private static async Task<string?> DumpHierarchyViaFileAsync(string adbPath, CancellationToken cancellationToken)
    {
        const string deviceDumpPath = "/sdcard/at_studio_dump.xml";
        var localTempPath = Path.Combine(Path.GetTempPath(), "at-studio-dump.xml");

        try
        {
            await RunAdbAsync(adbPath, $"shell uiautomator dump {deviceDumpPath}", cancellationToken);
            await RunAdbAsync(adbPath, $"pull {deviceDumpPath} \"{localTempPath}\"", cancellationToken);

            if (!File.Exists(localTempPath))
                return null;

            var xml = await File.ReadAllTextAsync(localTempPath, cancellationToken);
            try { File.Delete(localTempPath); } catch { /* ignore */ }
            return xml;
        }
        finally
        {
            try { await RunAdbAsync(adbPath, $"shell rm {deviceDumpPath}", cancellationToken); }
            catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Az élő kijelző képére kattintva hívjuk: a relatív (0..1) koordinátát a
    /// tényleges eszköz-felbontásra vetíti, és a PageSource XML-jéből (Appium UiAutomator2
    /// dump, minden elemhez van "bounds" attribútum) megkeresi a legkisebb, a pontot
    /// tartalmazó elemet — ez a mobil megfelelője a desktopos FromPoint-nak.
    /// </summary>
    public Task<MobileElementInfo?> GetElementAtRelativePointAsync(double relativeX, double relativeY, CancellationToken cancellationToken = default)
    {
        if (_driver is null)
            return Task.FromResult<MobileElementInfo?>(null);

        return Task.Run(() =>
        {
            try
            {
                var size = _driver.Manage().Window.Size;
                var targetX = (int)(relativeX * size.Width);
                var targetY = (int)(relativeY * size.Height);

                var pageSource = _driver.PageSource;
                var doc = ParseHierarchy(pageSource);

                System.Xml.Linq.XElement? best = null;
                long bestArea = long.MaxValue;

                foreach (var el in doc.Descendants())
                {
                    var boundsAttr = el.Attribute("bounds")?.Value;
                    if (string.IsNullOrEmpty(boundsAttr) || !TryParseBounds(boundsAttr, out var rect))
                        continue;

                    if (targetX < rect.X1 || targetX > rect.X2 || targetY < rect.Y1 || targetY > rect.Y2)
                        continue;

                    var area = (long)(rect.X2 - rect.X1) * (rect.Y2 - rect.Y1);
                    if (area < bestArea)
                    {
                        bestArea = area;
                        best = el;
                    }
                }

                if (best is null)
                    return null;

                return BuildElementInfo(doc.Descendants().ToList(), best);
            }
            catch
            {
                return null;
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Ugyanaz, mint a GetElementAtRelativePointAsync, csak közvetlenül adb-vel (nem
    /// Appium-session-en keresztül) — LaunchApp előtt is használható. Az "adb shell
    /// uiautomator dump" ugyanazt a UI-hierarchia XML-t állítja elő, amit a UiAutomator2
    /// driver PageSource-ja is ad, ezért a lokátor-kinyerési logika (TryParseBounds,
    /// legkisebb-találat-keresés, BuildElementInfo) újrahasználható változtatás nélkül.
    /// </summary>
    public async Task<MobileElementInfo?> GetElementAtRelativePointViaAdbAsync(double relativeX, double relativeY, CancellationToken cancellationToken = default)
    {
        try
        {
            var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);

            // Egyetlen adb-hívással, közvetlenül a kimenetről olvassuk a hierarchiát — nincs
            // külön fájlírás/pull/törlés, és "wm size" lekérdezés sem kell: a képernyő mérete a
            // hierarchia gyökérelemének bounds értékéből is kiolvasható.
            var xml = await DumpHierarchyAsync(adbPath, cancellationToken);
            if (xml is null)
                return null;

            var doc = ParseHierarchy(xml);

            var rootBounds = doc.Descendants()
                .Select(e => e.Attribute("bounds")?.Value)
                .FirstOrDefault(v => !string.IsNullOrEmpty(v));
            if (rootBounds is null || !TryParseBounds(rootBounds, out var screenRect) || screenRect.X2 <= 0 || screenRect.Y2 <= 0)
                return null;

            var targetX = (int)(relativeX * screenRect.X2);
            var targetY = (int)(relativeY * screenRect.Y2);

            System.Xml.Linq.XElement? best = null;
            long bestArea = long.MaxValue;

            foreach (var el in doc.Descendants())
            {
                var boundsAttr = el.Attribute("bounds")?.Value;
                if (string.IsNullOrEmpty(boundsAttr) || !TryParseBounds(boundsAttr, out var rect))
                    continue;

                if (targetX < rect.X1 || targetX > rect.X2 || targetY < rect.Y1 || targetY > rect.Y2)
                    continue;

                var area = (long)(rect.X2 - rect.X1) * (rect.Y2 - rect.Y1);
                if (area < bestArea)
                {
                    bestArea = area;
                    best = el;
                }
            }

            if (best is null)
                return null;

            return BuildElementInfo(doc.Descendants().ToList(), best);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A "best" elemből épít egy MobileElementInfo-t, kitöltve a MatchIndex/MatchCount
    /// mezőket is — megszámolja, hány elemnek van ugyanolyan resource-id/content-desc/class
    /// attribútuma, és hányadik a "best" közöttük. A MatchIndex 1-alapú, emberi számozású
    /// (1 = első találat), hogy a felhasználó felé megjelenő szám és a mezőbe beírandó
    /// érték ugyanaz legyen, amit ténylegesen a lépésbe kell írni. FONTOS: minden
    /// attribútum-találati listát a "domináns package" heurisztikával szűkítünk —
    /// megnézzük, a nyers találatok közül melyik "package" attribútum-érték fordul elő
    /// a legtöbbször, és csak azokat vesszük figyelembe. Ez azért megbízhatóbb, mint egy
    /// előre kiolvasott csomagnévhez hasonlítani, mert MAUI/Android debug build-eknél
    /// gyakori, hogy a ténylegesen futó applicationId ELTÉR a manifestből kiolvasható
    /// névtől (pl. ".debug" utótag miatt) — egy pontos-egyezés szűrés emiatt tévesen
    /// KIZÁRHATNÁ magát a saját alkalmazást is. A domináns-package heurisztika ehelyett
    /// magukból az élő találatokból dolgozik: a rendszerszintű elemek (pl. virtuális
    /// billentyűzet saját mezői) szinte biztos kisebbségben vannak a saját alkalmazás
    /// elemeihez képest, ezért a "melyik fordul elő többször" megbízhatóan kiszűri őket.</summary>
    private MobileElementInfo BuildElementInfo(System.Collections.Generic.List<System.Xml.Linq.XElement> allElements, System.Xml.Linq.XElement best)
    {
        (int Index, int Count) MatchInfo(string attributeName, string value)
        {
            if (string.IsNullOrEmpty(value))
                return (0, 0);

            var rawMatches = allElements.Where(e => e.Attribute(attributeName)?.Value == value).ToList();
            var scopedMatches = FilterToDominantPackage(rawMatches, e => e.Attribute("package")?.Value);
            var zeroBasedIndex = scopedMatches.FindIndex(e => ReferenceEquals(e, best));
            return (Math.Max(0, zeroBasedIndex) + 1, scopedMatches.Count);
        }

        var resourceId = best.Attribute("resource-id")?.Value ?? "";
        var contentDesc = best.Attribute("content-desc")?.Value ?? "";
        var className = best.Attribute("class")?.Value ?? "";

        var (resIdx, resCount) = MatchInfo("resource-id", resourceId);
        var (descIdx, descCount) = MatchInfo("content-desc", contentDesc);
        var (clsIdx, clsCount) = MatchInfo("class", className);

        var text = best.Attribute("text")?.Value ?? "";
        var (textIdx, textCount) = MatchInfo("text", text);

        return new MobileElementInfo
        {
            ResourceId = resourceId,
            ContentDesc = contentDesc,
            ClassName = className,
            Text = text,
            TextMatchIndex = textIdx,
            TextMatchCount = textCount,
            XPath = BuildAttributeXPath(allElements, best),
            AbsoluteXPath = BuildAbsoluteXPath(best),
            ResourceIdMatchIndex = resIdx,
            ResourceIdMatchCount = resCount,
            ContentDescMatchIndex = descIdx,
            ContentDescMatchCount = descCount,
            ClassNameMatchIndex = clsIdx,
            ClassNameMatchCount = clsCount
        };
    }


    /// <summary>Beolvassa a UI-hierarchia XML-t, és az Appium PageSource formájára hozza:
    /// az "adb shell uiautomator dump" minden elemet "node" néven ad (a class csak
    /// attribútum), az Appium PageSource viszont a class értékét használja elemnévként
    /// (pl. &lt;android.widget.EditText&gt;). Az átnevezéssel az XPath-jelöltek és az
    /// ADB-alapú keresés ugyanúgy működik, mint amit az Appium session ténylegesen lát.</summary>
    private static System.Xml.Linq.XDocument ParseHierarchy(string xml)
    {
        var doc = System.Xml.Linq.XDocument.Parse(xml);

        foreach (var el in doc.Descendants().Where(e => e.Name.LocalName == "node").ToList())
        {
            var cls = el.Attribute("class")?.Value;
            if (!string.IsNullOrEmpty(cls) && IsValidXmlName(cls))
                el.Name = cls;
        }

        return doc;
    }

    private static bool IsValidXmlName(string name)
    {
        try
        {
            System.Xml.XmlConvert.VerifyNCName(name);
            return true;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>XPath string-literál idézése — az aposztrófot/idézőjelet tartalmazó
    /// szövegeket is helyesen kezeli (szükség esetén concat()-tal).</summary>
    private static string XPathLiteral(string value)
    {
        if (!value.Contains('\''))
            return $"'{value}'";
        if (!value.Contains('"'))
            return $"\"{value}\"";

        var parts = value.Split('\'');
        return "concat(" + string.Join(", \"'\", ", parts.Select(p => $"'{p}'")) + ")";
    }

    /// <summary>Attribútum-alapú XPath: az első olyan attribútumot használja (resource-id,
    /// content-desc, text sorrendben), amivel az elem egyedileg azonosítható. Ha egyik sem
    /// egyedi, az első nem üres attribútumot használja, a találat sorszámával:
    /// "(//class[@text='x'])[2]". Üres stringet ad, ha nincs használható attribútum.</summary>
    private static string BuildAttributeXPath(
        System.Collections.Generic.List<System.Xml.Linq.XElement> allElements,
        System.Xml.Linq.XElement best)
    {
        var tag = best.Name.LocalName;
        var attributeNames = new[] { "resource-id", "content-desc", "text" };

        string? firstNonUnique = null;

        foreach (var attribute in attributeNames)
        {
            var value = best.Attribute(attribute)?.Value;
            if (string.IsNullOrEmpty(value))
                continue;

            var matches = allElements
                .Where(e => e.Name.LocalName == tag && e.Attribute(attribute)?.Value == value)
                .ToList();

            var expression = $"//{tag}[@{attribute}={XPathLiteral(value)}]";

            if (matches.Count <= 1)
                return expression;

            firstNonUnique ??= $"({expression})[{Math.Max(0, matches.IndexOf(best)) + 1}]";
        }

        return firstNonUnique ?? "";
    }

    /// <summary>Abszolút XPath a gyökértől: minden szinten az azonos nevű testvérek közötti
    /// 1-alapú sorszámmal (pl. "/hierarchy/android.widget.FrameLayout[1]/android.view.ViewGroup[2]").</summary>
    private static string BuildAbsoluteXPath(System.Xml.Linq.XElement element)
    {
        var segments = new System.Collections.Generic.List<string>();

        for (var current = element; current is not null; current = current.Parent)
        {
            var name = current.Name.LocalName;
            if (current.Parent is null)
            {
                segments.Add(name);
                break;
            }

            var self = current;
            var sameNameSiblings = current.Parent.Elements().Where(s => s.Name == self.Name).ToList();
            segments.Add($"{name}[{sameNameSiblings.IndexOf(self) + 1}]");
        }

        segments.Reverse();
        return "/" + string.Join("/", segments);
    }

    /// <summary>Egy nyers találati listát szűkít le a "domináns" (leggyakoribb) package-
    /// csoportra — lásd BuildElementInfo doksi a heurisztika indoklásáért. Ha legfeljebb
    /// 1 elem van, nincs mit szűrni, azt adjuk vissza változatlanul.</summary>
    private static System.Collections.Generic.List<System.Xml.Linq.XElement> FilterToDominantPackage(
        System.Collections.Generic.List<System.Xml.Linq.XElement> elements,
        Func<System.Xml.Linq.XElement, string?> packageSelector)
    {
        if (elements.Count <= 1)
            return elements;

        var dominantPackage = elements
            .GroupBy(packageSelector)
            .OrderByDescending(g => g.Count())
            .First().Key;

        return elements.Where(e => packageSelector(e) == dominantPackage).ToList();
    }

    /// <summary>"adb shell wm size" kimenetét dolgozza fel — jellemzően "Physical size: 1080x2400"
    /// formátumú (esetenként két sor is lehet, "Override size" felülbírálhatja — azt részesítjük
    /// előnyben, ha van, mert az tükrözi a ténylegesen aktív felbontást).</summary>
    private static async Task<(int Width, int Height)> ResolveDeviceScreenSizeAsync(string adbPath, CancellationToken cancellationToken)
    {
        var output = await RunAdbTextAsync(adbPath, "shell wm size", cancellationToken);

        var overrideLine = output.Split('\n').FirstOrDefault(l => l.Contains("Override size"));
        var physicalLine = output.Split('\n').FirstOrDefault(l => l.Contains("Physical size"));
        var line = overrideLine ?? physicalLine;

        if (line is null)
            return (0, 0);

        var sizePart = line.Split(':').LastOrDefault()?.Trim();
        var dims = sizePart?.Split('x');
        if (dims is not { Length: 2 })
            return (0, 0);

        if (!int.TryParse(dims[0], out var w) || !int.TryParse(dims[1], out var h))
            return (0, 0);

        return (w, h);
    }

    /// <summary>Szöveges kimenetet váró adb-hívás (async változat) — a meglévő, szinkron RunAdb
    /// mellett, mert ezek a metódusok async kontextusban vannak.</summary>
    private static async Task<string> RunAdbTextAsync(string adbPath, string arguments, CancellationToken cancellationToken)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
            return string.Empty;

        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return output;
    }

    /// <summary>Egy adb-hívás eredményét nem olvassuk vissza (pl. "shell uiautomator dump",
    /// "pull", "shell rm") — csak megvárjuk, hogy lefusson.</summary>
    private static async Task RunAdbAsync(string adbPath, string arguments, CancellationToken cancellationToken)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
            return;

        await process.WaitForExitAsync(cancellationToken);
    }

    /// <summary>Bináris (nem szöveges) kimenetet váró adb-hívás — a "screencap -p" nyers PNG-
    /// bájtokat ír a stdout-ra, ezt NEM szabad szövegként (ReadToEnd) olvasni, mert az a
    /// karakterkódolási konverzió miatt tönkretenné a bináris adatot.</summary>
    private static async Task<byte[]?> RunAdbBinaryAsync(string adbPath, string arguments, CancellationToken cancellationToken)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
            return null;

        using var ms = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(ms, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        return ms.Length > 0 ? ms.ToArray() : null;
    }

    /// <summary>"[x1,y1][x2,y2]" formátumú UiAutomator2 bounds string feldolgozása.</summary>
    private static bool TryParseBounds(string bounds, out (int X1, int Y1, int X2, int Y2) rect)
    {
        rect = default;

        var parts = bounds.Trim('[', ']').Split(new[] { "][" }, StringSplitOptions.None);
        if (parts.Length != 2)
            return false;

        var p1 = parts[0].Split(',');
        var p2 = parts[1].Split(',');
        if (p1.Length != 2 || p2.Length != 2)
            return false;

        if (!int.TryParse(p1[0], out var x1) || !int.TryParse(p1[1], out var y1))
            return false;
        if (!int.TryParse(p2[0], out var x2) || !int.TryParse(p2[1], out var y2))
            return false;

        rect = (x1, y1, x2, y2);
        return true;
    }

    /// <summary>Feltételes lépésekhez (Ha látszik / Amíg látszik): megvárja legfeljebb a lépés időkorlátjáig, hogy az elem
    /// (elsődleges, hiányában tartalék lokátorral) látható legyen. Hamis, ha nem jelent meg. Hibás lokátort is "nem látszik"-nak veszi.</summary>
    public Task<bool> IsElementVisibleAsync(TestStep step, CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            var index = Math.Max(0, (step.ElementIndex ?? 1) - 1);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(0, step.TimeoutSeconds));

            bool Check(string? locator, LocatorType type)
            {
                if (string.IsNullOrWhiteSpace(locator))
                    return false;
                try
                {
                    var matches = d.FindElements(ToBy(locator, type));
                    return index < matches.Count && matches[index].Displayed;
                }
                catch { return false; }
            }

            while (true)
            {
                if (Check(step.Locator, step.LocatorType) || Check(step.FallbackLocator, step.FallbackLocatorType))
                    return true;
                if (DateTime.UtcNow >= deadline || cancellationToken.IsCancellationRequested)
                    return false;
                Thread.Sleep(200);
            }
        }, cancellationToken);

    // ===================== TELJES LÉPÉS-VÉGREHAJTÁS =====================

    public Task<string?> ExecuteStepAsync(TestStep step, CancellationToken cancellationToken = default)
    {
        LastStepUsedFallbackLocator = false;

        var action = Enum.Parse<MobileStepAction>(step.Action);

        //if (action == MobileStepAction.StartEmulator)
        //    return StartEmulatorAsync(step.Value ?? string.Empty, cancellationToken).ContinueWith(_ => (string?)null, cancellationToken);

        if (action == MobileStepAction.LaunchApp)
            return LaunchAppAsync(step.Value ?? string.Empty, cancellationToken)
                .ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        throw t.Exception!.GetBaseException();
                    return (string?)null;
                }, cancellationToken);

        if (action == MobileStepAction.StopEmulator)
            return Task.Run(() => { StopEmulatorProcess(); return (string?)null; }, cancellationToken);

        EnsureSessionActive();
        return Task.Run(() => ExecuteStepCore(step, action), cancellationToken);
    }

    private string? ExecuteStepCore(TestStep step, MobileStepAction action)
    {
        var driver = _driver!;
        var timeout = TimeSpan.FromSeconds(Math.Max(1, step.TimeoutSeconds));
        // A TestStep.ElementIndex 1-alapú, emberi számozású (1 = első elem, ahogy a
        // felhasználó a felületen megadja) — itt váltjuk 0-alapú tömb-indexre, amit a
        // FindElements(...)[index] vár. Null vagy 1 esetén az első elem (index 0).
        var elementIndex = Math.Max(0, (step.ElementIndex ?? 1) - 1);

        // "Self-healing": ha az elsődleges lokátor a Timeout-on belül nem található, és
        // van megadva tartalék lokátor (FallbackLocator), azzal próbálkozunk újra, MÉG
        // EGY teljes timeout erejéig — csak akkor dobjuk tovább a kivételt, ha a tartalék
        // sem talál semmit. A LastStepUsedFallbackLocator jelzi a hívó felé (ViewModel),
        // hogy sikerült, de nem az elsődleges lokátorral — érdemes frissíteni azt.
        IWebElement Element()
        {
            try
            {
                return FindElement(driver, RequireLocator(step.Locator), step.LocatorType, timeout, elementIndex);
            }
            catch (WebDriverTimeoutException) when (!string.IsNullOrWhiteSpace(step.FallbackLocator))
            {
                var fallbackElement = FindElement(driver, step.FallbackLocator!, step.FallbackLocatorType, timeout, elementIndex);
                LastStepUsedFallbackLocator = true;
                return fallbackElement;
            }
        }

        WebDriverWait Wait() => new(driver, timeout);

        // Azonnali (nem várakozó) elemkeresés az ellenőrző lépésekhez: null, ha nincs ott.
        IWebElement? ProbeNow()
        {
            var found = driver.FindElements(ToBy(RequireLocator(step.Locator), step.LocatorType));
            if (found.Count > elementIndex)
                return found[elementIndex];

            // Self-healing az ellenőrző lépéseknél is: ha az elsődleges lokátor nem talál, jön a tartalék.
            if (!string.IsNullOrWhiteSpace(step.FallbackLocator))
            {
                var fb = driver.FindElements(ToBy(step.FallbackLocator!, step.FallbackLocatorType));
                if (fb.Count > elementIndex)
                {
                    LastStepUsedFallbackLocator = true;
                    return fb[elementIndex];
                }
            }
            return null;
        }

        // Elem-interakció a lépés várakozási stratégiája szerint (lásd WaitStrategy).
        void Interact(Action<IWebElement> interaction) => WaitStrategyRunner.Interact<IWebElement>(
            Element, ProbeElement, interaction, IsRetryableInteractionError,
            step.WaitStrategy, timeout, message => new WebDriverTimeoutException(message));

        switch (action)
        {
            case MobileStepAction.Click:
                Interact(mobileEl => mobileEl.Click());
                return null;

            case MobileStepAction.LongPress:
                Interact(mobileEl => LongPress(driver, mobileEl));
                return null;

            case MobileStepAction.SendKeys:
                Interact(mobileEl => mobileEl.SendKeys(KeyTokens.ToSeleniumKeys(step.Value)));
                return null;

            case MobileStepAction.Clear:
                Interact(mobileEl => mobileEl.Clear());
                return null;

            case MobileStepAction.Swipe:
                Swipe(driver, step.Value ?? "Up");
                return null;

            case MobileStepAction.ScrollToElement:
                ScrollToElement(driver, RequireLocator(step.Locator), step.LocatorType, timeout, elementIndex);
                return null;

            case MobileStepAction.ReadAttribute:
                return Element().GetAttribute(RequireLocator(step.Value));

            case MobileStepAction.Wait:
                Thread.Sleep(timeout);
                return null;

            case MobileStepAction.WaitVisible:
                Wait().Until(_ => Element().Displayed);
                return null;

            case MobileStepAction.WaitPresent:
                Wait().Until(d => d.FindElements(ToBy(RequireLocator(step.Locator), step.LocatorType)).Count > elementIndex);
                return null;

            case MobileStepAction.WaitAbsent:
                Wait().Until(d => d.FindElements(ToBy(RequireLocator(step.Locator), step.LocatorType)).Count <= elementIndex);
                return null;

            case MobileStepAction.WaitHasText:
                Wait().Until(_ => Element().Text.Contains(step.Value ?? string.Empty));
                return null;

            case MobileStepAction.WaitHasAttribute:
                {
                    var (attr, val) = ParseKeyValue(step.Value);
                    Wait().Until(_ => (Element().GetAttribute(attr) ?? string.Empty).Contains(val));
                    return null;
                }

            // ===== ELLENŐRZŐ LÉPÉSEK (assert) =====
            case MobileStepAction.StoreText:
            {
                var captureName = CaptureEngine.ParseName(step.Value);
                if (string.IsNullOrEmpty(captureName))
                    throw new InvalidOperationException("Az Érték mezőben meg kell adni a változó nevét (pl. dokszam).");

                string? captured = null;
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null ? $"Az elem nem található: {step.Locator}" : CaptureEngine.TryExtract(el.Text, a => el.GetAttribute(a), step.Value, out captured);
                });
                step.CapturedValue = captured;
                return null;
            }

            case MobileStepAction.AssertText:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextEquals(el.Text, step.Value);
                });
                return null;

            case MobileStepAction.AssertTextContains:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextContains(el.Text, step.Value);
                });
                return null;

            case MobileStepAction.AssertVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return AssertionEngine.CheckVisible(el is not null, el is not null && el.Displayed, step.Locator ?? string.Empty);
                });
                return null;

            case MobileStepAction.AssertNotVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return AssertionEngine.CheckNotVisible(el is not null, el is not null && el.Displayed, step.Locator ?? string.Empty);
                });
                return null;

            case MobileStepAction.AssertNumber:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null
                        ? $"Az elem nem található: {step.Locator}"
                        : AssertionEngine.CheckNumber(el.Text, step.Value);
                });
                return null;

            case MobileStepAction.AssertScreenshot:
                {
                    var failure = AssertionEngine.CheckScreenshot(() => ((ITakesScreenshot)driver).GetScreenshot().AsByteArray, step.Value);
                    if (failure is not null)
                        throw new AssertionFailedException(failure);
                    return null;
                }

            case MobileStepAction.Close:
                driver.Quit();
                _driver = null;
                return null;

            case MobileStepAction.PressBack:
                // Appium AndroidDriver.PressKeyCode — az Android KEYCODE_BACK értéke 4.
                // Ugyanazt csinálja, mint amikor a felhasználó a telefon Vissza gombját
                // nyomja meg (fizikai vagy szoftveres navigációs sáv).
                driver.PressKeyCode(4);
                return null;

            case MobileStepAction.TapPoint:
            {
                var n = ParseRelativeNumbers(step.Value, 2, "Koppintás");
                TouchHold(driver, n[0], n[1], 60);
                return null;
            }

            case MobileStepAction.LongPressPoint:
            {
                var n = ParseRelativeNumbers(step.Value, 2, "Hosszan nyomás");
                TouchHold(driver, n[0], n[1], n.Length > 2 ? (int)Math.Clamp(n[2], 300, 5000) : 800);
                return null;
            }

            case MobileStepAction.SwipePoints:
            {
                var n = ParseRelativeNumbers(step.Value, 4, "Húzás");
                SwipeBetween(driver, n[0], n[1], n[2], n[3], n.Length > 4 ? (int)Math.Clamp(n[4], 80, 3000) : 300);
                return null;
            }

            case MobileStepAction.PinchOpen:
            case MobileStepAction.PinchClose:
            {
                var n = ParseRelativeNumbers(step.Value, 2, "Nagyítás/kicsinyítés");
                Pinch(driver, n[0], n[1], n.Length > 2 ? n[2] : 40, action == MobileStepAction.PinchOpen);
                return null;
            }

            default:
                throw new NotSupportedException($"Ismeretlen művelet: {action}");
        }
    }

    // ===================== KOORDINÁTÁS GESZTUSOK (a képernyő relatív pontjaival) =====================

    /// <summary>"0.5;0.8;300" → számok. Tizedespont és tizedesvessző is elfogadott, az elválasztó pontosvessző.</summary>
    private static double[] ParseRelativeNumbers(string? value, int minCount, string what)
    {
        var parts = (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var numbers = new List<double>();
        foreach (var part in parts)
        {
            if (!double.TryParse(part.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var number))
                throw new InvalidOperationException($"{what}: érvénytelen szám az Értékben: \"{part}\". Formátum: 0.50;0.82 (pontosvesszővel elválasztva).");
            numbers.Add(number);
        }

        if (numbers.Count < minCount)
            throw new InvalidOperationException($"{what}: az Érték legalább {minCount} számot vár, pontosvesszővel elválasztva (pl. 0.50;0.82).");

        return numbers.ToArray();
    }

    private static (int X, int Y) ToPixels(AndroidDriver driver, double relativeX, double relativeY)
    {
        var size = driver.Manage().Window.Size;
        return ((int)Math.Round(Math.Clamp(relativeX, 0, 1) * (size.Width - 1)),
                (int)Math.Round(Math.Clamp(relativeY, 0, 1) * (size.Height - 1)));
    }

    /// <summary>Koppintás (rövid tartás) vagy hosszan nyomás egy ponton.</summary>
    private static void TouchHold(AndroidDriver driver, double relativeX, double relativeY, int holdMilliseconds)
    {
        var (x, y) = ToPixels(driver, relativeX, relativeY);
        var touch = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch);
        var seq = new ActionSequence(touch, 0);
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, x, y, TimeSpan.Zero));
        seq.AddAction(touch.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seq.AddAction(touch.CreatePause(TimeSpan.FromMilliseconds(holdMilliseconds)));
        seq.AddAction(touch.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));
        driver.PerformActions(new List<ActionSequence> { seq });
    }

    /// <summary>Húzás két megadott pont között, a megadott időtartam alatt.</summary>
    private static void SwipeBetween(AndroidDriver driver, double x1, double y1, double x2, double y2, int durationMilliseconds)
    {
        var (startX, startY) = ToPixels(driver, x1, y1);
        var (endX, endY) = ToPixels(driver, x2, y2);

        var touch = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch);
        var seq = new ActionSequence(touch, 0);
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, startX, startY, TimeSpan.Zero));
        seq.AddAction(touch.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, endX, endY, TimeSpan.FromMilliseconds(durationMilliseconds)));
        seq.AddAction(touch.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));
        driver.PerformActions(new List<ActionSequence> { seq });
    }

    /// <summary>Kétujjas nagyítás (széthúzás) vagy kicsinyítés (összehúzás) a megadott pont körül, vízszintes irányban.</summary>
    private static void Pinch(AndroidDriver driver, double relativeX, double relativeY, double spreadPercent, bool open)
    {
        var size = driver.Manage().Window.Size;
        var (centerX, centerY) = ToPixels(driver, relativeX, relativeY);

        var farOffset = (int)(size.Width * Math.Clamp(spreadPercent, 10, 90) / 100.0 / 2);
        var nearOffset = Math.Max(12, (int)(size.Width * 0.04));
        // A két ujj mindig a képernyőn belül maradjon.
        centerX = Math.Clamp(centerX, farOffset + 2, Math.Max(farOffset + 2, size.Width - farOffset - 2));

        var from = open ? nearOffset : farOffset;
        var to = open ? farOffset : nearOffset;

        var fingerA = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch, "fingerA");
        var fingerB = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch, "fingerB");
        var seqA = new ActionSequence(fingerA, 0);
        var seqB = new ActionSequence(fingerB, 0);

        seqA.AddAction(fingerA.CreatePointerMove(CoordinateOrigin.Viewport, centerX - from, centerY, TimeSpan.Zero));
        seqB.AddAction(fingerB.CreatePointerMove(CoordinateOrigin.Viewport, centerX + from, centerY, TimeSpan.Zero));
        seqA.AddAction(fingerA.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seqB.AddAction(fingerB.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seqA.AddAction(fingerA.CreatePointerMove(CoordinateOrigin.Viewport, centerX - to, centerY, TimeSpan.FromMilliseconds(450)));
        seqB.AddAction(fingerB.CreatePointerMove(CoordinateOrigin.Viewport, centerX + to, centerY, TimeSpan.FromMilliseconds(450)));
        seqA.AddAction(fingerA.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));
        seqB.AddAction(fingerB.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));

        driver.PerformActions(new List<ActionSequence> { seqA, seqB });
    }

    /// <summary>
    /// Felvételkor a tükrön végzett gesztus továbbítása az eszközre. Appium-munkamenettel a lépés ugyanúgy fut le, mint
    /// futtatáskor; munkamenet nélkül (tisztán ADB) a koppintás, a hosszan nyomás és a húzás küldhető el.
    /// Igaz, ha az eszköz megkapta a gesztust.
    /// </summary>
    public async Task<bool> TryForwardGestureAsync(TestStep step, CancellationToken cancellationToken = default)
    {
        var action = Enum.Parse<MobileStepAction>(step.Action);

        if (IsRunning)
        {
            await ExecuteStepAsync(step, cancellationToken);
            return true;
        }

        if (action is not (MobileStepAction.TapPoint or MobileStepAction.LongPressPoint or MobileStepAction.SwipePoints))
            return false; // a kétujjas gesztushoz Appium-munkamenet kell

        var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);
        var (width, height) = await ResolveDeviceScreenSizeAsync(adbPath, cancellationToken);
        if (width <= 0 || height <= 0)
            return false;

        var n = ParseRelativeNumbers(step.Value, action == MobileStepAction.SwipePoints ? 4 : 2, "Gesztus");
        int Px(double v, int max) => (int)Math.Round(Math.Clamp(v, 0, 1) * (max - 1));
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        string arguments;
        switch (action)
        {
            case MobileStepAction.TapPoint:
                arguments = string.Create(inv, $"shell input tap {Px(n[0], width)} {Px(n[1], height)}");
                break;
            case MobileStepAction.LongPressPoint:
                var hold = n.Length > 2 ? (int)Math.Clamp(n[2], 300, 5000) : 800;
                arguments = string.Create(inv, $"shell input swipe {Px(n[0], width)} {Px(n[1], height)} {Px(n[0], width)} {Px(n[1], height)} {hold}");
                break;
            default:
                var ms = n.Length > 4 ? (int)Math.Clamp(n[4], 80, 3000) : 300;
                arguments = string.Create(inv, $"shell input swipe {Px(n[0], width)} {Px(n[1], height)} {Px(n[2], width)} {Px(n[3], height)} {ms}");
                break;
        }

        await RunAdbTextAsync(adbPath, arguments, cancellationToken);
        return true;
    }

    // ===================== GESZTUSOK (W3C Actions - stabil, nem "TouchAction") =====================

    private static void LongPress(AndroidDriver driver, IWebElement element)
    {
        var center = new System.Drawing.Point(
            element.Location.X + element.Size.Width / 2,
            element.Location.Y + element.Size.Height / 2);

        var touch = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch);
        var seq = new ActionSequence(touch, 0);
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, center.X, center.Y, TimeSpan.Zero));
        seq.AddAction(touch.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seq.AddAction(touch.CreatePause(TimeSpan.FromMilliseconds(800)));
        seq.AddAction(touch.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));
        driver.PerformActions(new List<ActionSequence> { seq });
    }

    private static void Swipe(AndroidDriver driver, string direction)
    {
        var size = driver.Manage().Window.Size;
        int startX, startY, endX, endY;

        switch (direction.Trim().ToLowerInvariant())
        {
            case "down":
            case "le":
                startX = endX = size.Width / 2;
                startY = (int)(size.Height * 0.2);
                endY = (int)(size.Height * 0.8);
                break;
            case "left":
            case "balra":
                startY = endY = size.Height / 2;
                startX = (int)(size.Width * 0.8);
                endX = (int)(size.Width * 0.2);
                break;
            case "right":
            case "jobbra":
                startY = endY = size.Height / 2;
                startX = (int)(size.Width * 0.2);
                endX = (int)(size.Width * 0.8);
                break;
            case "up":
            case "fel":
            default:
                startX = endX = size.Width / 2;
                startY = (int)(size.Height * 0.8);
                endY = (int)(size.Height * 0.2);
                break;
        }

        var touch = new OpenQA.Selenium.Interactions.PointerInputDevice(PointerKind.Touch);
        var seq = new ActionSequence(touch, 0);
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, startX, startY, TimeSpan.Zero));
        seq.AddAction(touch.CreatePointerDown(OpenQA.Selenium.Interactions.MouseButton.Left));
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, (startX + endX) / 2, (startY + endY) / 2, TimeSpan.FromMilliseconds(80)));
        seq.AddAction(touch.CreatePointerMove(CoordinateOrigin.Viewport, endX, endY, TimeSpan.FromMilliseconds(80)));
        seq.AddAction(touch.CreatePointerUp(OpenQA.Selenium.Interactions.MouseButton.Left));
        driver.PerformActions(new List<ActionSequence> { seq });
    }

    private static void ScrollToElement(AndroidDriver driver, string locator, LocatorType type, TimeSpan timeout, int elementIndex = 0)
    {
        var by = ToBy(locator, type);
        const int maxAttempts = 8;

        for (var i = 0; i < maxAttempts; i++)
        {
            if (driver.FindElements(by).Count > elementIndex)
                return;

            Swipe(driver, "Up");
            Thread.Sleep(300);
        }

        throw new TimeoutException($"Az elem nem található görgetés után sem: {locator}");
    }

    // ===================== EMULÁTOR / ADB SEGÉDLET =====================

    private static void WaitForDevice(string adbPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = RunAdb(adbPath, "devices");
            if (output.Contains("\tdevice"))
                return;
            Thread.Sleep(1000);
        }
        throw new TimeoutException("Az emulátor nem jelent meg az adb devices listában időben.");
    }

    private static void WaitForBootCompleted(string adbPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = RunAdb(adbPath, "shell getprop sys.boot_completed");
            if (output.Trim() == "1")
                return;
            Thread.Sleep(1500);
        }
        throw new TimeoutException("Az emulátor nem fejezte be a bootolást időben.");
    }

    private static string RunAdb(string adbPath, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
            return string.Empty;

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    // ===================== ESZKÖZ-ÁLLAPOT (Mobil nézet eszköz-sávja) =====================

    /// <summary>
    /// Lekérdezi az ADB-n keresztül látott, elsőként csatlakoztatott eszköz állapotát és
    /// (ha elérhető) a hardver-modell nevét. A Mobil nézet "Csatlakoztatva: Samsung Galaxy S23"
    /// jellegű állapot-sávja hívja, kézi Frissítés gombra vagy a nézet betöltésekor (és mostantól
    /// automatikusan, időzítve is — lásd MobileTestViewModel._deviceStatusTimer).
    ///
    /// Ez a metódus független az aktív Appium session-től (_driver-től) — pusztán az ADB-t
    /// hívja közvetlenül, ezért akkor is működik, ha még nincs elindítva a StartAsync/
    /// LaunchApp (vagyis ellenőrizni lehet vele a fizikai kapcsolatot, mielőtt egyáltalán
    /// elindítanál egy tesztet).
    /// </summary>
    public Task<MobileDeviceInfo> GetConnectedDeviceInfoAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            string adbPath;
            try
            {
                adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);
            }
            catch (InvalidOperationException)
            {
                // Nincs elérhető adb.exe (SDK hiányzik/hiányos) — ez nem hiba ebben a
                // kontextusban, egyszerűen "nincs csatlakoztatott eszköz" állapotot jelent,
                // a felhasználó úgyis kap külön figyelmeztetést a hiányzó SDK-ról.
                return new MobileDeviceInfo { IsConnected = false };
            }

            var devicesOutput = RunAdb(adbPath, "devices");

            // Az "adb devices" kimenete soronként: "<serial>\t<state>", az első sor egy
            // fejléc ("List of devices attached"), amit át kell ugrani.
            var deviceLine = devicesOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Skip(1)
                .FirstOrDefault(line => line.Contains('\t'));

            if (deviceLine is null)
                return new MobileDeviceInfo { IsConnected = false };

            var parts = deviceLine.Split('\t', StringSplitOptions.TrimEntries);
            var serialNumber = parts[0];
            var state = parts.Length > 1 ? parts[1] : "";

            if (state != "device")
            {
                // "unauthorized" (az USB-hibakeresési engedélykérés még nincs elfogadva a
                // telefonon) vagy "offline" — látszik az eszköz, de nem használható.
                return new MobileDeviceInfo
                {
                    IsConnected = false,
                    IsUnauthorizedOrOffline = true,
                    SerialNumber = serialNumber
                };
            }

            var deviceModel = RunAdb(adbPath, $"-s {serialNumber} shell getprop ro.product.model").Trim();

            return new MobileDeviceInfo
            {
                IsConnected = true,
                SerialNumber = serialNumber,
                DeviceModel = string.IsNullOrWhiteSpace(deviceModel) ? null : deviceModel
            };
        }, cancellationToken);
    }

    private void StopEmulatorProcess()
    {
        try
        {
            if (_emulatorProcess is { HasExited: false })
            {
                _emulatorProcess.Kill();
                _emulatorProcess.WaitForExit();
            }
        }
        catch { /* ha már leállt, nem gond */ }
        finally
        {
            _emulatorProcess = null;
        }
    }

    // ===================== SEGÉDMETÓDUSOK =====================

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    // ===================== FELVEVŐ MÓD (Recorder) — ESZKÖZ-NATÍV BEMENET =====================
    // FONTOS: ez a felvevő NEM a PC egerét figyeli (az élő kijelző képére kattintást),
    // hanem a TELEFONON TÉNYLEGESEN végzett érintéseket — "adb shell getevent" (nyers
    // Linux input event stream) segítségével, ami minden koppintást/húzást/Vissza gomb-
    // nyomást lát, függetlenül attól, melyik alkalmazásban történt.
    //
    // KORLÁTOK, amiket érdemes tudni:
    // - A nyers touch-koordináták kalibrációja (a képernyő tényleges felbontásához
    //   igazítása) és a getevent-kimenet PONTOS FORMÁTUMA gyártónként/Android-
    //   verziónként ELTÉRHET — ha egy adott telefonon nem működne megbízhatóan, ez a
    //   leggyakoribb ok. Mind a "multitouch protocol A" (BTN_TOUCH DOWN/UP), mind a
    //   "protocol B" (ABS_MT_TRACKING_ID) jelzésmódot figyeljük, hogy minél több
    //   eszköztípust lefedjünk, de nincs garancia mindenre.
    // - A begépelt szöveg (SendKeys/Clear) felismeréséhez AKTÍV Appium-session kell
    //   (LaunchApp már lefutott) — session nélkül (csak adb-vel csatlakoztatva) a
    //   kattintás/hosszan nyomás/húzás/Vissza felismerése működik, a szövegbeírásé nem.

    /// <summary>Egy koppintást/hosszan nyomást jelez — a ViewModel a MEGLÉVŐ
    /// CaptureElementAtAsync-nek adja tovább, ugyanúgy, mintha az élő kijelző képére
    /// kattintottak volna PC-egérrel, csak itt a koordináták a telefon TÉNYLEGES
    /// érintéséből származnak.</summary>
    public event Action<double, double, bool>? TapGestureDetected;

    /// <summary>Egy húzó-gesztust jelez, a magyar irány-szóval ("Fel"/"Le"/"Balra"/"Jobbra").</summary>
    public event Action<string>? SwipeGestureDetected;

    /// <summary>A telefon Vissza gombjának (fizikai vagy szoftveres navigációs sáv)
    /// megnyomását jelzi.</summary>
    public event Action? BackButtonDetected;

    public bool IsDeviceRecording => _deviceInputProcess is not null;

    private Process? _deviceInputProcess;
    private CancellationTokenSource? _deviceInputCts;
    private int _touchMaxX = -1;
    private int _touchMaxY = -1;
    private int _deviceScreenWidth;
    private int _deviceScreenHeight;
    private int _rawX = -1;
    private int _rawY = -1;
    private bool _touchIsDown;
    private int _touchDownRawX;
    private int _touchDownRawY;
    private DateTime _touchDownTime;

    /// <summary>Elindítja a telefon-natív bemenet figyelését. Először kalibrál (lekéri a
    /// képernyő felbontását és a touch-szenzor nyers koordináta-tartományát), majd
    /// elindít egy háttér-folyamatot ("adb shell getevent -lt"), aminek a kimenetét
    /// folyamatosan olvassuk és értelmezzük.</summary>
    public async Task StartDeviceInputRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (_deviceInputProcess is not null)
            return;

        var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);

        var (width, height) = await ResolveDeviceScreenSizeAsync(adbPath, cancellationToken);
        _deviceScreenWidth = width;
        _deviceScreenHeight = height;

        await CalibrateTouchRangeAsync(adbPath, cancellationToken);

        _deviceInputCts = new CancellationTokenSource();
        var token = _deviceInputCts.Token;

        _deviceInputProcess = Process.Start(new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = "shell getevent -lt",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Nem sikerült elindítani az 'adb shell getevent' folyamatot.");

        _ = Task.Run(() => ReadDeviceInputLoop(_deviceInputProcess, token), CancellationToken.None);
    }

    /// <summary>Leállítja a telefon-natív bemenet figyelését — a háttér-folyamat és az
    /// olvasó szál leáll.</summary>
    public void StopDeviceInputRecording()
    {
        _deviceInputCts?.Cancel();

        try
        {
            if (_deviceInputProcess is { HasExited: false })
                _deviceInputProcess.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ha már időközben magától leállt volna, nem gond.
        }

        _deviceInputProcess?.Dispose();
        _deviceInputProcess = null;
        _touchIsDown = false;
        _awaitingDownPosition = false;
        _deviceInputCts = null;
        _rawX = -1;
        _rawY = -1;
    }

    /// <summary>"adb shell getevent -p" kimenetéből olvassa ki a touch-szenzor nyers
    /// koordináta-tartományát (ABS_MT_POSITION_X/Y "max" értéke) — enélkül a nyers
    /// koordinátákat nem tudnánk helyesen relatív (0..1) pozícióvá alakítani. Ha ez nem
    /// sikerülne (pl. eltérő getevent-kimenet formátum az adott gyártónál), -1 marad,
    /// és a képernyő pixel-felbontására esünk vissza tartalék gyanánt (sok eszközön a
    /// nyers touch-tartomány egyébként is megegyezik a pixel-felbontással).</summary>
    private async Task CalibrateTouchRangeAsync(string adbPath, CancellationToken cancellationToken)
    {
        try
        {
            var output = await RunAdbTextAsync(adbPath, "shell getevent -p", cancellationToken);
            _touchMaxX = ExtractAbsMax(output, "ABS_MT_POSITION_X");
            _touchMaxY = ExtractAbsMax(output, "ABS_MT_POSITION_Y");
        }
        catch
        {
            _touchMaxX = -1;
            _touchMaxY = -1;
        }
    }

    private static int ExtractAbsMax(string geteventPropOutput, string axisName)
    {
        var idx = geteventPropOutput.IndexOf(axisName, StringComparison.Ordinal);
        if (idx < 0)
            return -1;

        var windowLength = Math.Min(200, geteventPropOutput.Length - idx);
        var window = geteventPropOutput.Substring(idx, windowLength);
        var match = System.Text.RegularExpressions.Regex.Match(window, @"max\s+(\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : -1;
    }

    /// <summary>A háttérszálon fut, amíg a felvétel aktív — soronként olvassa a
    /// "getevent -lt" kimenetét, és minden sort a ProcessGeteventLine-nak ad tovább.</summary>
    private void ReadDeviceInputLoop(Process process, CancellationToken cancellationToken)
    {
        try
        {
            string? line;
            while (!cancellationToken.IsCancellationRequested && (line = process.StandardOutput.ReadLine()) is not null)
            {
                try { ProcessGeteventLine(line); }
                catch { /* egyetlen sor hibája ne szakítsa meg a teljes olvasást */ }
            }
        }
        catch
        {
            // A folyamat leállításakor (StopDeviceInputRecording -> Kill) a
            // StandardOutput.ReadLine() dobhat egy kivételt — ez normális, nem hiba.
        }
    }

    private static int ParseHexValue(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : "";
        return int.TryParse(last, System.Globalization.NumberStyles.HexNumber, null, out var value) ? value : -1;
    }

    /// <summary>Egyetlen "getevent -lt" kimeneti sort értelmez — koordináta-frissítés,
    /// érintés kezdete/vége, vagy Vissza gomb megnyomása. Mind a "protocol A"
    /// (BTN_TOUCH DOWN/UP), mind a "protocol B" (ABS_MT_TRACKING_ID) jelzésmódot
    /// figyeljük, hogy minél több eszköztípust lefedjünk — lásd a szakasz elején lévő
    /// KORLÁTOK megjegyzést.
    ///
    /// FONTOS: az érintés KEZDŐ POZÍCIÓJÁT NEM azonnal a BTN_TOUCH DOWN/ABS_MT_TRACKING_ID
    /// sornál rögzítjük — az esemény-csomagon belül ez a jelzés néha MEGELŐZI a hozzá
    /// tartozó ABS_MT_POSITION_X/Y sorokat, ami azt jelentené, hogy a rögzített
    /// "kezdőpont" még az ELŐZŐ érintés elavult koordinátája lenne. Ehelyett megvárjuk a
    /// SYN_REPORT-ot (ami egy esemény-csomag LEZÁRÁSÁT jelzi) — csak akkor rögzítjük a
    /// kezdőpontot, amikor már biztosan friss X/Y érkezett ehhez az érintéshez. Enélkül
    /// egy sima koppintás hamisan Húzásnak tűnhetett (mert a hibás kezdőpont és a
    /// tényleges végpont közt nagy volt a "látszólagos" távolság), és a rossz koordináta
    /// miatt "nem található elem" hibát is okozhatott.</summary>
    private void ProcessGeteventLine(string line)
    {
        if (line.Contains("ABS_MT_POSITION_X"))
        {
            _rawX = ParseHexValue(line);
            return;
        }

        if (line.Contains("ABS_MT_POSITION_Y"))
        {
            _rawY = ParseHexValue(line);
            return;
        }

        if (line.Contains("BTN_TOUCH") && line.Contains("DOWN") && !_touchIsDown)
        {
            BeginTouch();
            return;
        }

        if (line.Contains("ABS_MT_TRACKING_ID") && !line.Contains("ffffffff") && !_touchIsDown)
        {
            BeginTouch();
            return;
        }

        if (_touchIsDown && ((line.Contains("BTN_TOUCH") && line.Contains("UP"))
            || (line.Contains("ABS_MT_TRACKING_ID") && line.Contains("ffffffff"))))
        {
            EndTouch();
            return;
        }

        if (line.Contains("SYN_REPORT"))
        {
            if (_awaitingDownPosition && _rawX >= 0 && _rawY >= 0)
            {
                _touchDownRawX = _rawX;
                _touchDownRawY = _rawY;
                _awaitingDownPosition = false;
            }
            return;
        }

        if (line.Contains("KEY_BACK") && line.Contains("DOWN"))
        {
            BackButtonDetected?.Invoke();
        }
    }

    /// <summary>Igaz az érintés kezdete és az azt LEZÁRÓ SYN_REPORT között — eddig nem
    /// tudjuk biztosan, hogy a _rawX/_rawY már friss-e ehhez az érintéshez, lásd
    /// ProcessGeteventLine doksi.</summary>
    private bool _awaitingDownPosition;

    private void BeginTouch()
    {
        _touchIsDown = true;
        _touchDownTime = DateTime.UtcNow;
        _awaitingDownPosition = true;
    }

    /// <summary>Az érintés végén (felengedéskor) dönti el, hogy húzás (Swipe) vagy
    /// koppintás/hosszan-nyomás történt-e — az elmozdulás és az eltelt idő alapján,
    /// ugyanazzal az elvvel, mint a Desktop driver dupla kattintás-/drag&amp;drop-
    /// felismerése: relatív küszöb (a touch-tartomány kb. 6%-a) dönt húzás/koppintás
    /// között, 500ms az időbeli küszöb koppintás/hosszan-nyomás között.</summary>
    private void EndTouch()
    {
        _touchIsDown = false;

        // Ha idáig sosem érkezett SYN_REPORT megerősítő kezdőpont (lásd
        // ProcessGeteventLine doksi) — pl. mert az érintés annyira rövid volt, hogy nem
        // volt köztes esemény-csomag —, nem tudunk megbízható elmozdulást számolni.
        // Inkább kihagyjuk a gesztust, mint hogy egy hibás (elavult) kezdőpont alapján
        // tévesen Húzásnak érzékeljük, vagy rossz helyen keressünk elemet.
        if (_awaitingDownPosition)
            return;

        if (_rawX < 0 || _rawY < 0 || _touchDownRawX < 0 || _touchDownRawY < 0)
            return;

        var maxX = _touchMaxX > 0 ? _touchMaxX : _deviceScreenWidth;
        var maxY = _touchMaxY > 0 ? _touchMaxY : _deviceScreenHeight;
        if (maxX <= 0 || maxY <= 0)
            return;

        var downRelX = Math.Clamp((double)_touchDownRawX / maxX, 0, 1);
        var downRelY = Math.Clamp((double)_touchDownRawY / maxY, 0, 1);
        var upRelX = Math.Clamp((double)_rawX / maxX, 0, 1);
        var upRelY = Math.Clamp((double)_rawY / maxY, 0, 1);

        var dx = upRelX - downRelX;
        var dy = upRelY - downRelY;
        var elapsedMs = (DateTime.UtcNow - _touchDownTime).TotalMilliseconds;

        // A húzás felismeréséhez MOSTANTÓL távolság ÉS időtartam EGYÜTT kell — egy sima
        // (akár gyors, akár enyhén "remegő") koppintásnál is lehet néhány százaléknyi
        // látszólagos elmozdulás (érintés-érzékelő zaj, ujj apró elcsúszása), DE ez
        // szinte mindig NAGYON GYORSAN (jellemzően <120ms) történik — egy VALÓDI húzás
        // ennél hosszabb ideig tart, hiszen a felhasználó ténylegesen mozgatja az ujját
        // egy nagyobb távon. A küszöböt is megemeltem 6%-ról 15%-ra, hogy egy tipikus
        // (kisméretű) billentyűzet-gomb-kattintásnál keletkező zaj se váltson ki hamis
        // húzás-érzékelést.
        const double swipeDistanceThreshold = 0.15;
        const double swipeMinDurationMs = 120;
        var distanceExceeded = Math.Abs(dx) > swipeDistanceThreshold || Math.Abs(dy) > swipeDistanceThreshold;

        if (distanceExceeded && elapsedMs > swipeMinDurationMs)
        {
            var direction = Math.Abs(dx) > Math.Abs(dy)
                ? (dx > 0 ? "Jobbra" : "Balra")
                : (dy > 0 ? "Le" : "Fel");

            SwipeGestureDetected?.Invoke(direction);
            return;
        }

        var isLongPress = elapsedMs > 500;
        TapGestureDetected?.Invoke(downRelX, downRelY, isLongPress);
    }

    /// <summary>Egy MÁR RÖGZÍTETT lokátorra újra rálekérdez, és visszaadja az elem
    /// AKTUÁLIS szövegét — a Felvevő mód ezzel ellenőrzi, változott-e egy korábban
    /// megérintett szövegmező tartalma (a telefon saját billentyűzetén gépelve), mielőtt
    /// a következő gesztust feldolgozná. Csak AKTÍV Appium-session esetén működik —
    /// enélkül (csak adb-vel csatlakoztatva) null-t ad vissza, jelezve, hogy nem
    /// állapítható meg a szövegváltozás.</summary>
    public async Task<string?> TryReadElementTextAsync(string locator, LocatorType type, int elementIndex, CancellationToken cancellationToken = default)
    {
        if (_driver is null)
            return null;

        try
        {
            return await Task.Run(() =>
            {
                // IWebDriver-ként hívjuk (nem közvetlenül AndroidDriver-ként) — ugyanaz
                // az ok, mint a meglévő FindElement metódusban: az AndroidDriver saját,
                // Appium-specifikus FindElements-túlterhelése ReadOnlyCollection<AppiumElement>-et
                // ad vissza, ami NEM illik a FilterToDominantPackage szignatúrájához
                // (ReadOnlyCollection<IWebElement>) — az IWebDriver interfészen keresztül
                // hívva viszont a szabványos, IWebElement-alapú visszatérési típust kapjuk.
                var webDriver = (IWebDriver)_driver!;
                var matches = FilterToDominantPackage(webDriver.FindElements(ToBy(locator, type)));
                return elementIndex < matches.Count ? matches[elementIndex].Text : null;
            }, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Ugyanaz, mint a TryReadElementTextAsync, csak KÖZVETLENÜL ADB-vel (nem
    /// Appium-session-en keresztül) — LaunchApp/aktív session NÉLKÜL is működik, mert
    /// egy friss "adb shell uiautomator dump"-ot készít, és abban keresi meg a megadott
    /// lokátorral egyező elemet (ugyanazzal a "domináns package" szűréssel és 1-alapú
    /// indexeléssel, mint a GetElementAtRelativePointViaAdbAsync/BuildElementInfo). Ez
    /// teszi lehetővé, hogy a Felvevő szövegfelismerése TISZTÁN a tükrözéssel/
    /// csatlakoztatott eszközzel is működjön, LaunchApp lépés futtatása nélkül.</summary>
    public async Task<string?> TryReadElementTextViaAdbAsync(string locator, LocatorType type, int elementIndex, CancellationToken cancellationToken = default)
    {
        try
        {
            var adbPath = AndroidSdkLocator.ResolveAdbPath(SdkRootOverride);

            var xml = await DumpHierarchyAsync(adbPath, cancellationToken);
            if (xml is null)
                return null;

            var doc = ParseHierarchy(xml);
            var allElements = doc.Descendants().ToList();

            System.Collections.Generic.List<System.Xml.Linq.XElement> rawMatches;

            if (type == LocatorType.XPath)
            {
                // Az Appium-szerű (class-névvel átnevezett) hierarchián értékeljük ki az XPath-ot.
                rawMatches = System.Xml.XPath.Extensions.XPathSelectElements(doc, locator).ToList();
            }
            else
            {
                var attributeName = type switch
                {
                    LocatorType.Id => "resource-id",
                    LocatorType.AccessibilityId => "content-desc",
                    LocatorType.ClassName => "class",
                    LocatorType.Name => "text",
                    _ => "resource-id"
                };

                rawMatches = allElements.Where(e => e.Attribute(attributeName)?.Value == locator).ToList();
            }

            var scopedMatches = FilterToDominantPackage(rawMatches, e => e.Attribute("package")?.Value);

            return elementIndex < scopedMatches.Count ? scopedMatches[elementIndex].Attribute("text")?.Value : null;
        }
        catch
        {
            return null;
        }
    }

    private Task RunOnDriver(Action<AndroidDriver> action, CancellationToken cancellationToken)
    {
        EnsureSessionActive();
        return Task.Run(() => action(_driver!), cancellationToken);
    }

    private Task<T> RunOnDriver<T>(Func<AndroidDriver, T> func, CancellationToken cancellationToken)
    {
        EnsureSessionActive();
        return Task.Run(() => func(_driver!), cancellationToken);
    }

    private void EnsureSessionActive()
    {
        if (_driver is null)
            throw new InvalidOperationException("Nincs aktív alkalmazás-session — vegyél fel előbb egy 'LaunchApp' lépést.");
    }

    private static string RequireLocator(string? locator)
    {
        if (string.IsNullOrWhiteSpace(locator))
            throw new ArgumentException("A lokátor (vagy érték) mező kötelező ehhez a lépéstípushoz.");
        return locator;
    }

    private static (string Key, string Value) ParseKeyValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.Contains('='))
            throw new ArgumentException("Az Érték mezőben 'attribútum=érték' formátum szükséges, pl. checked=true.");

        var idx = raw.IndexOf('=');
        return (raw[..idx].Trim(), raw[(idx + 1)..].Trim());
    }

    /// <summary>elementIndex esetén az összes találatot lekéri (FindElements), a
    /// FilterToDominantPackage-dzsel kiszűri a nem a tesztelt alkalmazáshoz tartozó
    /// elemeket (lásd BuildElementInfo doksi a heurisztika indoklásáért — ugyanaz a
    /// "domináns package" logika, itt IWebElement-ekre alkalmazva), és a megadott
    /// 0-alapú indexűt adja vissza — ha kevesebb találat van, mint amennyi az index+1
    /// lenne, a WebDriverWait a timeout lejártáig újrapróbálkozik, majd
    /// WebDriverTimeoutException-t dob.</summary>
    // A WaitStrategyRunner számára: az elem pillanatnyi állapota; null, ha az elem közben elavult.
    private static ElementProbe? ProbeElement(IWebElement element)
    {
        try
        {
            var location = element.Location;
            var size = element.Size;
            return new ElementProbe(element.Displayed, element.Enabled, location.X, location.Y, size.Width, size.Height);
        }
        catch (StaleElementReferenceException)
        {
            return null;
        }
    }

    private static bool IsRetryableInteractionError(Exception ex) =>
        ex is ElementClickInterceptedException or ElementNotInteractableException or StaleElementReferenceException;

    private IWebElement FindElement(AndroidDriver driver, string locator, LocatorType type, TimeSpan timeout, int elementIndex = 0)
    {
        var wait = new WebDriverWait(driver, timeout);
        return wait.Until(d =>
        {
            var matches = FilterToDominantPackage(d.FindElements(ToBy(locator, type)));
            return elementIndex < matches.Count ? matches[elementIndex] : null;
        });
    }

    /// <summary>Egy nyers IWebElement-találati listát szűkít le a "domináns" (leggyakoribb)
    /// package-csoportra — lásd BuildElementInfo doksi a heurisztika indoklásáért. Ha
    /// legfeljebb 1 elem van, nincs mit szűrni, azt adjuk vissza változatlanul.</summary>
    private static System.Collections.Generic.List<IWebElement> FilterToDominantPackage(
        System.Collections.ObjectModel.ReadOnlyCollection<IWebElement> elements)
    {
        if (elements.Count <= 1)
            return elements.ToList();

        var withPackage = elements.Select(e =>
        {
            string? package;
            try { package = e.GetAttribute("package"); }
            catch { package = null; }
            return (Element: e, Package: package);
        }).ToList();

        var dominantPackage = withPackage
            .GroupBy(x => x.Package)
            .OrderByDescending(g => g.Count())
            .First().Key;

        return withPackage.Where(x => x.Package == dominantPackage).Select(x => x.Element).ToList();
    }

    /// <summary>A ClassName lokátort szándékosan XPath-ra fordítjuk ("//{locator}"), NEM a
    /// Selenium natív By.ClassName-jét használjuk — az utóbbi az Appium/UiAutomator2
    /// "UiSelector"-alapú keresési mechanizmusára épül, ami MAUI CollectionView-szerű,
    /// több egyforma osztályú elemet tartalmazó UI-knál megbízhatatlanul csak 1 találatot
    /// adhat vissza (megfigyelt, reprodukált hiba), miközben az Inspector (PageSource-
    /// alapú) helyesen az összeset látja. Az Appium XPath-keresője más, PageSource-szerű
    /// mechanizmust használ, ami konzisztensen ugyanazokat a találatokat adja, mint amit
    /// az Inspectorban láttál — ezért ezzel megszűnik az eltérés a kettő között.</summary>
    private static By ToBy(string locator, LocatorType type) => type switch
    {
        LocatorType.Id => By.Id(locator),
        LocatorType.XPath => By.XPath(locator),
        LocatorType.ClassName => By.XPath($"//{locator}"),
        // Androidon nincs "name" attribútum — a Name lokátor a megjelenített szövegre ("text")
        // keres, ugyanúgy, mint a Windowsnál a Name a látható felirat. Az Elemkereső is ezt adja.
        LocatorType.Name => By.XPath($"//*[@text={XPathLiteral(locator)}]"),
        LocatorType.AccessibilityId => OpenQA.Selenium.Appium.MobileBy.AccessibilityId(locator),
        _ => throw new NotSupportedException($"'{type}' lokátor-típus nem támogatott mobil automatizálásnál (Id, XPath, ClassName, Name, AccessibilityId közül választhatsz).")
    };

    public void Dispose()
    {
        StopDeviceInputRecording();
        try { _driver?.Quit(); } catch { /* ignore */ }
        _driver?.Dispose();
        _appiumService?.Dispose();
        StopEmulatorProcess();
    }
}
