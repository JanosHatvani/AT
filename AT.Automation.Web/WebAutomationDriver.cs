using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using AT.Core.Assertions;
using AT.Core.Contracts;
using AT.Core.Models;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Firefox;
using OpenQA.Selenium.Interactions;
using OpenQA.Selenium.Support.UI;

namespace AT.Automation.Web;

/// <summary>
/// Selenium-alapú megvalósítás, mindhárom böngészőre (Chrome / Firefox / Edge).
/// A driver-bináris feloldását a Selenium 4.6+ beépített Selenium Manager-je végzi
/// automatikusan — a régi kézi driver-verzió-ellenőrzés (DriverValidator) és a
/// hardcode-olt "Tools" mappás .exe elérési utak megszűntek, mert erre a
/// modern Seleniumban már nincs szükség.
/// </summary>
public sealed class WebAutomationDriver : IAutomationDriver, IDisposable
{
    private IWebDriver? _driver;

    public string PlatformName => "Web";
    public bool IsRunning => _driver is not null;

    /// <summary>Igaz, ha a LEGUTÓBB végrehajtott lépésnél az elsődleges lokátor nem volt
    /// megtalálható, és a driver a tartalék (FallbackLocator) lokátorral tudta csak
    /// megtalálni az elemet — a ViewModel ezt ellenőrzi minden sikeres ExecuteStepAsync
    /// után, hogy figyelmeztető üzenetet mutasson. Minden ExecuteStepAsync hívás elején
    /// false-ra áll vissza.</summary>
    public bool LastStepUsedFallbackLocator { get; private set; }

    /// <summary>Melyik böngészőt indítsa a StartAsync — a Web-oldal UI-ja állítja be futtatás előtt.</summary>
    public BrowserType Browser { get; set; } = BrowserType.Chrome;

    /// <summary>Ablak nélküli (headless) böngésző — a parancssori futtató (--headless) állítja be.</summary>
    public bool Headless { get; set; }

    /// <summary>
    /// Igaz, ha a jelenlegi session egy "remote debugging" porton keresztül csatlakozott
    /// böngészőhöz tartozik (nem egy StartAsync által indított, önálló, kizárólag
    /// automatizálásra szánt példányhoz). Ez önmagában NEM dönti el, hogy a StopAsync
    /// ténylegesen bezárja-e a böngészőt — lásd _weLaunchedAttachedBrowser.
    /// </summary>
    public bool IsAttachedToExistingBrowser { get; private set; }

    /// <summary>
    /// Igaz, ha a csatlakoztatott böngészőt MI MAGUNK indítottuk el (mert a debug-porton
    /// semmi nem futott még), tehát ez egy kizárólag az Elem-kereső miatt létrejött,
    /// eldobható debug-példány — ilyenkor a StopAsync/Dispose BIZTONSÁGGAL bezárhatja,
    /// amikor a felhasználó végzett. Ha viszont MÁR KORÁBBAN futott valami ezen a porton
    /// (pl. a felhasználó saját, parancsikonnal debug-módra állított, mindennapi
    /// böngészője), ezt false-ra állítjuk — azt a böngészőt SOHA nem zárjuk be
    /// automatikusan, csak leválasztjuk róla a vezérlést.
    /// </summary>
    private bool _weLaunchedAttachedBrowser;

    private const int ChromiumDebugPort = 9222;

    // ===================== ÉLETCIKLUS =====================

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not null)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            _driver = Browser switch
            {
                BrowserType.Chrome => CreateChrome(Headless),
                BrowserType.Firefox => CreateFirefox(Headless),
                BrowserType.Edge => CreateEdge(Headless),
                _ => throw new ArgumentOutOfRangeException(nameof(Browser), Browser, null)
            };
            IsAttachedToExistingBrowser = false;
        }, cancellationToken);
    }

    /// <summary>
    /// Csatlakozik egy MÁR FUTÓ, "remote debugging" móddal indított Chromium-alapú
    /// böngészőhöz (Chrome vagy Edge) — NEM indít új, önálló, kizárólag automatizálásra
    /// szánt böngészőpéldányt. Ha a megadott porton (alapértelmezetten 9222) még nem fut
    /// ilyen böngésző, EGYETLEN egyszer elindítja (egy teljesen normál, látható ablakként,
    /// amiben a felhasználó szabadon navigálhat), és megvárja, amíg válaszol. Minden
    /// további hívás — amíg ez az ablak nyitva van — UGYANEHHEZ csatlakozik, nem nyit
    /// új ablakot. A Firefox-hoz jelenleg nem támogatott ez a mód (más, nem-CDP-alapú
    /// remote protokollt használ) — ott a normál StartAsync-ra esik vissza.
    /// </summary>
    public Task AttachToRunningBrowserAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not null)
            return Task.CompletedTask;

        if (Browser == BrowserType.Firefox)
            return StartAsync(cancellationToken);

        return Task.Run(() =>
        {
            var executableName = Browser == BrowserType.Edge ? "msedge" : "chrome";

            // Még a böngésző elindítása ELŐTT: ha a böngésző vagy a meghajtója hiányzik, érthető hibával megállunk.
            BrowserDrivers.RequireDriverDirectory(Browser);

            // FONTOS: ezt a MI KAPCSOLÁSUNK ELŐTT kell megnézni — ha itt már fut valami,
            // az egy MÁR KORÁBBAN, nem általunk indított böngésző (pl. a felhasználó saját,
            // parancsikonnal debug-módra állított Chrome-ja), amit soha nem szabad
            // automatikusan bezárnunk.
            var wasAlreadyRunning = IsDebugPortOpen(ChromiumDebugPort);

            if (!wasAlreadyRunning)
                LaunchDebugModeBrowser(executableName, ChromiumDebugPort);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (!IsDebugPortOpen(ChromiumDebugPort))
            {
                if (DateTime.UtcNow > deadline)
                    throw new InvalidOperationException(
                        $"A debug módú {(Browser == BrowserType.Edge ? "Edge" : "Chrome")} nem indult el időben. " +
                        "Ellenőrizd, hogy a böngésző telepítve van-e, és nem blokkolja-e tűzfal/vírusirtó.");
                Thread.Sleep(300);
            }

            if (Browser == BrowserType.Edge)
            {
                var options = new EdgeOptions { DebuggerAddress = $"127.0.0.1:{ChromiumDebugPort}" };
                // A HideCommandPromptWindow enélkül egy látható konzolablakot nyitna a
                // helyi msedgedriver.exe-nek — ez a maga a driver "közvetítő" folyamata,
                // nem a böngésző, a felhasználónak semmi dolga vele.
                var service = EdgeDriverService.CreateDefaultService(BrowserDrivers.RequireDriverDirectory(BrowserType.Edge));
                service.HideCommandPromptWindow = true;
                _driver = new EdgeDriver(service, options);
            }
            else
            {
                var options = new ChromeOptions { DebuggerAddress = $"127.0.0.1:{ChromiumDebugPort}" };
                var service = ChromeDriverService.CreateDefaultService(BrowserDrivers.RequireDriverDirectory(BrowserType.Chrome));
                service.HideCommandPromptWindow = true;
                _driver = new ChromeDriver(service, options);
            }

            IsAttachedToExistingBrowser = true;
            _weLaunchedAttachedBrowser = !wasAlreadyRunning;
        }, cancellationToken);
    }

    /// <summary>Gyors, ~500ms-es próbálkozással ellenőrzi, hogy fut-e már valami a megadott
    /// porton — ha igen, feltételezzük, hogy az a korábban általunk indított debug-módú
    /// böngésző (mivel ez a port nem szokványos, ütközés esélye elhanyagolható).</summary>
    private static bool IsDebugPortOpen(int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var result = client.BeginConnect("127.0.0.1", port, null, null);
            var connected = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(500));
            if (connected)
                client.EndConnect(result);
            return connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Az általunk indított debug-módú böngésző folyamat-objektuma — ezt
    /// KÖZVETLENÜL állítjuk le bezáráskor (CloseBrowserForceAsync), NEM a Selenium
    /// driver.Quit()-jára hagyatkozva. Ez azért fontos, mert amikor a ChromeDriver egy
    /// MÁR FUTÓ böngészőhöz csatlakozik "debuggerAddress"-en keresztül (nem ő indította
    /// a folyamatot közvetlenül a saját ChromeDriverService-én keresztül), a Quit() sok
    /// esetben NEM zárja be ténylegesen a böngészőt — csak a WebDriver-session-t
    /// fejezi be, a böngésző-ablak nyitva marad. A saját magunk által indított folyamat
    /// kilövése (Kill) viszont garantáltan működik.</summary>
    private Process? _launchedBrowserProcess;

    /// <summary>
    /// Elindít egy Chrome/Edge-et "remote debugging" móddal — ez egy TELJESEN NORMÁL,
    /// látható böngészőablak, amiben a felhasználó szabadon navigálhat, bejelentkezhet,
    /// könyvjelzőzhet, stb., mintha csak simán megnyitotta volna a böngészőt. A
    /// --remote-debugging-port kapcsoló miatt tudunk hozzá utólag csatlakozni (DevTools
    /// protokollon keresztül) — enélkül a kapcsoló nélkül induló, "hétköznapi" böngészőhöz
    /// SEMMILYEN automatizálási eszköz nem tud csatlakozni, ez böngésző-biztonsági
    /// korlátozás. Külön, ideiglenes profilmappát használ, hogy ne ütközzön a felhasználó
    /// "normál", nem debug-módú böngészőjével (a kettő nem futtatható ugyanazzal a
    /// profillal egyszerre).
    /// </summary>
    private void LaunchDebugModeBrowser(string executableName, int port)
    {
        var profileDir = Path.Combine(Path.GetTempPath(), $"AT-Studio-{executableName}-Debug-Profile");
        Directory.CreateDirectory(profileDir);

        // UseShellExecute=false + a folyamat-objektum elmentése — enélkül (UseShellExecute
        // =true esetén) nem biztos, hogy a visszaadott Process a TÉNYLEGES böngésző-
        // folyamatra mutat (némely gépen a ShellExecute csak egy indító "launcher"
        // folyamatot ad vissza, ami rögtön ki is lép, miután elindította a valódi
        // böngészőt) — UseShellExecute=false-szal a .NET a megadott .exe-t KÖZVETLENÜL
        // indítja el egy gyerekfolyamatként, aminek életciklusát megbízhatóan tudjuk követni.
        // CSERÉBE viszont a teljes elérési utat magunknak kell feloldanunk (lásd
        // ResolveBrowserExecutablePath) — a puszta "chrome"/"msedge" név, amit korábban
        // a ShellExecute az "App Paths" registry-n keresztül automatikusan feloldott,
        // UseShellExecute=false mellett már nem elég.
        _launchedBrowserProcess = Process.Start(new ProcessStartInfo
        {
            FileName = ResolveBrowserExecutablePath(executableName),
            // A --remote-allow-origins=* KÖTELEZŐ Chrome 111+ verziótól — enélkül a
            // böngésző elutasítja/instabillá teszi a külső DevTools-kapcsolatokat
            // (amit a Selenium a csatlakozáshoz használ), ami pont olyan, időszakos,
            // nehezen visszakövethető hibákban nyilvánul meg, mint az ERR_NAME_NOT_RESOLVED
            // manuálisan beírt URL-eknél — miközben a kezdőlap (helyi, nem hálózati
            // navigáció) még simán betöltődik, ezért tűnhet úgy, mintha "majdnem" működne.
            Arguments = $"--remote-debugging-port={port} --remote-allow-origins=* --user-data-dir=\"{profileDir}\" --no-first-run --no-default-browser-check",
            UseShellExecute = false
        });
    }

    /// <summary>A régi kód UseShellExecute=true mellett a Windows "App Paths" registry-
    /// bejegyzését használta a puszta "chrome"/"msedge" név feloldásához — mivel most
    /// UseShellExecute=false-ra váltottunk (hogy a folyamat-objektumot megbízhatóan
    /// tudjuk követni/kilőni), ezt a feloldást explicit magunknak kell elvégeznünk.</summary>
    private static string ResolveBrowserExecutablePath(string executableName)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var registryPath = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{executableName}.exe";
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(registryPath)
                    ?? Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registryPath);

                if (key?.GetValue(null) as string is { } registryPathValue && File.Exists(registryPathValue))
                    return registryPathValue;
            }
        }
        catch
        {
            // Ha a registry-olvasás bármiért hibázna, egyszerűen a lenti tartalék
            // útvonalakkal próbálkozunk tovább.
        }

        // Végső tartalék: a leggyakoribb telepítési helyek, ha a registry-bejegyzés
        // valamiért hiányozna.
        var fallbackCandidates = executableName == "msedge"
            ? new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
            }
            : new[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
            };

        foreach (var candidate in fallbackCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        // Ha semmi nem vált be, visszaadjuk az eredeti nevet — a Process.Start ekkor
        // valószínűleg hibázni fog, de legalább egyértelmű "nem található" hibát kapsz,
        // nem egy hamis "sikeresen elindult, de nem követhető" állapotot.
        return executableName;
    }

    /// <summary>Közvetlenül, az OS-folyamatot leállítva bezárja a MI ÁLTALUNK indított
    /// debug-böngészőt (ha volt ilyen) — a Selenium driver.Quit()-jától FÜGGETLENÜL,
    /// mert az (lásd _launchedBrowserProcess doksi) attach-elt session-nél gyakran nem
    /// hatásos. Előbb megpróbálja "szelíden" (CloseMainWindow — ez engedi a böngészőnek
    /// elmenteni a munkamenet-állapotot, "Visszaállítja a korábbi lapokat" funkcióhoz),
    /// majd ha rövid időn belül nem záródna be magától, kényszerrel (Kill) megszünteti.</summary>
    private void KillLaunchedBrowserProcessIfAny()
    {
        var process = _launchedBrowserProcess;
        _launchedBrowserProcess = null;

        if (process is null)
            return;

        try
        {
            if (process.HasExited)
                return;

            process.CloseMainWindow();

            if (!process.WaitForExit(2000))
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ha már időközben magától bezáródott, vagy bármi más hiba történne itt,
            // nincs mit tenni — a lényeg, hogy ez sose dobjon tovább kivételt a hívónak.
        }
        finally
        {
            process.Dispose();
        }
    }

    private static IWebDriver CreateChrome(bool headless)
    {
        var options = new ChromeOptions();
        if (headless)
        {
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1920,1080");
        }
        else
            options.AddArgument("--start-maximized");
        var service = ChromeDriverService.CreateDefaultService(BrowserDrivers.RequireDriverDirectory(BrowserType.Chrome));
        service.HideCommandPromptWindow = true;
        return new ChromeDriver(service, options);
    }

    private static IWebDriver CreateFirefox(bool headless)
    {
        var options = new FirefoxOptions();
        if (headless)
        {
            options.AddArgument("-headless");
            options.AddArgument("--width=1920");
            options.AddArgument("--height=1080");
        }
        else
            options.AddArgument("--start-maximized");
        var service = FirefoxDriverService.CreateDefaultService(BrowserDrivers.RequireDriverDirectory(BrowserType.Firefox));
        service.HideCommandPromptWindow = true;
        var driver = new FirefoxDriver(service, options);
        if (!headless)
            driver.Manage().Window.Maximize();
        return driver;
    }

    private static IWebDriver CreateEdge(bool headless)
    {
        var options = new EdgeOptions();
        if (headless)
        {
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1920,1080");
        }
        var service = EdgeDriverService.CreateDefaultService(BrowserDrivers.RequireDriverDirectory(BrowserType.Edge));
        service.HideCommandPromptWindow = true;
        var driver = new EdgeDriver(service, options);
        if (!headless)
            driver.Manage().Window.Maximize();
        return driver;
    }

    /// <summary>
    /// Mindig TÉNYLEGESEN bezárja a böngészőt, függetlenül attól, hogy csatlakoztunk-e
    /// hozzá (IsAttachedToExistingBrowser) vagy mi indítottuk — ezt a "Böngésző bezárása"
    /// gomb hívja, ami egy EXPLICIT, szándékos felhasználói döntés, nem egy mellékhatásos,
    /// automatikus leállás (mint pl. az Elem-kereső bezárása, amit a StopAsync véd). Ha a
    /// felhasználó rákattint a "Böngésző bezárása" gombra, helyénvaló, hogy tényleg
    /// bezáródjon, akkor is, ha épp egy már korábban futó böngészőhöz csatlakoztunk.
    /// </summary>
    public Task CloseBrowserForceAsync(CancellationToken cancellationToken = default)
    {
        var driver = _driver;
        _driver = null;
        IsAttachedToExistingBrowser = false;
        _weLaunchedAttachedBrowser = false;

        return Task.Run(() =>
        {
            if (driver is not null)
            {
                try { driver.Quit(); } catch { /* ha ez nem hatásos (attach-elt session), a lenti Kill mindenképp bezárja */ }
                driver.Dispose();
            }

            // A driver.Quit() attach-elt session-nél (debuggerAddress) gyakran NEM zárja
            // be ténylegesen a böngészőt — ezért, ha MI indítottuk a folyamatot, azt
            // közvetlenül, az OS-szinten is leállítjuk, a Selenium-tól függetlenül.
            KillLaunchedBrowserProcessIfAny();
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        var driver = _driver;
        // Csak akkor hagyjuk érintetlenül a böngészőt, ha CSATLAKOZTUNK egy MÁR KORÁBBAN
        // is futó, nem általunk indított böngészőhöz (pl. a felhasználó saját, parancs-
        // ikonnal debug-módra állított Chrome-ja). Ha MI magunk indítottuk a debug-
        // böngészőt (mert a porton semmi nem futott még), azt biztonsággal, elvárt módon
        // bezárjuk — ez egy kizárólag az Elem-kereső miatt létrejött, eldobható példány.
        var shouldPreserveBrowser = IsAttachedToExistingBrowser && !_weLaunchedAttachedBrowser;
        _driver = null;
        IsAttachedToExistingBrowser = false;
        _weLaunchedAttachedBrowser = false;

        if (driver is null && shouldPreserveBrowser)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            if (shouldPreserveBrowser)
            {
                // A felhasználó saját, már korábban is futó böngészőjénél NEM hívunk
                // Quit()-et/Kill-t — az bezárná a böngészőt is. Egyszerűen leválasztjuk a
                // vezérlést, a böngésző (és a felhasználó tabjai/munkamenete) nyitva
                // és érintetlenül marad. (KillLaunchedBrowserProcessIfAny ilyenkor
                // amúgy is no-op lenne, mert _launchedBrowserProcess null, hiszen nem mi
                // indítottuk ezt a böngészőt.)
                return;
            }

            if (driver is not null)
            {
                try { driver.Quit(); } catch { /* ha ez nem hatásos (attach-elt session), a lenti Kill mindenképp bezárja */ }
                driver.Dispose();
            }

            KillLaunchedBrowserProcessIfAny();
        }, cancellationToken);
    }

    // ===================== EGYSZERŰ MŰVELETEK (IAutomationDriver szerződés) =====================

    public Task NavigateAsync(string target, CancellationToken cancellationToken = default)
        => RunOnDriver(d => d.Navigate().GoToUrl(target), cancellationToken);

    public Task ClickAsync(string locator, LocatorType locatorType, CancellationToken cancellationToken = default)
        => RunOnDriver(d => FindElement(d, locator, locatorType, DefaultTimeout).Click(), cancellationToken);

    public Task SendKeysAsync(string locator, LocatorType locatorType, string text, CancellationToken cancellationToken = default)
        => RunOnDriver(d => FindElement(d, locator, locatorType, DefaultTimeout).SendKeys(KeyTokens.ToSeleniumKeys(text)), cancellationToken);

    public Task<byte[]> GetScreenshotAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d => ((ITakesScreenshot)d).GetScreenshot().AsByteArray, cancellationToken);

    // ===================== TELJES LÉPÉS-VÉGREHAJTÁS (a lépéslista UI ezt hívja) =====================

    /// <summary>Egy összeállított TestStep végrehajtása — ez fedi le a régi WebMethods összes műveletét.</summary>
    public async Task ExecuteStepAsync(TestStep step, CancellationToken cancellationToken = default)
    {
        LastStepUsedFallbackLocator = false;
        EnsureStarted();

        // Ha a felhasználó közben bezárta a böngészőablakot, a Selenium-munkamenet megszűnt
        // ("invalid session id"), de a driver még él. Navigálásnál ez veszélytelenül helyreállítható
        // (új böngésző indul), minden más lépésnél érthető hibaüzenetet adunk.
        if (!await Task.Run(IsSessionAlive, cancellationToken))
        {
            if (step.Action != nameof(WebStepAction.Navigate))
                throw new InvalidOperationException("A böngészőablak bezárult, a munkamenet megszűnt. Indítsd újra a tesztet (a Navigálás lépés új böngészőt nyit).");

            await DiscardDeadSessionAsync();
            await StartAsync(cancellationToken);
        }

        await Task.Run(() => ExecuteStepCore(step), cancellationToken);
    }

    // Él-e még a böngészőmunkamenet? Egy bezárt fül még nem a munkamenet vége: ha van másik
    // ablak, átváltunk rá.
    private bool IsSessionAlive()
    {
        var d = _driver;
        if (d is null)
            return false;

        try
        {
            _ = d.CurrentWindowHandle;
            return true;
        }
        catch (NoSuchWindowException)
        {
            try
            {
                var handles = d.WindowHandles;
                if (handles.Count > 0)
                {
                    d.SwitchTo().Window(handles[0]);
                    return true;
                }
            }
            catch
            {
                // a munkamenet is megszűnt
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private Task DiscardDeadSessionAsync()
    {
        var dead = _driver;
        _driver = null;
        IsAttachedToExistingBrowser = false;
        _weLaunchedAttachedBrowser = false;

        return Task.Run(() =>
        {
            if (dead is null)
                return;
            try { dead.Quit(); } catch { }
            try { dead.Dispose(); } catch { }
        });
    }

    private void ExecuteStepCore(TestStep step)
    {
        var driver = _driver!;
        var timeout = TimeSpan.FromSeconds(Math.Max(1, step.TimeoutSeconds));
        var action = Enum.Parse<WebStepAction>(step.Action);

        // A TestStep.ElementIndex 1-alapú, emberi számozású (1 = első elem) — itt váltjuk
        // 0-alapú tömb-indexre, amit a FindElements(...)[index] vár.
        var elementIndex = Math.Max(0, (step.ElementIndex ?? 1) - 1);

        // "Self-healing": ha az elsődleges lokátor a Timeout-on belül nem található, és
        // van megadva tartalék lokátor, azzal próbálkozunk újra, mielőtt hibásnak
        // jelölnénk a lépést.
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

        // Elem-interakció a lépés várakozási stratégiája szerint (lásd WaitStrategy): megvárja,
        // hogy az elem látható / kattintható / stabil legyen, és átmeneti hibánál (takarja egy
        // másik elem, újrarajzolódott) a timeout-on belül újrapróbálja.
        void Interact(Action<IWebElement> interaction) => WaitStrategyRunner.Interact<IWebElement>(
            Element, ProbeElement, interaction, IsRetryableInteractionError,
            step.WaitStrategy, timeout, message => new WebDriverTimeoutException(message));

        switch (action)
        {
            case WebStepAction.Navigate:
                driver.Navigate().GoToUrl(step.Value ?? string.Empty);
                break;

            case WebStepAction.Click:
                Interact(webEl => webEl.Click());
                break;

            case WebStepAction.DoubleClick:
                Interact(webEl => new Actions(driver).DoubleClick(webEl).Perform());
                break;

            case WebStepAction.RightClick:
                Interact(webEl => new Actions(driver).ContextClick(webEl).Perform());
                break;

            case WebStepAction.SendKeys:
                Interact(webEl => webEl.SendKeys(KeyTokens.ToSeleniumKeys(step.Value)));
                break;

            case WebStepAction.Clear:
                Interact(webEl => webEl.Clear());
                break;

            case WebStepAction.Hover:
                Interact(webEl => new Actions(driver).MoveToElement(webEl).Perform());
                break;

            case WebStepAction.SelectByText:
                Interact(webEl => new SelectElement(webEl).SelectByText(step.Value ?? string.Empty));
                break;

            case WebStepAction.SelectByValue:
                Interact(webEl => new SelectElement(webEl).SelectByValue(step.Value ?? string.Empty));
                break;

            case WebStepAction.DragAndDrop:
                Interact(webSource =>
                {
                    var webTarget = FindElement(driver, RequireLocator(step.TargetLocator), step.TargetLocatorType, timeout);
                    new Actions(driver).DragAndDrop(webSource, webTarget).Perform();
                });
                break;

            case WebStepAction.Wait:
                Thread.Sleep(timeout);
                break;

            case WebStepAction.WaitVisible:
                Wait().Until(_ => Element().Displayed);
                break;

            case WebStepAction.WaitClickable:
                Wait().Until(_ => Element().Enabled);
                break;

            case WebStepAction.WaitPresent:
                Wait().Until(d => d.FindElements(ToBy(RequireLocator(step.Locator), step.LocatorType)).Count > elementIndex);
                break;

            case WebStepAction.WaitAbsent:
                Wait().Until(d => d.FindElements(ToBy(RequireLocator(step.Locator), step.LocatorType)).Count <= elementIndex);
                break;

            case WebStepAction.WaitHasText:
                Wait().Until(_ => Element().Text.Contains(step.Value ?? string.Empty));
                break;

            case WebStepAction.WaitHasClass:
                Wait().Until(_ => (Element().GetAttribute("class") ?? string.Empty).Contains(step.Value ?? string.Empty));
                break;

            case WebStepAction.WaitHasValue:
                Wait().Until(_ => (Element().GetAttribute("value") ?? string.Empty).Contains(step.Value ?? string.Empty));
                break;

            case WebStepAction.WaitHasStyle:
                Wait().Until(_ => (Element().GetAttribute("style") ?? string.Empty).Contains(step.Value ?? string.Empty));
                break;

            case WebStepAction.WaitHasAttribute:
                {
                    var (attr, val) = ParseKeyValue(step.Value);
                    Wait().Until(_ => (Element().GetAttribute(attr) ?? string.Empty).Contains(val));
                    break;
                }

            case WebStepAction.WaitHasCssValue:
                {
                    var (prop, val) = ParseKeyValue(step.Value);
                    Wait().Until(_ => (Element().GetCssValue(prop) ?? string.Empty).Contains(val));
                    break;
                }

            // ===== ELLENŐRZŐ LÉPÉSEK (assert) — a timeout-on belül újrapróbálják, utána AssertionFailedException =====
            case WebStepAction.StoreText:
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
                break;
            }

            case WebStepAction.AssertText:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextEquals(el.Text, step.Value);
                });
                break;

            case WebStepAction.AssertTextContains:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextContains(el.Text, step.Value);
                });
                break;

            case WebStepAction.AssertVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return AssertionEngine.CheckVisible(el is not null, el is not null && el.Displayed, step.Locator ?? string.Empty);
                });
                break;

            case WebStepAction.AssertNotVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return AssertionEngine.CheckNotVisible(el is not null, el is not null && el.Displayed, step.Locator ?? string.Empty);
                });
                break;

            case WebStepAction.AssertUrl:
                AssertionEngine.Poll(timeout, () => AssertionEngine.CheckUrl(driver.Url, step.Value));
                break;

            case WebStepAction.AssertNumber:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = ProbeNow();
                    return el is null
                        ? $"Az elem nem található: {step.Locator}"
                        : AssertionEngine.CheckNumber(string.IsNullOrWhiteSpace(el.Text) ? el.GetAttribute("value") : el.Text, step.Value);
                });
                break;

            case WebStepAction.AssertScreenshot:
                {
                    var failure = AssertionEngine.CheckScreenshot(() => ((ITakesScreenshot)driver).GetScreenshot().AsByteArray, step.Value);
                    if (failure is not null)
                        throw new AssertionFailedException(failure);
                    break;
                }

            default:
                throw new NotSupportedException($"Ismeretlen művelet: {step.Action}");
        }
    }

    // ===================== ELEM-KERESŐ (Inspector) =====================
    // A böngészőbe injektált JS folyamatosan figyeli, mi van az egér alatt — így a
    // tényleges "elolvasás" pillanatában (a UI-oldali 3 mp-es delay lejártakor) nem kell
    // kattintani semmire, csak a JS-oldali változót kiolvasni.

    private const string HoverTrackerScript = @"
        (function() {
            if (window.__atHoverAttached) return;
            window.__atHoverAttached = true;
            window.__atLastHover = null;
            document.addEventListener('mousemove', function(e) {
                var el = document.elementFromPoint(e.clientX, e.clientY);
                if (el) window.__atLastHover = el;
            }, true);
        })();";

    private const string ReadHoverScript = @"
        var el = window.__atLastHover;
        if (!el) return null;
        function atXPath(node) {
            if (node.id) return '//*[@id=""' + node.id + '""]';
            var parts = [];
            while (node && node.nodeType === 1) {
                var idx = 1, sib = node.previousElementSibling;
                while (sib) { if (sib.tagName === node.tagName) idx++; sib = sib.previousElementSibling; }
                parts.unshift(node.tagName.toLowerCase() + '[' + idx + ']');
                node = node.parentElement;
            }
            return '/' + parts.join('/');
        }
        function matchInfo(listFn) {
            try {
                var arr = Array.prototype.slice.call(listFn());
                var idx = arr.indexOf(el);
                return { count: arr.length, index: idx < 0 ? 0 : (idx + 1) };
            } catch (e) {
                return { count: 0, index: 0 };
            }
        }
        var idVal = el.id || '';
        var nameVal = el.getAttribute('name') || '';
        var classVal = (typeof el.className === 'string') ? el.className.trim() : '';

        var idInfo = idVal ? matchInfo(function() { return document.querySelectorAll('[id=""' + idVal + '""]'); }) : { count: 0, index: 0 };
        var nameInfo = nameVal ? matchInfo(function() { return document.getElementsByName(nameVal); }) : { count: 0, index: 0 };
        var classInfo = classVal ? matchInfo(function() {
            var sel = '.' + classVal.split(/\s+/).join('.');
            return document.querySelectorAll(sel);
        }) : { count: 0, index: 0 };


        // ---------- További jelöltek: csak az kerül be, ami ténylegesen erre az elemre illeszkedik ----------
        var extras = [];
        var seen = {};
        var tag = el.tagName.toLowerCase();
        function cssInfo(sel) {
            try {
                var a = Array.prototype.slice.call(document.querySelectorAll(sel));
                var i = a.indexOf(el);
                return { count: a.length, index: i < 0 ? 0 : i + 1 };
            } catch (e) { return null; }
        }
        function xpInfo(xp) {
            try {
                var r = document.evaluate(xp, document, null, XPathResult.ORDERED_NODE_SNAPSHOT_TYPE, null);
                var idx = 0;
                for (var i = 0; i < r.snapshotLength; i++) { if (r.snapshotItem(i) === el) { idx = i + 1; break; } }
                return { count: r.snapshotLength, index: idx };
            } catch (e) { return null; }
        }
        function add(type, label, value, info) {
            if (!value || !info || info.count === 0 || info.index === 0) return;
            var key = type + '|' + value;
            if (seen[key]) return;
            seen[key] = true;
            if (extras.length >= 14) return;
            extras.push({ type: type, label: label, value: value, matchIndex: info.index, matchCount: info.count });
        }
        function cssStr(s) { return '""' + String(s).replace(/\\/g, '\\\\').replace(/""/g, '\\""') + '""'; }
        function xpStr(s) {
            s = String(s);
            if (s.indexOf('""') < 0) return '""' + s + '""';
            if (s.indexOf(""'"") < 0) return ""'"" + s + ""'"";
            return 'concat(""' + s.split('""').join('"", \'""\', ""') + '"")';
        }
        function cssEsc(s) { return (window.CSS && CSS.escape) ? CSS.escape(s) : s.replace(/([^\w-])/g, '\\$1'); }

        // 1) Tesztelésre szánt attribútumok (a legstabilabbak)
        ['data-testid', 'data-test', 'data-test-id', 'data-cy', 'data-qa', 'data-automation-id', 'data-automationid', 'data-id'].forEach(function(a) {
            var v = el.getAttribute(a);
            if (v) { var sel = '[' + a + '=' + cssStr(v) + ']'; add('CssSelector', 'CSS (' + a + ')', sel, cssInfo(sel)); }
        });

        // 2) Kisegítő / leíró attribútumok
        ['aria-label', 'placeholder', 'title', 'alt'].forEach(function(a) {
            var v = el.getAttribute(a);
            if (v) { var sel = tag + '[' + a + '=' + cssStr(v) + ']'; add('CssSelector', 'CSS (' + a + ')', sel, cssInfo(sel)); }
        });

        // 3) tag + type + name, tag + name
        var typeVal = el.getAttribute('type') || '';
        if (nameVal) {
            var selName = tag + (typeVal ? '[type=' + cssStr(typeVal) + ']' : '') + '[name=' + cssStr(nameVal) + ']';
            add('CssSelector', 'CSS (tag + name)', selName, cssInfo(selName));
            add('XPath', 'XPath (name)', '//' + tag + '[@name=' + xpStr(nameVal) + ']', xpInfo('//' + tag + '[@name=' + xpStr(nameVal) + ']'));
        }

        // 4) Hivatkozás: href és link szöveg
        var text = (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim();
        if (tag === 'a') {
            var href = el.getAttribute('href');
            if (href) { var selHref = 'a[href=' + cssStr(href) + ']'; add('CssSelector', 'CSS (href)', selHref, cssInfo(selHref)); }
            if (text && text.length <= 80) {
                var xpLink = '//a[normalize-space(.)=' + xpStr(text) + ']';
                var li = xpInfo(xpLink);
                add('LinkText', 'Link szöveg', text, li);
            }
        }

        // 5) Szöveg alapú XPath (rövid, látható szöveg)
        if (text && text.length <= 60) {
            var xpText = '//' + tag + '[normalize-space(.)=' + xpStr(text) + ']';
            add('XPath', 'XPath (szöveg)', xpText, xpInfo(xpText));
        }

        // 6) Beviteli mező: a hozzá tartozó címke (label) alapján
        try {
            if (el.labels && el.labels.length > 0) {
                var lt = (el.labels[0].innerText || el.labels[0].textContent || '').replace(/\s+/g, ' ').trim();
                if (lt && lt.length <= 60) {
                    var xpLabel = '//label[normalize-space(.)=' + xpStr(lt) + ']/following::' + tag + '[1]';
                    add('XPath', 'XPath (címke: ' + lt + ')', xpLabel, xpInfo(xpLabel));
                }
            }
        } catch (e) {}

        // 7) Tag + osztályok
        if (classVal) {
            var selClass = tag + '.' + classVal.split(/\s+/).map(cssEsc).join('.');
            add('CssSelector', 'CSS (tag + class)', selClass, cssInfo(selClass));
        }

        // 8) A legközelebbi azonosítóval rendelkező szülőtől számított rövid útvonal
        (function() {
            var parts = [];
            var node = el;
            while (node && node.nodeType === 1) {
                if (node !== el && node.id) {
                    var xpRel = '//*[@id=' + xpStr(node.id) + ']/' + parts.join('/');
                    add('XPath', 'XPath (szülő #' + node.id + ' alatt)', xpRel, xpInfo(xpRel));
                    return;
                }
                var idx = 1, sib = node.previousElementSibling;
                while (sib) { if (sib.tagName === node.tagName) idx++; sib = sib.previousElementSibling; }
                parts.unshift(node.tagName.toLowerCase() + '[' + idx + ']');
                node = node.parentElement;
            }
        })();

        // Az elemben látható adat (pl. a mezőben álló megrendelésszám): beviteli mezőnél az érték, egyébként a megjelenő szöveg.
        var shownText = '';
        try {
            var tg = el.tagName.toLowerCase();
            if (tg === 'input' || tg === 'textarea') shownText = el.value || '';
            else if (tg === 'select') shownText = (el.selectedOptions && el.selectedOptions.length) ? el.selectedOptions[0].text : '';
            else shownText = (el.innerText || el.textContent || '');
            shownText = shownText.replace(/\s+/g, ' ').trim();
            if (shownText.length > 300) shownText = shownText.substring(0, 300) + '…';
        } catch (e) { shownText = ''; }

        return JSON.stringify({
            tag: el.tagName.toLowerCase(),
            text: shownText,
            id: idVal,
            name: nameVal,
            className: classVal,
            xpath: atXPath(el),
            idMatchIndex: idInfo.index,
            idMatchCount: idInfo.count,
            nameMatchIndex: nameInfo.index,
            nameMatchCount: nameInfo.count,
            classNameMatchIndex: classInfo.index,
            classNameMatchCount: classInfo.count,
            extras: extras
        });";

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

    /// <summary>Elemkiemelés: a lépés elemét (elsődleges, hiányában tartalék lokátor) a nézetbe görgeti és
    /// pirosan felvillantja a böngészőben. Igaz, ha megtalálta az elemet. Hibát nem dob.</summary>
    public Task<bool> HighlightStepElementAsync(TestStep step, CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            try
            {
                var index = Math.Max(0, (step.ElementIndex ?? 1) - 1);

                IWebElement? Find(string? locator, LocatorType type)
                {
                    if (string.IsNullOrWhiteSpace(locator))
                        return null;
                    try
                    {
                        var matches = d.FindElements(ToBy(locator, type));
                        return index < matches.Count ? matches[index] : null;
                    }
                    catch { return null; }
                }

                var element = Find(step.Locator, step.LocatorType) ?? Find(step.FallbackLocator, step.FallbackLocatorType);
                if (element is null)
                    return false;

                ((IJavaScriptExecutor)d).ExecuteScript(@"
                    var e = arguments[0];
                    e.scrollIntoView({block: 'center', inline: 'center'});
                    var o = e.style.outline, s = e.style.boxShadow, n = 0;
                    var iv = setInterval(function () {
                        if (n % 2 === 0) { e.style.outline = '3px solid #ff3d71'; e.style.boxShadow = '0 0 12px 4px rgba(255,61,113,.7)'; }
                        else { e.style.outline = o; e.style.boxShadow = s; }
                        n++;
                        if (n >= 6) { clearInterval(iv); e.style.outline = o; e.style.boxShadow = s; }
                    }, 200);", element);
                return true;
            }
            catch
            {
                return false;
            }
        }, cancellationToken);

    /// <summary>Elindítja a böngészőben az egér-figyelést — az Elem-kereső "Inspect indítása" gombja hívja.</summary>
    public Task StartHoverTrackingAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d => ((IJavaScriptExecutor)d).ExecuteScript(HoverTrackerScript), cancellationToken);

    /// <summary>A delay lejártakor hívva visszaadja, milyen elem volt utoljára az egér alatt.</summary>
    public Task<WebInspectResult?> ReadLastHoveredElementAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            var raw = ((IJavaScriptExecutor)d).ExecuteScript(ReadHoverScript) as string;
            if (string.IsNullOrWhiteSpace(raw))
                return (WebInspectResult?)null;

            return System.Text.Json.JsonSerializer.Deserialize<WebInspectResult>(
                raw, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }, cancellationToken);

    // ===================== FELVEVŐ MÓD (Recorder) =====================
    // A böngészőbe injektált JS "capture" fázisban (harmadik paraméter: true) figyeli a
    // click, dblclick, contextmenu, change, dragstart és drop eseményeket az egész
    // dokumentumon — ezért olyan elemekre kattintva is elkapja az eseményt, amiken belül
    // van egy másik, mélyebb elem (pl. egy span egy gombon belül). A change esemény (NEM
    // input/keyup) szándékos: szövegmezőknél csak a fókusz elvesztésekor (blur) tüzel, a
    // VÉGSŐ értékkel — nem generál egy SendKeys lépést minden egyes lenyomott billentyűre.
    //
    // FONTOS KORLÁT a drag&drop-nál: csak a natív HTML5 drag-and-drop API-t (draggable
    // attribútum + dragstart/drop események) ismeri fel — sok modern JS-keretrendszer
    // (pl. React DnD, SortableJS, vagy egyéni Kanban-táblák) NEM ezt használja, hanem
    // egyéni mousedown/mousemove/mouseup-alapú "húzást" szimulál, amit ez a figyelő nem
    // tud elkapni. Ilyen esetben a húzás egyáltalán nem, vagy csak különálló
    // kattintásokként rögzülne.

    private const string RecorderAttachScript = @"
        (function() {
            if (window.__atRecorderAttached) return;
            window.__atRecorderAttached = true;
            window.__atPendingDragSource = null;

            var STORAGE_KEY = '__atRecordedQueue';

            // A sort SZÁNDÉKOSAN localStorage-ban tároljuk, NEM egy sima JS-változóban —
            // egy memóriabeli tömb megsemmisülne, amint az oldal navigál (pl. egy
            // menüpontra kattintva), MIELŐTT a C#-oldali lekérdezés (ami csak 600ms-enként
            // fut) egyáltalán kiolvashatná. A localStorage viszont AZONOS DOMAIN-en belüli
            // navigációt túlél — csak teljesen más domainre való átnavigálásnál vész el
            // (az elkerülhetetlen, ott úgyis más JS-kontextus, más storage van).
            function pushAction(action) {
                try {
                    var raw = localStorage.getItem(STORAGE_KEY);
                    var queue = raw ? JSON.parse(raw) : [];
                    queue.push(action);
                    localStorage.setItem(STORAGE_KEY, JSON.stringify(queue));
                } catch (e) {
                    // Ha a localStorage valamiért nem elérhető (pl. szigorú privát
                    // böngészés-beállítás, vagy betelt a tárhely-kvóta), csendben
                    // eldobjuk ezt az eseményt — a felvétel többi része folytatódik.
                }
            }

            function atXPath(node) {
                if (node.id) return '//*[@id=""' + node.id + '""]';
                var parts = [];
                while (node && node.nodeType === 1) {
                    var idx = 1, sib = node.previousElementSibling;
                    while (sib) { if (sib.tagName === node.tagName) idx++; sib = sib.previousElementSibling; }
                    parts.unshift(node.tagName.toLowerCase() + '[' + idx + ']');
                    node = node.parentElement;
                }
                return '/' + parts.join('/');
            }

            function bestLocator(el) {
                if (el.id) return { type: 'Id', value: el.id };
                var nameAttr = el.getAttribute('name');
                if (nameAttr) return { type: 'Name', value: nameAttr };
                return { type: 'XPath', value: atXPath(el) };
            }

            document.addEventListener('click', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1) return;
                var tag = el.tagName.toLowerCase();
                // Szövegbeviteli mezőkre kattintva NEM rögzítünk 'Click'-et — a
                // 'change' esemény úgyis fel fogja venni SendKeys-ként (vagy Clear-ként)
                // a végleges értékkel, egy plusz, felesleges Click lépés csak zajt adna.
                if (tag === 'input' || tag === 'textarea') return;

                var loc = bestLocator(el);
                // Azonnal, szinkron módon rögzítünk — semmilyen késleltetés, hogy egy
                // navigációt kiváltó kattintás is biztosan bekerüljön a (navigáció-
                // túlélő) localStorage-ba, mielőtt az oldal elnavigálna.
                pushAction({ action: 'Click', locatorType: loc.type, locator: loc.value, value: null });
            }, true);

            document.addEventListener('dblclick', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1) return;

                var loc = bestLocator(el);

                try {
                    var raw = localStorage.getItem(STORAGE_KEY);
                    var queue = raw ? JSON.parse(raw) : [];

                    // A böngésző egy dupla kattintásnál a 'dblclick' ELŐTT már kiadta
                    // mindkét 'click' eseményt is, amiket a fenti figyelő már rögzített —
                    // itt, UTÓLAG távolítjuk el a sor VÉGÉRŐL ezt a (legfeljebb) 2 Click
                    // bejegyzést, és egy DoubleClick-kel helyettesítjük. Csak a sor
                    // legvégén, egymás után álló, ugyanerre az elemre mutató Click-eket
                    // töröljük — amint egy nem-egyező bejegyzésbe ütközünk, megállunk,
                    // nehogy egy korábbi, független kattintást is véletlenül eltávolítsunk.
                    var removed = 0;
                    for (var i = queue.length - 1; i >= 0 && removed < 2; i--) {
                        var entry = queue[i];
                        if (entry.action === 'Click' && entry.locator === loc.value && entry.locatorType === loc.type) {
                            queue.splice(i, 1);
                            removed++;
                        } else {
                            break;
                        }
                    }

                    queue.push({ action: 'DoubleClick', locatorType: loc.type, locator: loc.value, value: null });
                    localStorage.setItem(STORAGE_KEY, JSON.stringify(queue));
                } catch (e) {
                    // Ha bármi hibázna, legalább egy DoubleClick-et rögzítsünk simán.
                    pushAction({ action: 'DoubleClick', locatorType: loc.type, locator: loc.value, value: null });
                }
            }, true);

            document.addEventListener('contextmenu', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1) return;
                var loc = bestLocator(el);
                pushAction({ action: 'RightClick', locatorType: loc.type, locator: loc.value, value: null });
            }, true);

            document.addEventListener('change', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1) return;
                var tag = el.tagName.toLowerCase();
                if (tag !== 'input' && tag !== 'textarea' && tag !== 'select') return;

                var loc = bestLocator(el);
                var isSelect = tag === 'select';

                if (!isSelect && el.value === '') {
                    // A mező a felvétel során ürült ki (a felhasználó törölte a
                    // tartalmát) — ezt 'Clear' lépésként rögzítjük, nem egy üres
                    // értékű SendKeys-ként.
                    pushAction({ action: 'Clear', locatorType: loc.type, locator: loc.value, value: null });
                    return;
                }

                pushAction({
                    action: isSelect ? 'SelectByText' : 'SendKeys',
                    locatorType: loc.type,
                    locator: loc.value,
                    value: isSelect ? (el.options[el.selectedIndex] ? el.options[el.selectedIndex].text : '') : el.value
                });
            }, true);

            // Natív HTML5 drag&drop (draggable=""true"" elemek) — lásd a metódus feletti
            // doksit a korlátról egyéni (nem natív) drag&drop-ot használó oldalaknál. Ez
            // szándékosan CSAK memóriában (window) tárolt átmeneti állapot, nem
            // localStorage-ban — egy húzás-és-elengedés eleve egyetlen oldalon belüli,
            // pillanatnyi gesztus, nem kell navigáció-túlélőnek lennie.
            document.addEventListener('dragstart', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1) return;
                window.__atPendingDragSource = bestLocator(el);
            }, true);

            document.addEventListener('drop', function(e) {
                var el = e.target;
                if (!el || el.nodeType !== 1 || !window.__atPendingDragSource) return;

                var targetLoc = bestLocator(el);
                pushAction({
                    action: 'DragAndDrop',
                    locatorType: window.__atPendingDragSource.type,
                    locator: window.__atPendingDragSource.value,
                    targetLocatorType: targetLoc.type,
                    targetLocator: targetLoc.value,
                    value: null
                });
                window.__atPendingDragSource = null;
            }, true);
        })();";

    private const string RecorderPollScript = @"
        var raw = localStorage.getItem('__atRecordedQueue');
        localStorage.removeItem('__atRecordedQueue');
        return raw || '[]';";

    private const string RecorderDetachScript = @"
        window.__atRecorderAttached = false;
        try { localStorage.removeItem('__atRecordedQueue'); } catch (e) {}";

    /// <summary>Elindítja a felvételt: beinjektálja az esemény-figyelő JS-t a böngésző
    /// MINDEN JELENLEG NYITOTT LAPJÁRA/ABLAKÁRA, nem csak arra az egyre, amelyiket a
    /// Selenium "aktuálisnak" ismer. Ez azért fontos, mert a debug-böngésző gyakran egy
    /// üres lappal nyílik meg, és ha a felhasználó ÚJ LAPOT nyit (Ctrl+T) a teszteléshez
    /// (ahelyett hogy ugyanabban a lapban navigálna tovább), a Selenium által eredetileg
    /// ismert lap üres marad, a ténylegesen használt, új lap pedig soha nem kapná meg a
    /// figyelőt — ezt tapasztalta a felhasználó "semmi nem kerül fel" tünetként. Idempotens
    /// laponként — ha egy adott lapon már fut a figyelés, nem duplázza a feliratkozásokat
    /// (lásd __atRecorderAttached flag a JS-ben).</summary>
    public Task StartRecordingAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            var originalHandle = SafeGetCurrentWindowHandle(d);

            foreach (var handle in d.WindowHandles.ToList())
            {
                try
                {
                    d.SwitchTo().Window(handle);
                    ((IJavaScriptExecutor)d).ExecuteScript(RecorderAttachScript);
                }
                catch
                {
                    // Egy adott lap hibája (pl. időközben bezáródott, vagy egy chrome://
                    // rendszer-oldal, ahova nem lehet szkriptet injektálni) ne akassza meg
                    // a többi lap feldolgozását.
                }
            }

            RestoreWindow(d, originalHandle);
        }, cancellationToken);

    /// <summary>Leállítja a felvételt MINDEN nyitott lapon — a JS-oldali figyelőket
    /// "kikapcsolja" (a flag visszaállításával; a document-re feliratkozott
    /// addEventListener-eket ez nem távolítja el ténylegesen, de üresen hagyja a
    /// queue-t, és egy új StartRecordingAsync hívás újra felül tudja írni az állapotot).</summary>
    public Task StopRecordingAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            var originalHandle = SafeGetCurrentWindowHandle(d);

            foreach (var handle in d.WindowHandles.ToList())
            {
                try
                {
                    d.SwitchTo().Window(handle);
                    ((IJavaScriptExecutor)d).ExecuteScript(RecorderDetachScript);
                }
                catch
                {
                    // Lásd StartRecordingAsync doksi — egy lap hibája ne akassza meg a többit.
                }
            }

            RestoreWindow(d, originalHandle);
        }, cancellationToken);

    /// <summary>Lekéri és KIÜRÍTI a felvételi sort MINDEN nyitott lapról — a ViewModel-
    /// oldali időzítő hívja rendszeresen (pl. 600ms-enként), amíg a felvétel aktív. Minden
    /// hívás csak az ELŐZŐ hívás óta, BÁRMELYIK lapon történt eseményeket adja vissza (a
    /// JS oldalon laponként külön queue van, ami kiürül olvasáskor), így nem lesz
    /// duplikáció, és az sem számít, melyik lapon dolgozik éppen a felhasználó.</summary>
    public Task<List<RecordedWebAction>> PollRecordedActionsAsync(CancellationToken cancellationToken = default)
        => RunOnDriver(d =>
        {
            var allActions = new List<RecordedWebAction>();
            var originalHandle = SafeGetCurrentWindowHandle(d);

            foreach (var handle in d.WindowHandles.ToList())
            {
                try
                {
                    d.SwitchTo().Window(handle);
                    var raw = ((IJavaScriptExecutor)d).ExecuteScript(RecorderPollScript) as string;
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;

                    var actions = System.Text.Json.JsonSerializer.Deserialize<List<RecordedWebAction>>(
                        raw, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (actions is not null)
                        allActions.AddRange(actions);
                }
                catch
                {
                    // Ha egy adott lapon a felhasználó közben navigált, és a JS-kontextus
                    // törlődött (window.__atRecordedQueue undefined), vagy a lap már be is
                    // záródott, egyszerűen nincs mit visszaadni onnan — a többi lap
                    // feldolgozása folytatódik.
                }
            }

            RestoreWindow(d, originalHandle);
            return allActions;
        }, cancellationToken);

    /// <summary>A WindowHandles bejárása közben ideiglenesen átváltunk másik lapra/
    /// ablakra — ezt hívjuk a bejárás végén, hogy a felhasználó szemszögéből (és a
    /// screenshot-készítés, Futtatás stb. szempontjából) minden maradjon úgy, ahogy
    /// volt, mielőtt elkezdtünk volna laponként végigmenni.</summary>
    private static void RestoreWindow(IWebDriver driver, string? originalHandle)
    {
        if (string.IsNullOrEmpty(originalHandle))
            return;

        try { driver.SwitchTo().Window(originalHandle); }
        catch { /* ha az eredeti lap időközben bezáródott, nincs hova visszaváltani */ }
    }

    private static string? SafeGetCurrentWindowHandle(IWebDriver driver)
    {
        try { return driver.CurrentWindowHandle; }
        catch { return null; }
    }

    // ===================== SEGÉDMETÓDUSOK =====================

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private Task RunOnDriver(Action<IWebDriver> action, CancellationToken cancellationToken)
    {
        EnsureStarted();
        return Task.Run(() => action(_driver!), cancellationToken);
    }

    private Task<T> RunOnDriver<T>(Func<IWebDriver, T> func, CancellationToken cancellationToken)
    {
        EnsureStarted();
        return Task.Run(() => func(_driver!), cancellationToken);
    }

    private void EnsureStarted()
    {
        if (_driver is null)
            throw new InvalidOperationException("A böngésző nincs elindítva — a Futtatás gomb ezt automatikusan megteszi.");
    }

    private static string RequireLocator(string? locator)
    {
        if (string.IsNullOrWhiteSpace(locator))
            throw new ArgumentException("A lokátor mező kötelező ehhez a lépéstípushoz.");
        return locator;
    }

    private static (string Key, string Value) ParseKeyValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.Contains('='))
            throw new ArgumentException("Az Érték mezőben 'kulcs=érték' formátum szükséges, pl. class=aktiv.");

        var idx = raw.IndexOf('=');
        return (raw[..idx].Trim(), raw[(idx + 1)..].Trim());
    }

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

    // Átmeneti hibák, amelyeknél érdemes a timeout-on belül újrapróbálni az interakciót.
    private static bool IsRetryableInteractionError(Exception ex) =>
        ex is ElementClickInterceptedException or ElementNotInteractableException or StaleElementReferenceException;

    private static IWebElement FindElement(IWebDriver driver, string locator, LocatorType type, TimeSpan timeout, int elementIndex = 0)
    {
        var wait = new WebDriverWait(driver, timeout);
        return wait.Until(d =>
        {
            var matches = d.FindElements(ToBy(locator, type));
            return elementIndex < matches.Count ? matches[elementIndex] : null;
        });
    }

    private static By ToBy(string locator, LocatorType type) => type switch
    {
        LocatorType.Id => By.Id(locator),
        LocatorType.XPath => By.XPath(locator),
        LocatorType.Name => By.Name(locator),
        LocatorType.ClassName => By.ClassName(locator),
        LocatorType.CssSelector => By.CssSelector(locator),
        LocatorType.LinkText => By.LinkText(locator),
        LocatorType.PartialLinkText => By.PartialLinkText(locator),
        LocatorType.TagName => By.TagName(locator),
        LocatorType.AccessibilityId => throw new NotSupportedException("AccessibilityId nem értelmezett webes automatizálásnál."),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public void Dispose()
    {
        var shouldPreserveBrowser = IsAttachedToExistingBrowser && !_weLaunchedAttachedBrowser;
        if (!shouldPreserveBrowser)
        {
            try { _driver?.Quit(); } catch { /* ignore */ }
            KillLaunchedBrowserProcessIfAny();
        }
    }
}

/// <summary>Egy, a Felvevő mód által a böngészőben elkapott esemény — a
/// WebTestViewModel ebből épít teljes TestStep-et.</summary>
public sealed class RecordedWebAction
{
    /// <summary>"Click", "SendKeys" vagy "SelectByText" — közvetlenül a WebStepAction
    /// enum értékének felel meg, a ViewModel Enum.Parse-szal alakítja át.</summary>
    public string Action { get; set; } = "";

    /// <summary>"Id", "Name" vagy "XPath" — közvetlenül a LocatorType enum értékének felel meg.</summary>
    public string LocatorType { get; set; } = "";

    public string Locator { get; set; } = "";
    public string? Value { get; set; }

    /// <summary>Csak "DragAndDrop" akciónál kitöltött mezők — a húzás CÉLPONTJÁN talált
    /// elem lokátora/típusa. A forrás a fenti Locator/LocatorType.</summary>
    public string? TargetLocator { get; set; }
    public string? TargetLocatorType { get; set; }
}