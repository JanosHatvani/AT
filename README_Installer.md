# AT Studio — Kiadás készítése (telepítő és portable ZIP)

Ez az útmutató megmutatja, hogyan készíthetsz az AT Studio-ból **telepítőt** és **portable ZIP-et**. Mindkettő önálló: a célgépen **nem kell .NET-et telepíteni**.

## Mit kapsz a végén

| Fájl | Mire való | Hol jön létre |
|---|---|---|
| `AT-Studio-Setup-1.0.0.exe` | Telepítő: Start menü, asztali ikon, eltávolítás a Vezérlőpultból | `Installer\Output\` |
| `AT-Studio-Portable-1.0.0.zip` | Kicsomagolás után azonnal futtatható, telepítés nélkül | a solution gyökere |

Mindkettőben két program van:

| Program | Mire való |
|---|---|
| `AT.App.exe` | Az AT Studio ablakos alkalmazás |
| `ATStudio.Cli.exe` | Parancssori futtató: tesztek indítása ablak nélkül (Feladatütemező, szkript, CI). A Súgó 22. fejezete írja le. |

A két programnak **ugyanabban a mappában** kell lennie.

---

## Gyors összefoglaló

Ha már minden be van állítva, a kiadás ennyi:

1. Régi kimenetek törlése.
2. Publish: `AT.App`, utána `AT.Cli` ugyanabba a mappába.
3. Telepítő: Inno Setup, Ctrl+F9.
4. ZIP: `Installer\create-portable-zip.bat`.
5. Kipróbálás egy tiszta gépen.

Az első alkalommal olvasd végig az **Egyszeri beállítás** részt.

---

## 1. Egyszeri beállítás

### 1.1. Amit telepíteni kell

- **.NET 9 SDK.** Visual Studio mellett valószínűleg megvan.
- **Inno Setup** a telepítőhöz: https://jrsoftware.org/isdl.php (a sima Inno Setup elég).

### 1.2. A solution szerkezete

A solutionban így kell lennie:

```
AT\
├── AT.sln
├── AT.App\
│   ├── AT.App.csproj
│   └── Properties\PublishProfiles\SelfContainedWinX64.pubxml
├── AT.Cli\                         ← parancssori futtató
│   ├── AT.Cli.csproj
│   └── Program.cs
├── AT.Core\, AT.Infrastructure\, AT.Automation.*\ ...
└── Installer\
    ├── ATStudioSetup.iss
    └── create-portable-zip.bat
```

Az `AT.Cli` projekt legyen benne az `AT.sln` fájlban is (Visual Studio: jobb klikk a solution-re → Add → Existing Project).

### 1.3. Az `AT.App.csproj` egy kis kiegészítése

Ha az `AT.App.csproj` hivatkozik az `AT.Cli` projektre, a publish ezt a hibát adja: *NETSDK1150 … non self-contained executable*. Ezt egy beállítással kerülheted el. Add hozzá az `AT.App.csproj` egyik `<PropertyGroup>` blokkjához:

```xml
<ValidateExecutableReferencesMatchSelfContained>false</ValidateExecutableReferencesMatchSelfContained>
```

A hivatkozás nem kötelező. Ha nincs a `.csproj`-ban `<ProjectReference ... AT.Cli ...>` sor, ez a beállítás sem kell.

### 1.4. Az installer GUID-ja

Az `ATStudioSetup.iss` fájlban az `AppId={{...}` sorban saját, egyedi GUID legyen (Inno Setup: **Tools → Generate GUID**). Ezt **soha ne változtasd meg** később: az installer ez alapján ismeri fel, hogy ugyanannak a programnak újabb verziója települ, és lecseréli a régit.

---

## 2. Publish (a program elkészítése)

Nyiss egy PowerShell-t, és lépj a solution gyökerébe (ahol az `AT.sln` van):

```powershell
cd C:\Users\hatva\source\repos\AT
```

### 2.1. Régi kimenetek törlése

```powershell
Get-ChildItem -Path . -Include bin,obj -Recurse -Directory | Remove-Item -Recurse -Force
```

### 2.2. A főprogram (AT.App)

```powershell
dotnet publish AT.App\AT.App.csproj -c Release -p:PublishProfile=AT.App\Properties\PublishProfiles\SelfContainedWinX64.pubxml
```

Néhány percig tarthat, mert a .NET runtime is bekerül. Ha hibát keresel, a részletes napló fájlba is menthető: add a parancs végére a `-v:detailed > publish-log.txt` részt.

### 2.3. A parancssori futtató (AT.Cli), ugyanabba a mappába

```powershell
dotnet publish AT.Cli\AT.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o AT.App\bin\Release\net9.0-windows\win-x64\publish
```

### 2.4. Ellenőrzés

A publish mappa: `AT.App\bin\Release\net9.0-windows\win-x64\publish\`

Ebben legyen benne:
- `AT.App.exe`
- `ATStudio.Cli.exe`

Gyors próba:

```powershell
AT.App\bin\Release\net9.0-windows\win-x64\publish\ATStudio.Cli.exe --help
```

Ez kiírja a parancssori kapcsolókat. Ha az `AT.App.exe` más nevű, az `ATStudio.Cli.exe` ezeket a neveket keresi: `AT.App.exe`, `ATStudio.exe`, `AT Studio.exe`. Más név esetén add meg az útvonalat az `AT_STUDIO_EXE` környezeti változóban.

---

## 3. Telepítő (.exe) készítése

1. Nyisd meg az **Inno Setup Compilert**.
2. **File → Open**, válaszd az `Installer\ATStudioSetup.iss` fájlt.
3. Nézd meg a `[Files]` részt. A telepítő forrása a publish mappa **teljes tartalma** legyen:
   ```
   Source: "..\AT.App\bin\Release\net9.0-windows\win-x64\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
   ```
   Így az `ATStudio.Cli.exe` külön beállítás nélkül bekerül. Ha a fájlok egyenként vannak felsorolva, vedd fel az `ATStudio.Cli.*` fájlokat is.
4. Nyomj **Ctrl+F9**-et (Build → Compile).
5. A kész telepítő: `Installer\Output\AT-Studio-Setup-1.0.0.exe`

**A telepítő mit csinál:**
- Bemásolja a programot, a .NET runtime-ot és az `AppiumRuntime` mappát.
- Megnézi, van-e böngésző a gépen (Chrome, Firefox vagy Edge). Ha nincs, tájékoztat, de nem akadályozza a telepítést.
- Az Android SDK-t **nem** telepíti, azt maga az AT Studio kínálja fel.

### Opcionális: `ATStudio.Cli.exe` a PATH-ban

Ha azt szeretnéd, hogy az `ATStudio.Cli.exe` bármelyik mappából teljes útvonal nélkül elérhető legyen, add hozzá az `ATStudioSetup.iss` fájlhoz a következőket. (A telepítőnek rendszergazdaként kell futnia: `PrivilegesRequired=admin`.)

```
[Tasks]
Name: "addtopath"; Description: "Az AT Studio mappájának hozzáadása a PATH-hoz (az ATStudio.Cli.exe bárhonnan elérhető lesz)"; GroupDescription: "Parancssori használat:"; Flags: unchecked

[Registry]
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\Session Manager\Environment"; \
    ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}"; \
    Tasks: addtopath; Check: NeedsAddPath(ExpandConstant('{app}'))

[Code]
function NeedsAddPath(Param: string): Boolean;
var
  OrigPath: string;
begin
  if not RegQueryStringValue(HKEY_LOCAL_MACHINE,
    'SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'Path', OrigPath) then
  begin
    Result := True;
    exit;
  end;
  Result := Pos(';' + UpperCase(Param) + ';', ';' + UpperCase(OrigPath) + ';') = 0;
end;
```

A módosítás csak az újonnan megnyitott parancssorokban látszik. Eltávolításkor a PATH-bejegyzés nem törlődik magától.

---

## 4. Portable ZIP készítése

Futtasd az `Installer\create-portable-zip.bat` fájlt. Dupla kattintással vagy parancssorból is működik, nem számít, honnan indítod.

A kész fájl: `AT-Studio-Portable-1.0.0.zip` a **solution gyökerében**.

A script megáll, ha hiányzik a publish mappa, az `AT.App.exe` vagy az `ATStudio.Cli.exe`, és kiírja, mit kell előbb elvégezni.

---

## 5. Kipróbálás tiszta gépen

A kiadás előtt próbáld ki egy olyan gépen vagy virtuális gépen, ahol **nincs** .NET és nincs fejlesztői környezet:

1. A telepítő lefut, és az AT Studio elindul.
2. Parancssorban, a telepítési mappában: `ATStudio.Cli.exe --help` kiírja a kapcsolókat.
3. Egy egyszerű Web teszt: `ATStudio.Cli.exe --run "TesztNeve.xml" --headless --report "C:\Temp\teszt.html"`. A riport elkészül, a kilépési kód 0.

Az **első Web futtatás internetkapcsolatot igényel**, mert ekkor tölti le a böngésző-drivert (Selenium Manager). Ha a Feladatütemezőből futtatod, az a feladat felhasználójának nevében történik, ezért az első futtatást ezzel a felhasználóval kézzel is érdemes elvégezni.

---

## 6. Új verzió kiadása

A verziószámot **két helyen** kell átírni:

1. `ATStudioSetup.iss` — `#define MyAppVersion "1.0.0"`
2. `create-portable-zip.bat` — `set VERSION=1.0.0`

Utána ismételd meg a 2–4. lépést. Az `AppId` GUID ne változzon.

---

## Mi van a csomagban, és mit kell külön telepíteni

| Rész | Csomagban van? | Mit kell a célgépen telepíteni |
|---|---|---|
| Desktop modul (FlaUI) | Igen | Semmit |
| Web modul (Selenium) | Igen, a driver az első használatkor letöltődik | Böngésző (Chrome, Firefox vagy Edge) |
| Mobil modul (Appium, Node.js runtime) | Igen, az `AppiumRuntime` mappában | Android SDK (az AT Studio telepíti, ha kéred) |
| Parancssori futtató | Igen | Semmit |
| PDF-riport | Nem | Microsoft Edge (Windows 10 és 11 része) vagy Google Chrome |

---

## Hibaelhárítás

| Üzenet vagy tünet | Ok és megoldás |
|---|---|
| `MSB1009: Project file does not exist` | Rossz mappából futtattad a parancsot. Lépj a solution gyökerébe (ahol az `AT.sln` van). |
| `NETSDK1150 … non self-contained executable` | Az `AT.App.csproj`-ban hiányzik a beállítás, lásd az 1.3 pontot. |
| A ZIP nem jött létre, az ablak azonnal bezárult | A régi script a futtatás helyétől függött. Az új változat bárhonnan működik, és megáll a hibánál. |
| „A publish mappa nem található” | Előbb futtasd le a 2. lépést (a 2.2 és a 2.3 is). |
| „Hiányzik az ATStudio.Cli.exe” | Hagytad ki a 2.3 lépést. |
| A telepítőben nincs `ATStudio.Cli.exe` | A `[Files]` rész nem a teljes publish mappát másolja, lásd a 3. lépés 3. pontját. |
| VS Code-ban dobozok vannak az ékezetes betűk körül | Ez a Korlátozott mód (Restricted Mode), a fájl rendben van. Kattints a bal alsó „Restricted Mode” feliratra, és válaszd a Trust lehetőséget. |

---

## Kód-aláírás (code signing)

Jelenleg a telepítő és az `.exe` fájlok **nincsenek aláírva**, ezért a Windows SmartScreen telepítéskor „Ismeretlen kiadó” figyelmeztetést mutat.

Aláíráskor **mindent** alá kell írni: az `AT.App.exe` és az `ATStudio.Cli.exe` programot, valamint a telepítőt. Az aláíratlan `ATStudio.Cli.exe` szigorúbb környezetben (például AppLocker) gondot okozhat.

**Tudnivalók:**
- 2024 óta a Microsoft nem kezeli külön az EV tanúsítványt a SmartScreen-nél. Az OV és az EV egyformán „reputációt épít”, ez hetekig-hónapokig tarthat.
- Az EV tanúsítványt ezért nem érdemes külön megvenni (kb. dupla ár, arányos haszon nélkül).

**Ajánlott irányok:**
1. **OV tanúsítvány** (Sectigo, DigiCert): kb. $226–$386 évente, 1–3 munkanap az igénylés. 2023 óta a privát kulcsot hardveres tokenen (FIPS 140-2) kell tárolni.
2. **Microsoft Azure Trusted Signing:** felhő-alapú, havidíjas, nincs fizikai token. Ha a vevő EU-ban bejegyzett cég, ez a legegyszerűbb út.
