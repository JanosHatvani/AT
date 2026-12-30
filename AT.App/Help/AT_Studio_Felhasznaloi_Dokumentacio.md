# AT Studio — Felhasználói dokumentáció

Az AT Studio egy asztali alkalmazás **webes, Windows asztali és mobil (Android) tesztek** összeállítására, futtatására és ütemezésére, programozás nélkül. A teszteket lépésekből építed fel, a program lefuttatja őket, és riportot készít az eredményről.

## 1. Alapfogalmak

- **Teszt:** egymás után végrehajtott **lépések** sora, névvel, leírással és kategóriával. Fájlként (XML) mentődik.
- **Lépés:** egyetlen művelet, például „Kattintás egy gombra", „Szöveg beírása egy mezőbe", „Ellenőrzés: egy szöveg megjelenik".
- **Lokátor:** annak a leírása, hogy a lépés melyik elemen dolgozzon (azonosító, XPath, CSS stb.).
- **Modul:** a három tesztelési terület — **Web**, **Windows desktop**, **Mobil (Android)**. Mindegyiknek saját szerkesztője van, de a működésük közös.
- **Makró:** újrahasznosítható lépéssorozat (például „Bejelentkezés"), amelyet bármelyik tesztbe be lehet hívni.
- **Tesztcsomag:** több mentett teszt, amely egymás után fut le egy kattintásra vagy ütemezve.
- **Ütemezett feladat:** egy teszt vagy csomag, amely megadott időpontokban magától lefut.
- **Változó:** névvel ellátott, futáskor generált érték (számláló, dátum, véletlen szám stb.), amelyre `{{név}}` alakban hivatkozhatsz a lépésekben.
- **Alapkép:** egy képernyő-referenciakép, amellyel a „Képernyőkép egyezik" ellenőrzés összeveti az aktuális állapotot.

## 2. Első lépések

1. Az oldalsávban válaszd a **Web tesztelés** modult.
2. A **Teszt megnevezése** mezőbe írj egy nevet (például „Példa keresés").
3. Az **Új lépés** űrlapon válaszd ki a műveletet: **Navigálás (URL megnyitása)**. Az **Érték** mezőbe írd be az oldal címét (például `https://example.com`), majd nyomd meg a **Hozzáadás** gombot.
4. Vegyél fel még lépéseket (kattintás, szöveg beírása, ellenőrzés). Elem kiválasztásához használd az **Elem-kereső megnyitása** gombot, vagy a **Felvétel indítása** gombot, amellyel a böngészőben végzett kattintásaid lépésekké alakulnak.
5. Nyomd meg a **Futtatás** gombot (vagy az `F5` billentyűt). Az eredményt a lépések mellett látod: sikeres, hibás vagy kihagyott.
6. Mentsd el a tesztet (**Mentés fájlba**, vagy `Ctrl+S`), hogy később újra használhasd.

> Tipp: az első futás előtt a Beállítások oldalon állítsd be a mentési mappákat és a képernyőkép-módot (lásd a Beállítások fejezetet).

## 3. Az alkalmazás felépítése

### 3.1. Oldalsáv

Az oldalsáv elemei fentről lefelé:

| Elem | Mire való |
|---|---|
| Áttekintés | Összesítő: mai ütemezések, utolsó futások, instabil tesztek, közelgő ütemezések |
| Web tesztelés | Webes tesztek szerkesztése és futtatása |
| Windows desktop | Windows asztali alkalmazások tesztelése |
| Mobil (Android) | Android eszközök és emulátorok tesztelése |
| Mentett tesztek | A mentési mappában lévő tesztek böngészése és megnyitása |
| Tesztcsomagok | Több teszt együtt futtatása |
| Makrók | Közös lépéssorozatok kezelése |
| Elemtár | Elnevezett elemek (lokátorok), amelyekre a tesztek név szerint hivatkoznak |
| Elemcsoportok | Az Elemtár csoportjainak (felületeinek) szintes fája |
| Korrekció | Tömeges korrekció: egy lokátor, érték, név vagy megjegyzés korrigálása egyszerre több tesztben és makróban |
| Keresés | Keresés a tesztekben és a makrókban (lépésnevek, lokátorok, értékek, megjegyzések, változónevek) |
| Előzmények | Lefutott tesztek eredményei, riportok, újrafuttatás |
| Ütemezett feladatok | Időzített futtatások kezelése |
| Beállítások | Mappák, e-mail, téma, alapértékek |
| Menü összecsukása | Az oldalsáv szűkítése ikonokra |
| Bezárás | Kilépés az alkalmazásból |

### 3.2. Téma

A **Beállítások → Megjelenés** résznél a **Sötét téma** kapcsolóval vált a világos és a sötét kinézet között. A váltás azonnal érvénybe lép, nem kell a Mentés gomb.

### 3.3. Tálca-folyamatjelző

Futás közben az alkalmazás tálcaikonján a haladás látszik (zöld sáv), hibánál az ikon piros jelzést kap.

### 3.4. Automatikus mentés és helyreállítás

Az alkalmazás 10 másodpercenként piszkozatot ment a szerkesztés alatt álló tesztekről (modulonként egyet), ha a teszt változott az utolsó mentés óta. Ha az alkalmazás összeomlik, vagy mentés nélkül zárod be, a következő indításkor megkérdezi, **visszatöltsd-e a mentetlen munkát**. A **Visszatöltés** gomb helyreállítja a tesztet (lépések, név, leírás, kategória, változók), az **Elvetés** törli a piszkozatot. Mentéskor, betöltéskor és „Új teszt" műveletnél a piszkozat automatikusan törlődik. A piszkozatok helye: `%LocalAppData%\AT Studio\Drafts`.

## 4. Áttekintés (kezdőlap)

Az Áttekintés összesíti az elmúlt 30 nap futásait és a közelgő ütemezéseket. Minden megnyitáskor és minden befejezett futás után frissül.

- **Mai ütemezések:** idővonal a mai nap ütemezett időpontjairól. Állapotok: **Lefutott**, **Hibás**, **Fut**, **Esedékes**, **Vár**, **Következő** (a legközelebbi még hátralévő), **Nem futott le** (nincs hozzá futás az előzményekben, például mert az alkalmazás nem futott). Az összesítő sor mutatja a darabszámokat. Az óránkénti feladatoknál csak a közeli időpontok látszanak.
- **Összesítő csempék:** a futások száma, a sikeres és hibás futások aránya, a sikerességi százalék.
- **Instabil tesztek:** azok a tesztek, amelyek az utolsó 20 futásban többször váltottak sikeres és hibás között, vagy újrapróbálással mentek át. A kártya megmutatja a gyanús lépéseket is. A pontszám (0–100) az instabilitás mértéke.
- **Utolsó futások:** a legutóbbi futások listája, kattintásra az Előzményekhez visz.
- **Következő ütemezések:** a legközelebbi időzített futások, relatív idővel („12 perc múlva"). Az **Összes →** gomb az Ütemezett feladatok oldalra visz.

## 5. A teszt-szerkesztő (közös a három modulban)

A Web, Desktop és Mobil oldal ugyanúgy épül fel.

### Az oldal elrendezése

Az oldal három részre oszlik:

- **Bal oldalt** a főmenü (az ikonnal összecsukható).
- **Középen** a **lépések listája**, amely önmagában görgethető, alatta a Futtatás, Felvétel és Böngésző bezárása gombokkal.
- **Jobb oldalt** a teszt neve és kategóriája, alatta az **Új lépés** űrlap. Ez a rész rögzített, nem mozdul a lista görgetésekor.

A teszt **leírása** közvetlenül a teszt neve alatt szerkeszthető. A **változókat** a **Változók** gombbal nyíló ablakban kezelheted (a gomb a változók számát is mutatja). A lépés **Szerkesztés** gombjára kattintva a kurzor a Művelet mezőre kerül, a kártya címe pedig **Lépés szerkesztése** lesz. A **Mentés** vagy **Mégse** után a lista visszagörget a szerkesztett lépéshez. Ha az ablak nagyon alacsony, a jobb oldali rész görgethetővé válik, hogy az űrlap minden mezője elérhető maradjon.

A jobb oldali rész mezői:

### 5.1. Teszt adatai

- **Teszt megnevezése:** a teszt neve; ez jelenik meg a mentett tesztek, előzmények és riportok között.
- **Kategória:** csoportosításhoz (a kategóriákat a Beállításokban hozhatod létre). Az Ütemezett feladatok és az Előzmények szűrhetők kategória szerint.
- **Teszt leírása:** legfeljebb 500 karakter, szabad szöveg (a teszt neve alatt).
- **Változók:** a „Változók” gombbal nyíló ablakban, ahol a teszt változóit adod meg (lásd a Változók fejezetet). A fejléc mutatja a változók számát.

### 5.2. Új lépés űrlap

Az űrlap tetején mindig látszik a **Böngésző / Eszköz** (modultól függően), a **Művelet** és a **Timeout (mp)**. Alatta **három fül** van:

**Lépés fül**
- **Lokátor típusa** és **Lokátor:** melyik elemen dolgozzon a lépés. Az **Elem-kereső megnyitása** gomb (Weben és Desktopon) egy segédablakot nyit, amelyben az egeret az elem fölé víve az alkalmazás felajánlja az elemhez használható azonosítókat; a választott azonosító a lokátor mezőbe kerül. Mobilon ugyanezt az **Élő kijelző** ablak végzi.
- **Cél lokátor** (csak Drag and Drop művelethez): az az elem, ahová húzol.
- **Érték:** a lépés paramétere (URL, beírandó szöveg, várt szöveg stb.). A mező alatt rövid súgó jelenik meg az adott művelethez. Az értékben használhatsz `{{változó}}` hivatkozást.
- A **Hozzáadás** gomb (szerkesztéskor **Mentés**) az űrlap alján, a fülektől függetlenül elérhető.

**Várakozás és hibakezelés fül**
- **Elem sorszáma:** ha több egyforma lokátor van, hányadikkal dolgozzon a lépés (1-től számolva, üresen az első).
- **Várakozás az elemre:** a kattintás, beírás, kijelölés előtt megvárja, hogy az elem megjelenjen / látható legyen / kattintható legyen / stabil legyen (nem mozog). Az **Kattintható (ajánlott)** beállítás a legtöbb esetben stabilabb tesztet ad. Átmeneti hibánál (például egy felugró réteg takarja az elemet) a timeouton belül újrapróbálja.
- **Újrapróbálkozás:** hányszor próbálja újra a lépést, ha hibás (0 = nincs újrapróbálás).
- **Várakozás utána (mp):** a lépés sikeres lefutása után ennyi másodpercet vár, mielőtt a következő lépésre lép (0 = nincs várakozás). Akkor használd, ha nincs olyan elem, amelynek állapotára várhatnál. Ha van (például egy „Betöltés…” felirat, ami eltűnik), jobb a **Várakozás eltűnésre** lépés, mert az azonnal továbbmegy, amint kész. A lépés sorában **Szünet +N mp** jelvény mutatja. A várakozás nem számít bele a lépés futási idejébe.
- **Tartalék lokátor típusa / Tartalék lokátor:** ha az elsődleges lokátor nem található, ezzel próbálkozik (öngyógyító lépés). Ha a tartalék lokátorral sikerült, figyelmeztetés jelenik meg, hogy érdemes frissíteni az elsődlegest. Az Elem-keresőből egy jelölt kiválasztásakor a tartalék lokátor **automatikusan kitöltődik** a következő legjobb, egyedi találatú, eltérő típusú jelölttel (utólag átírható). Ütemezett és parancssori futásnál a lépés üzenetében is szerepel: „Tartalék lokátorral sikerült".
- **Hiba esetén is folytatódjon a futtatás:** a lépés hibája nem állítja le a tesztet.
- **Várt hiba:** a lépésnek hibára kell futnia. Ha hibára fut, a lépés **sikeresnek (zöldnek)** számít, a sorában „Várt hiba: …" üzenet látszik, és a futás folytatódik. Ha **váratlanul sikerül**, a lépés **hibás (piros)**, és a szokásos hibakezelés érvényes (leállás, vagy a „folytatódjon" / ugrás beállítás szerint). Ilyen lépésnél nincs újrapróbálkozás. Negatív tesztekhez használd (pl. hibás jelszóval a bejelentkezésnek el kell utasítást adnia). A lépés neve mellett „Várt hiba" jelvény látszik. XML-ben: `expectFailure="true"`.
- **Mindig lefut (hiba után is):** „mindig lefut” lépés. Ha a teszt egy korábbi lépésen hibával leáll, a hátralévő „Mindig lefut" jelölésű lépések **akkor is lefutnak** (például kijelentkezés, teszt-adat törlése). Sikeres futásnál a lépés a helyén, a többivel együtt fut. A hiba utáni szakaszban csak ezek a lépések futnak, egymás után; az ugrások és a blokk-lépések ilyenkor nem érvényesek. A **Leállítás** gombbal leállított futás után nem futnak. A lépés sorában „Mindig lefut" jelvény látszik. Mintateszt: `mindig_lefut_proba_web.xml`. XML-ben: `alwaysRun="true"`.
- **Max. időtartam (mp):** teljesítménymérés. Ha a lépés (a várakozásokkal együtt) ennél tovább tart, **hibás** lesz: „Túl lassú lépés: 4,20 mp, a megengedett legfeljebb 3 mp". Üresen nincs korlát. Navigálásnál ez gyakorlatilag az oldalbetöltési idő korlátja. XML-ben: `maxDuration="3"`.
- **Kihagyás (ne hajtsa végre):** a lépés a listában marad, de futáskor átugorja.

**Folyamat és megjegyzés fül**
- **Megjegyzés a lépéshez:** rövid leírás, nem kötelező.
- **Címke:** a lépés azonosítója, automatikusan generálódik (felülírható). Más lépések erre ugorhatnak.
- **Siker esetén ugrás / Hiba esetén ugrás:** melyik címkéjű lépésre ugorjon a futás a lépés után. Üresen a következő lépés jön (hiba esetén a „folytatódjon" beállítás szerint).

### Feltételes lépések és ciklusok (blokkok)

A Web, Desktop és Mobil modulban egyaránt használhatók a **blokk-lépések**. Ezek a lépések közé állított „nyitó" lépések, amelyek a hozzájuk tartozó **Blokk vége** lépésig terjedő szakaszt vezérlik. A blokk lépései a listában **beljebb húzva** látszanak, a blokkok egymásba is ágyazhatók.

| Lépés | Mit csinál |
|---|---|
| **Ha látszik** (IfVisible) | A blokk csak akkor fut le, ha az elem látszik (a lépés Timeout-ján belül megjelenik). Pl. süti-banner elfogadása. |
| **Ha nem látszik** (IfNotVisible) | A blokk csak akkor fut le, ha az elem nem látszik. Pl. „ha még nincs bejelentkezve". |
| **Ismételd** (RepeatTimes) | A blokk N-szer fut le; az **Érték** mezőben a szám (változó is lehet: `{{db}}`). |
| **Amíg látszik** (WhileVisible) | A blokk addig ismétlődik, amíg az elem látszik; legfeljebb 200 kört fut (végtelen ciklus ellen). |
| **Blokk vége** (EndBlock) | A blokkot zárja le; ciklusnál innen ugrik vissza az elejére. |

Példa (süti-banner): `Ha látszik → #elfogad` (Timeout: 2) → `Kattintás → #elfogad` → `Blokk vége`.

Tudnivalók:
- A feltétel vizsgálata a lépés **Timeout** értékéig vár az elemre. Ha az elem hiányozhat (pl. banner), állíts be rövid Timeout-ot (1–2 mp), különben az elem hiányakor végig megvárja az időkorlátot.
- Az **elsődleges és a tartalék lokátor** is számít, ugyanúgy, mint a többi lépésnél.
- A lépés **Kihagyás** jelölése a teljes blokkot kihagyja.
- A blokkoknak párban kell lenniük. Ha egy nyitó lépéshez nincs Blokk vége (vagy fordítva), a futás ennél a lépésnél hibával megáll.
- A blokk-lépések eredménye a listában is látszik (pl. „Az elem látszik — a blokk lefut", „Ismétlés 2/5").
- Makrón belül a blokk-lépések nem használhatók, csak a tesztek lépéslistájában.

**Futásidő-becslés:** ha a tesztnek már van korábbi futása az Előzményekben, a „Lépések" cím mellett látszik a **becsült futásidő** (az utolsó 5 futás középső értéke). Futás közben a kis futásablakban a **hátralévő idő** is látszik („kb. 8 mp van hátra"); ha a teszt a becsültnél tovább tart, „a szokásosnál tovább tart" üzenet jelenik meg. Tesztcsomagnál a becslés a benne lévő tesztek becsült idejének összege, és csak akkor jelenik meg, ha minden tesztnek van korábbi futása.

**Oldalbetöltés lassulásának jelzése (Web):** a navigálás lépések idejét a program az Előzményekkel veti össze. Ha egy oldal betöltése legalább 1,5-szer lassabb a korábbi sikeres futások átlagánál (és legalább fél másodperccel), a lépés üzenetében és egy figyelmeztetésben megjelenik: „Lassabb a szokásosnál: 3,2 mp (átlag 1,4 mp)". A jelzéshez legalább 3 korábbi sikeres futás kell. A lépés ettől nem lesz hibás; ha határt szeretnél, használd a **Max. időtartam** mezőt.

### 5.3. Lépések listája

Minden lépés egy sor: sorszám, a lépés neve (művelet és lokátor), a futási idő, az állapot és a műveletek.

**Sor-műveletek:** Innentől (futtatás ettől a lépéstől), Eddig (futtatás az elejétől eddig a lépésig), Feljebb / Lejjebb (mozgatás), Duplikálás, Szerkesztés, Törlés. A sorok **húzással is átrendezhetők** (a bal oldali fogantyúnál fogva).

**Futtatás a hibás lépéstől:** ha egy futás hibára futott, a lépéslista alatt megjelenik ez a gomb. Az első hibás lépéstől fut tovább, a korábbi sikeres lépéseket kihagyja. Hibás lépés javítása (Szerkesztés, Mentés) után ezzel folytathatod a tesztet, nem kell elölről kezdeni.

**Töréspont:** a sor elején lévő **●** jelre kattintva töréspontot teszel a lépésre (piros = aktív). A futás a lépés végrehajtása előtt megáll (lásd a Futás közben fejezetet).

**Állapotok:** *Nincs futtatva*, *Fut*, *Sikeres*, *Hibás*, *Kihagyva*. Hibánál a hibaüzenet és az esetleges képernyőkép elérési útja a sorban látszik; ha a lépés újrapróbálással ment át, ez is jelezve van („2. próbálkozásra").

**Keresés, szűrés:** a lista felett lévő keresőmező a lépés nevében, lokátorában, értékében, címkéjében, megjegyzésében és a hibaüzenetben keres. A **Csak a hibás lépések** jelölőnégyzet csak a hibásakat mutatja (a futás végén frissül). A szűrés csak elrejti a sorokat, a teszt nem változik. A **Szűrő törlése** gomb megszünteti.

**Többes kijelölés:** minden sor elején jelölőnégyzet van. A **Látható lépések kijelölése** a szűrt listát jelöli ki. Kijelölés után megjelenő sáv:
- **Kihagyás / visszakapcsolás:** a kijelölteket kihagyottá teszi (ha mind ki van hagyva, visszakapcsolja).
- **↑ Feljebb / ↓ Lejjebb:** a kijelölt lépések blokkja együtt mozog.
- **Törlés:** megerősítés után törli a kijelölteket.
- **Kijelölés megszüntetése.**

**Elemkiemelés (Web és Desktop):** a lépéslistában egy lépésre kattintva a böngészőben (Web), illetve az alkalmazás ablakában (Desktop) **felvillan** a lépéshez tartozó elem (az elsődleges, annak hiányában a tartalék lokátor alapján). Ez csak akkor működik, ha a böngésző / alkalmazás nyitva van, és közben nem fut teszt vagy felvétel. A lista fölötti **Elemkiemelés** jelölőnégyzettel kikapcsolható.

**Beszúrás a kijelölt lépés után:** a gombsor **Beszúrás a kijelölt után** jelölőnégyzete mellett az új lépés (kézzel felvett vagy rögzített) a kijelölt lépés mögé kerül, nem a lista végére; az új lépés kijelölődik, így a következő is utána jön. Ha nincs kijelölt lépés, a lista végére kerül. Kikapcsolva mindig a végére kerül.

### 13.2. Tömeges korrekció

A **Korrekció** oldalon egy lokátort, értéket, nevet vagy megjegyzést korrigálhatsz egyszerre több tesztben és makróban (a Keresés oldal csak keres). Három részből áll:

1. **Korrigálandó érték:** írd be az értéket (pl. a régi lokátort), válaszd ki, mit nézzen át (lokátorok, értékek, lépésnevek/megjegyzések/leírás; tesztek és/vagy makrók), majd kattints a **Listázás** gombra. **Csak teljes egyezés:** csak akkor talál, ha a mező teljes tartalma a megadott érték (hosszú értékeknél, pl. URL, így nem korrigál bele az érték közepébe). **Kis- és nagybetű számít:** opcionális.
2. **Új érték és korrekció:** add meg az új értéket (üresen hagyva a talált érték törlődik), a **Kijelöltek korrigálása** gombbal pedig hajtsd végre megerősítés után. A találatok listájában a „Lesz” érték azonnal frissül.
3. **Találatok:** a lista megmutatja, hol szerepel az érték: teszt, lépés, mező, valamint a „Most” és a „Lesz” érték. Minden találat külön kijelölhető; a **Mind** és az **Egyik sem** gomb mindet átkapcsolja. Alapból egyik sincs kijelölve.

A lépések címkéje és a változók neve nem változik. Minden korrigált teszt új verziót kap (lásd 13.1), így a korrekció a **Verziók** ablakból visszavonható.

## 14. Tesztcsomagok

| Gomb | Hatás |
|---|---|
| Futtatás | A teljes teszt futtatása |
| Felvétel indítása / Felvétel leállítása | Webes felvétel (lásd a Web modul fejezetet) |
| Böngésző bezárása | A tesztelő böngésző bezárása (Web) |
| Riport mentése (HTML/PDF) | A legutóbbi futás riportja (lásd az Előzmények és riport fejezetet) |
| Új teszt | A szerkesztő kiürítése (megerősítést kér, ha vannak lépések) |
| Betöltés fájlból / Mentés fájlba | Teszt betöltése és mentése XML-ként |
| Ütemezés létrehozása | A jelenlegi tesztből ütemezett feladat |

### 5.5. Gyorsbillentyűk

| Billentyű | Hatás |
|---|---|
| `F5` | Futtatás |
| `Shift+F5` | Futtatás leállítása |
| `Ctrl+Alt+F5` | Futó teszt leállítása **bárhonnan**, akkor is, ha a tesztelt alkalmazás van előtérben (a kis futásablak Leállítás gombjával egyenértékű; az aktuális lépés után áll meg) |
| `Ctrl+S` | Mentés fájlba |
| `Ctrl+O` | Betöltés fájlból |
| `Ctrl+N` | A Művelet mezőre ugrik (új lépés felvételéhez) |
| `Ctrl+R` | Felvétel be/ki |
| `Delete` | A kijelölt lépés törlése (ha nem szövegmezőben állsz) |
| `Ctrl+D` | A kijelölt lépés duplikálása |
| `Ctrl+↑` / `Ctrl+↓` | A kijelölt lépés mozgatása |
| `Esc` | A szerkesztés megszakítása |

## 6. Web modul

### 6.1. Böngésző

A **Böngésző** mezőben választhatsz: **Chrome**, **Firefox** vagy **Edge**. Az alapértelmezett böngészőt a Beállítások → Web rész adja.

### 6.2. Műveletek

| Művelet | Leírás | Érték |
|---|---|---|
| Navigálás (URL megnyitása) | Megnyit egy webcímet | az URL |
| Kattintás | Egy elemre kattint | – |
| Dupla kattintás | Dupla kattintás | – |
| Jobb-klikk | Jobb gombos kattintás | – |
| Szöveg beírás | Szöveget ír egy mezőbe | a beírandó szöveg |
| Mező ürítése | Kitörli a mező tartalmát | – |
| Rámutatás | Az egeret az elem fölé viszi | – |
| Kiválasztás szöveg alapján | Legördülő listából a megjelenő szöveg szerint | a lista elem szövege |
| Kiválasztás érték alapján | Legördülő listából a `value` szerint | az érték |
| Drag and Drop | Elemet húz egy másikra | Lokátor + Cél lokátor |
| Várakozás | Fix idejű várakozás | – (a Timeout szerint) |
| Várakozás láthatóra / kattinthatóra / megjelenésre / eltűnésre | Megvárja az elem adott állapotát | – |
| Várakozás szövegre / attribútumra / class-ra / value-ra / CSS-re / style-ra | Megvárja, hogy az elem megfelelő tulajdonsága az értéket tartalmazza | a várt érték |
| Ellenőrzés: szöveg = | Az elem szövege pontosan megegyezik | a várt szöveg |
| Ellenőrzés: szöveg tartalmazza | Az elem szövege tartalmazza a részletet | a részlet |
| Ellenőrzés: látható / nem látható | Az elem látható / nem látható | – |
| Ellenőrzés: szám | Az elem szövegéből kiolvasott szám megfelel a feltételnek | feltétel (lásd az Ellenőrző lépések fejezetet) |
| Ellenőrzés: URL | A böngésző aktuális címe megfelel | részlet / `=pontos` / `~regex` |
| Ellenőrzés: képernyőkép egyezik | Az aktuális oldal egyezik az alapképpel | alapkép neve |
| Makró futtatása | Behív egy makrót | a makró neve |

### 6.3. Felvétel (Recorder)

A **Felvétel indítása** gomb (vagy `Ctrl+R`) csatlakozik egy megnyitott böngészőhöz (ha nincs, elindít egyet), és a rajta végzett kattintásokat, gépeléseket automatikusan lépésként a listához adja. A **Felvétel leállítása** után a böngésző bezárul. A felvett lépések utólag szerkeszthetők, törölhetők.

**Felvétel szüneteltetése:** felvétel közben a **Szünet** gombbal megállíthatod a rögzítést (például hogy egy bejelentkezést ne rögzítsen), majd a **Folytatás** gombbal folytathatod. Szünet alatt a böngészőben végzett műveletek nem kerülnek a listába. Ugyanez a gomb a Desktop és a Mobil modulban is elérhető.

### 6.4. Elem-kereső

Az **Elem-kereső megnyitása** gomb egy ablakot nyit. Az **Indítás (3 mp)** gombra kattintva 3 másodperced van az egeret az elem fölé vinni; az ablak kiírja az elemhez használható azonosítókat, amelyek közül egy kattintással kiválaszthatod a megfelelőt. Ha nincs használható azonosító, ezt jelzi.

Az ablak az elemhez **minden használható lokátort** felsorol, és csak olyat, ami ténylegesen erre az elemre illeszkedik. Ha egy lokátor több elemre is talál, mellette látszik, hogy a kijelölt elem hányadik közülük (pl. „2. eleme, összesen 4"), és a lépés Elem sorszáma ezzel automatikusan kitöltődik.

- **Weben:** Id, Name, ClassName, XPath és CSS mellett tesztelésre szánt attribútumok (`data-testid`, `data-test`, `data-cy`, `data-qa` stb.), `aria-label`, `placeholder`, `title`, `alt`, tag + type + name, link szövege és href, szöveg alapú XPath, a beviteli mezőhöz tartozó címke (label) alapú XPath, valamint a legközelebbi azonosítós szülőtől számított rövid útvonal.
- **Desktopon:** Name, AutomationId, ClassName és XPath mellett több tulajdonságot kombináló XPath-ok (pl. AutomationId + Name), valamint a **szülő elemek AutomationId-ja** — összetett vezérlőknél (pl. maszkolt szövegmező) az egér alatt a belső elem van, a fejlesztő által megadott név (x:Name) viszont a külső vezérlőn.
- **Mobilon:** resource-id, content-desc, megjelenített szöveg, class, attribútum-alapú és abszolút XPath.

Ha több lokátor is lehetséges, általában ez a sorrend a legstabilabb: Id / tesztelési attribútum → Name / aria-label → rövid relatív XPath → szöveg alapú XPath → abszolút útvonal (ez a legérzékenyebb a felület változására).

**Több böngésző egy tesztre:** a Web modul **Teszt adatai** kártyájában a **Futtatás böngészői** jelölőnégyzetekkel (Chrome, Edge, Firefox) választhatod ki, melyekben fusson a teszt. Futtatáskor a teszt **egymás után** lefut minden kijelölt böngészőben, és mindegyikről külön bejegyzés készül az Előzményekben a böngésző nevével (pl. „Belépés teszt [Edge]"), így az eredmények külön nézhetők, és az Előzmények összehasonlítása is használható közöttük. A futás végén egy összesítő értesítés mutatja böngészőnként az eredményt. Ha egyik böngésző sincs kijelölve, a teszt a Beállításokban megadott alapértelmezett böngészővel fut. A kijelölés nem mentődik a tesztfájlba, és az ütemezett feladatok továbbra is egy böngészőt használnak.

### 6.5. Böngészőmunkamenet

Ha a tesztelő böngészőt futás közben bezárod, a következő **Navigálás** lépés automatikusan újraindítja. Más lépésnél érthető hibaüzenetet kapsz.

## 7. Windows desktop modul

A Desktop modul asztali (WPF, WinForms, Win32) alkalmazásokat vezérel az **UI Automation** felületen keresztül.

### 7.1. Műveletek

| Művelet | Leírás | Érték |
|---|---|---|
| Alkalmazás indítása (LaunchApp) | Elindít egy programot | az `.exe` elérési útja |
| Csatlakozás ablakhoz (AttachToWindow) | Egy már futó alkalmazás ablakához csatlakozik | az ablak címe |
| Kattintás / Dupla kattintás / Jobb-klikk / Rámutatás | Az elemen végzett egér-műveletek | – |
| Szöveg beírása (SetText) | Szöveget ír a mezőbe | a szöveg |
| Mező ürítése | Törli a mező tartalmát | – |
| Lista-elem kiválasztása | Legördülő lista elemét választja | az elem szövege |
| Drag and Drop | Elem húzása egy másikra | Lokátor + Cél lokátor |
| Attribútum kiolvasása | Egy tulajdonság értékét kiolvassa és üzenetben megmutatja | a tulajdonság neve |
| Várakozás / láthatóra / elérhetőre / kattinthatóra / megjelenésre / eltűnésre / kiválasztásra | Az elem állapotára vár | – |
| Várakozás szövegre / értékre / class-ra / attribútumra | Az elem tulajdonságára vár | a várt érték |
| Ellenőrzés lépések | Mint a Web modulban (szöveg, tartalmazza, látható, nem látható, szám, képernyőkép) | lásd az Ellenőrző lépések fejezetet |
| Makró futtatása | Behív egy makrót | a makró neve |
| Alkalmazás bezárása | Bezárja a tesztelt alkalmazást | – |

### 7.2. Elem-kereső

Az Elem-kereső ablak a Web modulhoz hasonlóan működik: az egeret az elem fölé víve megmutatja az elem AutomationId-ját, nevét és egyéb azonosítóit.

### 7.3. Fontos tudnivalók

- Egyszerre egy asztali teszt futhat, mert az egér és a billentyűzet közös.
- A teszt futása közben ne használd a gépet, mert a bemenet az alkalmazáshoz kerül.

## 8. Mobil modul (Android)

A Mobil modul **Appium (UiAutomator2)** segítségével vezérel Android eszközöket (fizikai telefon vagy emulátor). A technikai háttérről külön dokumentum szól: *AT Studio — Android eszköz-kapcsolódás és APK-telepítés*.

### 8.1. Előfeltételek

- Android SDK (a gyökérmappát a Beállítások → Android / Mobil modul részen adhatod meg, vagy az `ANDROID_SDK_ROOT` / `ANDROID_HOME` környezeti változó adja).
- Fizikai telefon esetén: **USB hibakeresés** bekapcsolva, a gép RSA-kulcsának elfogadása a telefonon.
- Emulátor esetén egy létező **AVD** (Android Virtual Device).

### 8.2. Műveletek

| Művelet | Leírás | Érték |
|---|---|---|
| Alkalmazás telepítése/indítása (LaunchApp) | APK telepítése és az alkalmazás indítása | az `.apk` útvonala |
| Kattintás | Az elemre koppint | – |
| Hosszan nyomás | Hosszú érintés | – |
| Szöveg beírása | Szöveget ír a mezőbe | a szöveg |
| Mező ürítése | Törli a mező tartalmát | – |
| Húzás (Swipe) | Képernyő-húzás | irány: Fel, Le, Balra, Jobbra |
| Koppintás a ponton | Koppintás a képernyő egy pontjára (elem nélkül) | `x;y` (0–1, pl. `0.50;0.82`) |
| Hosszan nyomás a ponton | Hosszú érintés egy ponton | `x;y` vagy `x;y;ezredmásodperc` (alapból 800) |
| Húzás (pontos) | Húzás két pont között | `x1;y1;x2;y2` vagy `x1;y1;x2;y2;ezredmásodperc` (alapból 300) |
| Nagyítás / Kicsinyítés | Kétujjas széthúzás / összehúzás egy pont körül | `x;y` vagy `x;y;százalék` (a képernyő szélességének hány %-áig húzódjon szét, alapból 40) |
| Görgetés az elemig | Addig görget, míg az elem láthatóvá válik | – |
| Attribútum kiolvasása | Egy elem tulajdonságát olvassa ki | a tulajdonság neve |
| Várakozás / láthatóra / megjelenésre / eltűnésre | Az elem állapotára vár | – |
| Várakozás szövegre / attribútumra | Az elem tulajdonságára vár | a várt érték |
| Ellenőrzés lépések | Szöveg, tartalmazza, látható, nem látható, szám, képernyőkép | lásd az Ellenőrző lépések fejezetet |
| Makró futtatása | Behív egy makrót | a makró neve |
| Alkalmazás bezárása | Bezárja az alkalmazást | – |

### 8.3. Élő kijelző (tükrözés és elem-kiválasztás)

A **Élő kijelző** ablak az eszköz képernyőjét mutatja. Itt:
- **Rövid kattintás** a képen = *Kattintás* lépés; **nyomva tartás** (kb. 0,5 mp+) = *Hosszan nyomás*; **egérhúzás** = *Húzás (pontos)* lépés a tényleges kezdő- és végponttal és időtartammal. Felvételkor ezek lépésként a listába kerülnek.
- **Shift + kattintás** = koppintás a képernyő adott pontjára, az elem azonosítása nélkül (*Koppintás a ponton*, Shift + nyomva tartás: *Hosszan nyomás a ponton*). Ha a kattintott ponton nincs azonosítható elem (játék, WebView, egyedi rajzolt felület), a program automatikusan ezt a koordinátás lépést rögzíti.
- **Ctrl + egérgörgő** = kétujjas **nagyítás** (felfelé) vagy **kicsinyítés** (lefelé) az egér pozíciója körül. Egy mozdulat egy lépés.
- **Továbbítás az eszközre is:** felvételkor ez a jelölőnégyzet dönti el, hogy a tükrön végzett gesztus a telefonon is megtörténjen-e. Kikapcsolva (alapállapot) csak lépésként rögzül. Appium-munkamenettel minden gesztus továbbítható, munkamenet nélkül (tisztán ADB) a koppintás, a hosszan nyomás és a húzás; a kétujjas gesztushoz munkamenet kell.
- A koordináták a képernyő méretéhez viszonyított arányok (0–1), így más felbontású eszközön is ugyanoda esnek.
- Az **Elem-kereső** mód (Használat gomb) a kattintott elem azonosítóit olvassa le anélkül, hogy az eszköznek továbbküldené a kattintást.
- Szövegbeviteli mezőnél kattints a mezőre, írd be a szöveget az ablakba, és használd a **Szöveg rögzítése** gombot, vagy a **Mező kiürítése** gombot, ha üresre állítanád.

### 8.4. Telefon feloldása

Ütemezett (felügyelet nélküli) futásnál a program felébreszti és feloldja a telefont. Zár nélküli vagy „húzós" zárnál nem kell PIN. PIN-es zárnál a **Beállítások → Telefon feloldó PIN / jelszó** mezőben add meg (csak betű és szám; minta és ujjlenyomat nem támogatott). A PIN a gépen, a beállításfájlban tárolódik.

## 9. Lokátorok

A lokátor a lépés célelemét azonosítja. A **Lokátor típusa** legördülőből választhatod a modul által támogatott típust (például azonosító, név, XPath, CSS-szelektor). Néhány ökölszabály:

- Az **azonosító** (`id`) a legstabilabb, ha egyedi és nem generált.
- Az **XPath** és a **CSS** rugalmas, de a lap szerkezetének változására érzékeny.
- Ha több egyforma elem van, az **Elem sorszáma** mezővel (1-től) választhatod ki, hányadikkal dolgozzon a lépés.
- Állíts be **tartalék lokátort** a kritikus lépésekhez: így egy változó azonosító nem töri el a tesztet.
- A **Várakozás az elemre** beállítás (Kattintható / Látható / Megjelenik / Stabil) csökkenti az időzítési hibákat.

## 10. Ellenőrző lépések (Assert)

Az ellenőrző lépések a timeouton belül újrapróbálnak, és ha a feltétel nem teljesül, a lépés hibás.

| Ellenőrzés | Érték | Példa |
|---|---|---|
| Szöveg = | a pontos szöveg (a szóközök egységesítve) | `Sikeres belépés` |
| Szöveg tartalmazza | a részlet | `belépés` |
| Látható / Nem látható | nem kell érték | – |
| Szám | feltétel: `>=10`, `<5`, `=42`, `!=0`, `10..20` | `>=100` |
| URL (Web) | `részlet` = tartalmazza; `=https://x.hu/a` = pontos; `~regex` = reguláris kifejezés | `~^https://x\.hu/.*` |
| Képernyőkép egyezik | `alapkep-nev` vagy `alapkep-nev;2` (2% eltérés megengedett) | `fooldal;2` |

A **Szám** ellenőrzés az elem szövegéből olvassa a számot, a magyar és angol formátumot is értve (például `1 234,50 Ft`). Ha az elem nem található, a hibaüzenet: „Az elem nem található".

### 10.1. Képernyőkép-ellenőrzés és az Alapkép-kezelő

Az első futásnál, ahol a „Képernyőkép egyezik" lépés lefut, az alapkép automatikusan létrejön. A későbbi futások ezzel hasonlítják össze az aktuális képet. Ha eltérés van, a mellékelt mappában két új kép jön létre: **`<név>.aktuális.png`** és **`<név>.eltérés.png`** (a különbség pirossal).

A **Beállítások → Ellenőrző alapképek → Alapkép-kezelő megnyitása** gomb megnyitja a kezelőt:
- az **Alapkép**, az **Aktuális (legutóbbi futás)** és az **Eltérés (piros)** kép megtekintése;
- **Elfogadás (aktuális legyen az alapkép):** ha a változás szándékos;
- **Csere fájlból…:** saját képet állíthatsz be alapképnek;
- **Törlés**, **Mappa megnyitása**, **Frissítés**.

Az alapképek mappája: a beállított képernyőkép-mappa `Baselines` almappája (ha nincs megadva, az Asztalon).

### 11.0. Billentyűk a „Szöveg beírása" lépésben

Az Érték mezőben speciális billentyűk is használhatók kapcsos zárójelben. Ezek valódi billentyűleütésként hajtódnak végre (Web, Desktop és Mobil lépésnél egyaránt):

| Jelölés | Billentyű |
|---|---|
| `{ENTER}` | Enter |
| `{TAB}` | Tab |
| `{ESC}` | Escape |
| `{BACKSPACE}`, `{DELETE}` | Backspace, Delete |
| `{UP}`, `{DOWN}`, `{LEFT}`, `{RIGHT}` | nyilak |
| `{HOME}`, `{END}`, `{PAGEUP}`, `{PAGEDOWN}` | Home, End, Page Up, Page Down |

Példák: csak `{ENTER}` – a mezőben Entert nyom; `admin{TAB}` – beírja, hogy „admin", majd Tab; `keresőszó{ENTER}` – beír és keres. A jelölés kis- és nagybetűre nem érzékeny. Az ismeretlen `{valami}` szövegként íródik be. Desktopon a lépés első szövegrésze felülírja a mező tartalmát, a további részek hozzáfűződnek.

## 11. Változók és sablonok

A változók a teszt fejlécében, a **Változók** panelen adhatók meg. A lépések Érték mezőjében `{{név}}` alakban hivatkozhatsz rájuk; futáskor a program behelyettesíti az aktuális értéket. Egy futáson belül egy változó minden előfordulása ugyanazt az értéket kapja.

### 11.1. Változótípusok

| Típus | Működés | Beállítások |
|---|---|---|
| Számláló | Minden futásnál eggyel nagyobb | előtag, utótag, következő érték, kitöltés (bevezető nullák) |
| Dátum/idő | Az aktuális idő | .NET formátum, például `yyyyMMdd-HHmmss` |
| Véletlen | Véletlen betűk és számok | hossz |
| Véletlen szám | Véletlen számjegyek | hossz |
| Egyedi azonosító (UUID) | Új GUID minden futásnál | – |
| Fix érték | Mindig ugyanaz | az érték |
| Futás közben kiolvasott | Egy „Érték mentése változóba” lépés tölti ki futás közben (pl. a rögzítéskor keletkező megrendelés-azonosító) | leírás; az érték nem mentődik (lásd 11.4) |

A számláló új állása a futás végén visszaíródik a teszt fájljába.

#### Számláló minta (pl. adószám)

A számláló **Minta** mezőjében a `#` jel egy számjegyet jelent, minden más karakter változatlanul bekerül az értékbe. A számláló értéke jobbról tölti ki a `#` helyeket, bevezető nullákkal.

| Minta | Következő szám | Eredmény |
|---|---|---|
| `########-4-02` | 7 | `00000007-4-02` |
| `########-4-02` | 11111111 | `11111111-4-02` |
| `HU##-####` | 123 | `HU00-0123` |

Ha a szám hosszabb a mintánál, a felesleges számjegyek az első `#` elé kerülnek. Üres Minta esetén a **Számjegyek** mező szabálya érvényes. Az Előtag és az Utótag a mintán kívül továbbra is hozzáadódik.

### 11.2. Beépített helyőrzők

Változó definiálása nélkül is használhatók: `{{datum}}`, `{{ido}}`, `{{datumido}}`, `{{uuid}}`, `{{veletlen}}`, `{{szam}}`. Egy paraméter (hossz vagy formátum) is megadható, például `{{veletlen:10}}`.

Példa: egy regisztrációs teszt e-mail cím mezőjébe `teszt{{szam:6}}@example.com` kerülhet, így minden futás új címet használ.

### 11.3. Titkos változók (jelszavak, PIN-kódok)

A **Fix érték** típusú változónál bejelölhető a **Titkos (jelszó, PIN)** jelölőnégyzet. Titkos változónál:

- az érték a beviteli mezőben pontokkal elrejtve látszik;
- a teszt fájljában **titkosítva** tárolódik (Windows DPAPI, az aktuális Windows-felhasználóhoz kötve), nem nyílt szövegként;
- a hibaüzenetekben, a naplóban, az előzményekben és a riportokban az értéke helyett `***` jelenik meg.

A titkosított érték csak ugyanazzal a Windows-felhasználóval, ugyanazon a gépen olvasható vissza. Ha a tesztet másik gépen vagy másik felhasználóval nyitod meg, a program jelzi, hogy a titkos értéket újra meg kell adni. Az ütemezett és a parancssoros futtatást is ugyanazzal a Windows-felhasználóval kell indítani. A Beállításokban megadott SMTP jelszó és telefon-feloldó PIN is ugyanígy titkosítva kerül a beállításfájlba.

### 11.4. Érték mentése változóba futás közben

Ha egy lépés olyan értéket hoz létre, amit előre nem tudsz (például egy megrendelés rögzítése után keletkező azonosító), azt egy későbbi lépésben kiolvashatod egy mezőből, és a teszt további részében `{{név}}` alakban felhasználhatod.

**Hogyan állítsd be:**
1. Vegyél fel egy lépést az **Érték mentése változóba** művelettel, és a **Lokátor** mezőben add meg azt az elemet, amelyben az érték megjelenik (bármely lokátortípus).
2. **Változó neve:** írd be a nevet, vagy válassz a lista alatti listából a már felvett *Futás közben kiolvasott* típusú változók közül. Ha a név még nincs felvéve, automatikusan felkerül a Változók panelre.
3. **Mit olvas ki:** az elem megjelenő tartalmát (Label, TextBlock, TextBox, szöveges elem), ezért nem kell attribútumot megadni.

A mező alatti magyarázat élőben mutatja, mi kerül a változóba.

**Használat:** a későbbi lépések Érték mezője alatt a **Változó beszúrása** lista a felvett változókat kínálja; a választott név `{{név}}` alakban az érték végére kerül (több változó és szöveg keverhető, pl. `CS-{{megrendelesszam}}`). Kézzel is beírhatod: `{{megrendelesszam}}`, a kapcsos zárójelekkel; zárójel nélkül a név szövegként kerül beírásra. A Lokátor mezőben is használható a `{{név}}`. Ha egy lépés a kiolvasás **előtt** használná a változót, a futás indításakor figyelmeztetést kapsz.

**Mit mentődik a tesztbe és mit nem:**
- A teszt fájljába a változó **neve és leírása** kerül (Futás közben kiolvasott típus), így betöltés után a változó ott van a listában és a lépések választólistájában.
- A kiolvasott **érték soha nem kerül fájlba.**
- Az érték a teszt megnyitott állapotában él: a teljes futás tiszta lappal indul (az előző érték törlődik), a részleges futás (**Innentől**) a már kiolvasott értékekkel dolgozik (az **Eddig** futás az elejéről indul, ezért tiszta lappal), így nem kell mindent elölről futtatni. Új teszt kezdésekor, másik teszt betöltésekor vagy a Változók panel **Kiolvasott értékek törlése** gombjával az értékek törlődnek. A programból kilépve az értékek nem maradnak meg; az ütemezett és a parancssoros futás mindig tiszta lappal indul.
- A Változók panelen a változó alatt látszik az eddig kiolvasott érték, a töréspontnál pedig a **Változók értékei** lista mutatja.

A lépés a timeouton belül újrapróbálja a kiolvasást, ha az elem még üres vagy nem található. Az eredménynél látszik a mentett érték, például `megrendelesszam = BT-00123`; titkos változó értéke itt is `***`. A kiolvasott érték a futási riportban és a naplóban úgy jelenik meg, ahogy a kiolvasott szöveg.

**Haladó írásmód** (a felületen nem jelenik meg; a makrókban és a régi tesztekben használható, a lépés Érték mezőjében tárolódik):

| Írásmód | Mit ment |
|---|---|
| `dokszam` | az elem teljes szövege |
| `link@href` | az elem `href` attribútuma |
| `ar#3` | az elem szövegének 3. sora vagy cellája (sortörés vagy tabulátor határolja) |
| `dokszam;BT-\d+` | a reguláris kifejezés első találata |

Kombinálható ebben a sorrendben: `valtozo@attributum#2;regex`. Web `<tr>` elemnél a cellákat szóköz választja el, ott közvetlenül a cellát add meg lokátorként (pl. `//tr[1]/td[3]`), vagy használj mintát.

## 12. Makrók

A makró egy mentett teszt lépései, amelyekre név alapján hivatkozol más tesztekből.

### 12.1. Makró létrehozása

1. Állítsd össze és mentsd el a közös lépéseket egy sima tesztként (például a Bejelentkezés lépéseit).
2. A **Makrók** oldalon, az **Új makró mentett tesztből** résznél válaszd ki a forrás tesztet, add meg a makró nevét, és kattints a **Makró mentése** gombra.
3. A makró a saját modulja (Web / Desktop / Mobil) makrói közé kerül.

A makrók mappáját a **Beállítások → Mappák → Makrók** adja; ha üres, a mentési mappa `Makrók` almappája.

### 12.2. Makró használata

A **Makró futtatása** művelet választásakor az Érték mező helyén legördülő lista jelenik meg, amely **csak az adott modulhoz tartozó** makrókat tartalmazza.

- **Alapértelmezett:** a makró lépései **módosítható másolatként** kerülnek a tesztbe, külön sorokként, új címkékkel. Szerkeszthetők, mozgathatók, törölhetők.
- **Hivatkozásként** (jelölőnégyzet): egyetlen „Makró futtatása" sor lesz, amely futáskor mindig a Makrók oldalon lévő aktuális változatot használja. Előny: a makró módosítása minden tesztben érvényesül.
- **Kibontás:** egy meglévő „Makró futtatása" sor végén lévő **Kibontás** gomb a hivatkozást a makró lépéseinek másolatával váltja fel.

A makró használja a hívó teszt változóit. A makrók egymásba ágyazhatók (legfeljebb 5 szint).

### 12.3. Makrók oldal

A lista **Modul** szűrővel szűkíthető. Soronként: **Név másolása**, **Törlés**, **Mappa megnyitása**, **Frissítés**.

### 12.4. Elemtár (elnevezett elemek)

Az **Elemtár** oldalon az elemeket (lokátorokat) névvel veszed fel. A lépésekben a Lokátor mezőbe `@Név` kerül, futáskor ez az Elemtárban megadott lokátorra és típusra cserélődik. Ha az oldal megváltozik, a lokátort egyetlen helyen javítod, és minden hivatkozó teszt követi.

- **Új elem:** név, modul (Web / Windows desktop / Mobil), lokátor típusa és értéke, nem kötelező tartalék lokátor és megjegyzés.
- **Csoportok:** az elem a felület helye szerint csoportba tehető, szintenként „>” jellel elválasztva, legfeljebb 8 szinten (pl. `Beállítások > Törzsek > Partnerek`). A csoportokat az **Elemcsoportok** oldalon hozod létre (lásd 12.4.1); az elem űrlapján a Csoport mezőben ezek közül választasz. A bal oldali csoportfában a csoportra kattintva csak annak (és az al-csoportjainak) elemei látszanak; az **Új elem a kijelölt csoportba** gomb előtölti a csoportot. Ugyanaz a név több csoportban is szerepelhet (pl. „Hozzáadás gomb”).
- **Hivatkozás:** a lépésben az elem teljes neve szerepel, pl. `@Beállítások > Törzsek > Partnerek > Hozzáadás gomb`; az „Elemtárból…” lista ezt tölti ki.
- **Használat a lépésnél:** a Lokátor típusa mező felett lévő **Elemtárból…** gomb felugró ablakot nyit: bal oldalon a csoportfában végigmehetsz a csoportokon, jobb oldalon az adott csoport elemei látszanak, felül kereső van (névre, csoportra, lokátorra, megjegyzésre). Az elemet dupla kattintással vagy a **Kiválasztás** gombbal választod ki; a kiválasztott elem neve a gomb alatt látszik. Alapból az elem lokátora és tartaléka a lépés mezőibe **másolódik** (a lépés önállóan működik). Ha bejelölöd a **Hivatkozásként** jelölőnégyzetet, a lépés az elem nevére mutat (`@Név`), így az Elemtárban végzett javítás minden hivatkozó lépésben érvényesül; ilyenkor a lépésszerkesztőben egy panel mutatja az elem adatait.
- **Átnevezés, áthelyezés:** az elem nevének vagy csoportjának módosításakor a tesztekben és makrókban lévő `@RégiNév` hivatkozások is átíródnak.
- **Törlés:** ha az elemet tesztek használják, a program felsorolja őket és megerősítést kér.
- **Hiányzó elem:** ha egy teszt olyan `@Név`-re hivatkozik, ami nincs az Elemtárban, az oldal tetején figyelmeztetés látszik, a lépés futáskor érthető hibával hibás lesz.
- Az Elemtár fájlja (`elemtar.xml`) a **Beállítások → Mappák → Elemtár** mappában van; ha üres, a mentési mappa `Elemtár` almappájában. Közös hálózati mappába téve a csapat együtt használhatja.
- Egy elem csak a saját moduljában használható.

### 12.4.1. Elemcsoportok

Az **Elemcsoportok** oldalon a csoportok szintes fáját építed fel (legfeljebb 8 szint), pl. `Beállítások › Törzsek › Partnerek`.

- **Új főcsoport:** írd be a nevet, majd kattints az **Új főcsoport** gombra.
- **Új alcsoport a kijelöltben:** jelöld ki a szülő csoportot a fában, írd be a nevet, majd kattints a gombra.
- **Kijelölt átnevezése:** az elemek csoportja és a tesztekben lévő hivatkozások is követik az új nevet.
- **Kijelölt törlése:** csak akkor lehetséges, ha a csoporthoz (és az al-csoportjaihoz) nem tartozik elem.
- A csoport neve nem tartalmazhat „>” jelet.

## 13. Mentett tesztek

A **Mentett tesztek** oldal a mentési mappában lévő teszteket listázza. A **Keresés** mező a név, kategória és leírás szerint szűr. Soronként látszik a modul, a lépések száma és a leírás, és a tesztet megnyithatod a megfelelő modulban. A **Frissítés** újratölti a listát, a **Mappa megnyitása** az Intézőt nyitja.

A mentési mappa a **Beállítások → Mappák → Mentett tesztek**; ha üres, az Asztalon lévő `Test` mappa.

### 13.0 Tesztterv készítése

A teszt kártyáján a **Tesztterv** gomb olvasható tesztterv-dokumentumot készít a tesztből: cím, modul, leírás, a változók táblája, majd a lépések táblája (sorszám, lépés, művelet, elem, érték, elvárt eredmény, megjegyzés, üres **Megfelelt** oszlop a kézi végrehajtáshoz). A mentési ablakban **Word (.docx)** vagy **HTML** formátumot választhatsz; a HTML a böngészőből PDF-be nyomtatható. A Word dokumentum fekvő A4-es. A titkos változók értéke nem kerül a tervbe, helyette `***` áll. Az elvárt eredmény a lépés típusából adódik (ellenőrző lépésnél az ellenőrzött érték), a lépés megjegyzése és a futási beállításai (várt hiba, újrapróbálás, ugrás stb.) a Megjegyzés oszlopban jelennek meg.

### 13.1 Teszt verziók

A Web, Desktop és Mobil oldalon a **Lépéssor mentése** minden alkalommal új **verziót** is rögzít. A verzió a mentés idejét és a mentő **gép nevét** is tartalmazza; a gép neve a teszt XML-fájljában is megjelenik (`savedBy`), és a Mentett tesztek kártyáján a mentés ideje mellett látszik. Ha a tartalom nem változott az előző verzióhoz képest, nem készül új verzió. Tesztenként legfeljebb 50 verzió marad meg, a legrégebbiek törlődnek.

A verziók listája a Mentett tesztek oldalon, a teszt kártyáján a **Verziók** gombbal nyílik meg: idő, mentő gép és lépésszám szerint, a legújabb elöl. A **Visszaállítás** a teszt-fájlt a kiválasztott verzióra állítja. A jelenlegi állapot előtte verzióként megmarad, a visszaállítás pedig új verzióként kerül a lista tetejére. Ha a tesztet közben megnyitva tartod a szerkesztőben, a visszaállítás után töltsd be újra.

A verziók a tesztek mellett, a mentett tesztek mappájának `versions` almappájában vannak (tesztenként egy almappa, a teszt nevével). A teszt átnevezésekor az előzmény átkerül az új névhez; törléskor a verziók a mappában megmaradnak.

## 14. Tesztcsomagok

A csomag több mentett tesztet futtat egymás után.

- **+ Új csomag:** adj nevet, leírást, válaszd ki a modult és böngészőt, majd a **Hozzáadás** gombbal add hozzá a teszteket a bal oldali listából. A sorrendet a **Feljebb / Lejjebb** gombokkal állítod; az **Eltávolítás** kiveszi a tesztet.
- **Ha egy teszt hibára fut, a csomag folytatódik a következővel:** bekapcsolva a csomag nem áll le az első hibánál.
- **Futtatás / Leállítás:** a csomag indítása és megállítása. A leállítás az éppen futó teszt aktuális lépése után lép érvénybe.
- **Legutóbbi futtatás:** a csomag utolsó eredménye tesztenként.
- **Ütemezés:** a csomagból ütemezett feladat készíthető; az ütemezés mindig a csomag aktuális tartalmát futtatja.

A csomagban egy modul tesztjei szerepelhetnek. Ütemezett és kézi futásnál is használhatók.

## 15. Futás közben

### 15.1. Kis futásablak

Ha egy teszt vagy csomag elindul, az AT Studio főablaka 0,7 másodperc után a tálcára kerül, és a jobb alsó sarokban megjelenik egy kis, mindig felül lévő ablak (nem veszi el a fókuszt, húzható). Ezen látszik:
- a futás neve, modulja és forrása (Kézi / Ütemezett);
- az **eltelt idő**;
- a haladássáv, az **„N. lépés / összes"** és az aktuális lépés neve;
- a hibás lépések száma;
- **Szünet / Folytatás** és **Leállítás** gomb.

A szünet és a leállítás az éppen végrehajtott lépés után lép érvénybe. A futás végén az ablak eltűnik, és a főablak visszaáll az előző állapotába. Csomagnál a kis ablak „Teszt › lépés" alakban mutatja a pozíciót, a leállítás a csomagot és az éppen futó tesztet is megállítja.

A funkció a **Beállítások** oldalon kikapcsolható („Futás közben kis futásablak").

### 15.2. Töréspont és lépésenkénti futás

- A lépés sorának elején lévő **●** jelre kattintva töréspontot teszel. A futás a lépés végrehajtása **előtt** megáll.
- Megálláskor a főablak előugrik, és a lista felett sáv jelenik meg: **Folytatás**, **Egy lépés** (végrehajtja a lépést, majd a következő előtt újra megáll), **Leállítás**. A kis ablak „Folytatás" gombja is feloldja.
- A töréspontok csak futás közben érvényesek, a teszt fájljába nem kerülnek.
- **Változók értékei:** a megállást jelző sávban a **Változók értékei** lenyitható lista mutatja a futás addig feloldott változóit (név, érték, eredet: teszt-változó / futás közben mentett / beépített). A még nem használt változónál „(még nincs értéke)” áll; a lista nem fogyaszt számlálót és nem állít elő új értéket. A titkos változók és értékek mindig `***`-gal jelennek meg.

### 15.3. Futtatás részben

- **Innentől:** a kiválasztott lépéstől a végéig (a sor végén).
- **Eddig:** az elejétől a kiválasztott lépésig (azt is beleértve).
- **Újrapróbálkozás:** a lépés *Újrapróbálkozás* beállítása szerint.

### 15.4. Ugrások

A **Siker esetén ugrás** és **Hiba esetén ugrás** mezők címke szerint adják meg, hová lép a futás. A program végtelen ciklus ellen védett: ha egy futás aránytalanul sok lépést hajt végre, leáll.

## 16. Előzmények és riport

Az **Előzmények** oldal minden lefutott teszt eredményét tárolja (Web, Desktop és Mobil közösen). Szűrhető modul, kategória és eredmény szerint, kereshető a teszt nevére.

Soronként: teszt neve, modul, időpont, időtartam, eredmény, valamint a műveletek:
- **Újra:** a teljes teszt újrafuttatása az elejétől.
- **Hibás lépéstől:** újrafuttatás az első hibás lépéstől a végéig (előtte az utolsó indító lépéssel, például a böngészőt megnyitó Navigálással).
- **Csak a hibás:** csak az első hibás lépés újrafuttatása.
- **Riport (HTML/PDF):** riport mentése.
- **Törlés:** az előzmény törlése.

### 16.1. Riport

A riport a futás lépéseit, eredményeit, időtartamait, hibaüzeneteit és a képernyőképeket tartalmazza. A mentési ablakban választhatod a **HTML** vagy **PDF** formátumot (a kiterjesztés dönt). A PDF-et a gépen lévő **Microsoft Edge** (vagy Google Chrome) készíti; külön telepítés nem kell. Ha egyik böngésző sincs meg, a HTML-mentés továbbra is működik, és a böngészőből is nyomtathatsz PDF-be.

A riport e-mail mellékletként is megérkezik az ütemezett futások után, ha az e-mail értesítés be van kapcsolva.

### 16.2. Futások összehasonlítása

Az **Előzmények** nézetben jelölj be két futást a sorok elején lévő jelölőnégyzettel, majd kattints az **Összehasonlítás** gombra. A lista alatt megjelenik a lépésenkénti összevetés (A = régebbi, B = újabb futás); a lépéseket név szerint illeszti, így egy beszúrt vagy törölt lépés nem csúsztatja el a sorokat. Jelzett eltérések:

- **Új hiba** (piros): a lépés az A futásban nem volt hibás, a B-ben igen.
- **Javult** (zöld): korábban hibás volt, most nem.
- **Lassabb / Gyorsabb:** legalább 1,5× és 0,5 mp különbség esetén.
- **Több próbálkozás** kellett a lépéshez.
- **A képernyőkép eltér:** a két futás képernyőképének fájltartalma nem azonos.
- **Új / hiányzó lépés.**

A „Csak az eltérések" jelölőnégyzettel a változatlan sorok elrejthetők.

## 17. Ütemezett feladatok

Az ütemezett feladat egy tesztet vagy csomagot indít megadott időben, felügyelet nélkül. Létrehozás: a modul oldalán vagy a csomagnál az **Ütemezés létrehozása / Ütemezés** gombbal.

### 17.1. Ütemezés beállításai

| Gyakoriság | Beállítás |
|---|---|
| Óránként | melyik percben |
| Naponta | óra és perc |
| Hetente | napok, óra, perc |
| Havonta | a hónap napja, óra, perc |

### 17.2. Lista

Az Ütemezett feladatok oldalon minden feladat mellett látszik a modul, a kategória, az utolsó és a következő futás, valamint hogy csomag-e. **Szerkesztés**, **Törlés**, **Kikapcsolás/bekapcsolás**, **Frissítés** érhető el. Az ütemezés szűrhető kategória és platform szerint.

### 17.3. Fontos tudnivalók

- Az ütemezett futás **csak akkor indul el, ha az AT Studio fut** és a számítógép nem alszik. Ha az ütemezést az alkalmazástól függetlenül szeretnéd, használd a Windows Feladatütemezőt az `ATStudio.Cli.exe` programmal (lásd a 22. fejezetet).
- **Egyszerre egy futás** lehet egy modulon. Ha a modulon kézi futás van, az ütemező rákérdez, hogy megszakítsd-e a kézi futást; jóváhagyás nélkül nem szakítja meg.
- Az ütemezett futásokat az **Áttekintés → Mai ütemezések** kártya követi.
- A futás eredménye az Előzmények közé kerül, e-mail értesítéssel együtt (ha be van állítva).

### 17.4. Futtatás parancssorból

A tesztek és csomagok az alkalmazás megnyitása nélkül is indíthatók az **`ATStudio.Cli.exe`** programmal, például a Windows Feladatütemezőből vagy szkriptből. Így az ütemezés nem függ attól, hogy az AT Studio nyitva van-e. A teljes leírást a 22. fejezet tartalmazza.

## 18. Beállítások

A beállítások a **Mentés** gombbal mentődnek (kivéve a témaváltás, ami azonnal érvényes). Az **Alapértelmezettek visszaállítása** a gyári értékekre állít.

A beállítások témák szerint, bal oldali fülekre vannak osztva:

| Fül | Tartalma |
|---|---|
| **Általános** | timeout, megjelenés (sötét téma), kis futásablak futás közben |
| **Mappák és tárolás** | előzmények, riportok, mentett tesztek mappái; képernyőképek és videók mappája, a régi videók törlése |
| **Felvétel (kép, videó)** | mikor készüljön képernyőkép és videó, ellenőrző alapképek |
| **Telepítők és meghajtók** | böngészők és meghajtóik, ffmpeg letöltése |
| **Modulok** | Web modul (alapértelmezett böngésző), Android / Mobil és Windows desktop modul beállításai |
| **Riport-email** | SMTP és értesítések |
| **Kategóriák** | teszt-kategóriák |

A **Mentés** és az **Alapértelmezettek visszaállítása** gomb a fülek alatt van, és az összes fül beállítását együtt menti.

### 18.1. Általános

- **Futás közben kis futásablak:** a futás alatt a főablak a tálcára kerül, és egy kis ablak mutatja a haladást (lásd 18.8).
- **Alapért. timeout (mp):** minden új lépés Timeout mezőjét előre kitölti, mindhárom modulban.

### 18.2. Windows desktop modul

A **Modulok** fülön a **Web modul** kártyán állítható az **alapértelmezett böngésző** (Chrome, Firefox vagy Edge).


- **Alapértelmezett .exe útvonal:** előre kitölti az Érték mezőt az „Alkalmazás indítása" lépésnél.

### 18.3. Android / Mobil modul

- **Alapértelmezett AVD név:** előre kitölti az emulátor nevét.
- **Alapértelmezett APK útvonal:** előre kitölti az Érték mezőt az „Alkalmazás telepítése/indítása" lépésnél.
- **Android SDK gyökérmappa:** ha üres, az `ANDROID_SDK_ROOT` / `ANDROID_HOME` környezeti változót használja.
- **Telefon feloldó PIN / jelszó (opcionális):** lásd a Mobil modul fejezetet.

### 18.4. Mappák

A **Beállítások → Mappák** szakaszban adhatod meg, hová kerüljenek az egyes adatok. Minden sorban van **Tallózás** és **Megnyitás** gomb, a mező alatt pedig a **Használt mappa** látszik, vagyis az a hely, ahol a program ténylegesen dolgozik. Az üresen hagyott mező az alapértelmezett helyet használja.

| Mappa | Mit tárol | Alapértelmezett hely |
|---|---|---|
| Futások | a futtatási rekordok (Web, Desktop, Mobil közösen) | `Dokumentumok\AT Studio\runs` |
| Riportok | a futásonként automatikusan mentett HTML riportok | `Dokumentumok\AT Studio\reports` |
| Kategóriák | a teszt-kategóriák | `Dokumentumok\AT Studio\categories` |
| Ütemezések | az ütemezett feladatok | `Dokumentumok\AT Studio\schedules` |
| Mentett tesztek | a mentett tesztek (XML) és a tesztcsomagok | Asztal\Test |
| Makrók | a közös lépéssorozatok | `<mentett tesztek mappa>\Makrók` |
| Elemtár | az elnevezett elemek (`elemtar.xml`) | `<mentett tesztek mappa>\Elemtár` |

> **Frissítés a régi beállításról:** a korábbi „Előzmények gyökérmappája” beállítás megszűnt. A program az első indításkor a meglévő adataidat (futások, riportok, kategóriák, ütemezések) a régi helyükön hagyja: a mappák a Beállításokban kitöltve jelennek meg. Ahol még nem volt adat, az új alapértelmezett hely a `Dokumentumok\AT Studio`.

> Ha átállítasz egy mappát, a program onnantól az újban dolgozik. A régi mappa fájljait nem helyezi át, azokat másold át kézzel az új helyre.

### 18.5. Képernyőkép-mentés

- **Mentési mappa:** a futás közbeni képernyőképek helye. Minden futáshoz külön almappa jön létre, a teszt nevével és időbélyeggel. Üresen az Asztal.
- **Mikor készüljön képernyőkép:** **Soha**, **Csak hiba esetén** (alapértelmezett), vagy **Minden lépés után**.

> A hibás futásról küldött e-mailben a hibás lépések képernyőképei is megjelennek, de csak akkor, ha a mód nem „Soha".

**Videófelvétel:** az elsődleges képernyőről készül, `teszt-neve_időbélyeg.mp4` néven, Web, Desktop, Mobil és ütemezett futásnál is. Három mód közül választhatsz:

- **Soha** (alapértelmezett): nem készül videó.
- **Csak hiba esetén:** minden futás közben készül felvétel, de a sikeres futás videója a végén törlődik, csak a hibás futásé marad meg.
- **Mindig:** minden futás videója megmarad.

Beállítások:

- **Videó minősége (fájlméret):** *Kicsi fájl* (5 kép/mp, erős tömörítés), *Kiegyensúlyozott* (alapértelmezett; 8 kép/mp, közepes tömörítés) vagy *Jó minőség* (10 kép/mp, gyenge tömörítés). A felvétel minden esetben a képernyő teljes méretén készül, a felbontás nem csökken; a kisebb minőségeknél a mozgás kevésbé folyamatos, és a gyors változások kissé elmosódhatnak. Csak az új felvételekre vonatkozik.
- **Videómappa:** a felvételek helye (Tallózás / Megnyitás). Üresen a Dokumentumok\AT Studio\Videók mappa; a „Használt mappa” sor mutatja a tényleges helyet.
- **Ennyi napnál régebbi videók törlése:** az ennél régebbi videókat a program minden futás elején automatikusan törli (alapérték 30 nap, **0 = soha nem töröl**). A **Régi videók törlése most** gombbal azonnal is lefuttatható. Csak az AT Studio által készített, `…_ÉÉÉÉHHNN_ÓÓPPMM.mp4` nevű fájlokat törli a videómappából, más fájlhoz nem nyúl.
- **ffmpeg:** a felvételt az ffmpeg készíti. A mód Soha-tól eltérőre állításakor a program ellenőrzi, hogy megvan-e; ha nincs, felajánlja a **letöltést és telepítést** (kb. 200 MB, admin jog nem kell). A telepítés a `%AppData%\AT\tools` mappába történik, és az útvonal automatikusan bekerül az **ffmpeg.exe útvonala** mezőbe. Saját ffmpeg.exe is megadható; üresen a program ezt keresi: telepített példány, az alkalmazás mellett (vagy `tools` mappájában), majd a PATH. Ha futáskor mégsem található, a futás felvétel nélkül, figyelmeztetéssel megy tovább.

**Fejezetjelölők:** a videóhoz a program lépésenként rögzíti, hogy melyik lépés hány perc:másodpercnél kezdődött. A felvétel mellett `….fejezetek.txt` fájl készül (idő, ✔ / ✖ HIBA, lépésnév), és ha az ffmpeg engedi, a jelölők az MP4-be is bekerülnek fejezetként (a fejezetmenüt támogató lejátszókban, pl. VLC, a hibás lépés „✖ HIBA — …” névvel). A futás végi értesítés megadja az első hibás lépés idejét a videóban, így azonnal oda lehet ugrani.

A megmaradt videó elérési útja bekerül az előzményekbe, a HTML riportba (kattintható hivatkozásként) és a riport-e-mailbe (a mappa útvonalaként, a fájl nem csatolódik).

### 18.6. Ellenőrző alapképek

Az **Alapkép-kezelő megnyitása** gomb a „Képernyőkép egyezik" lépések alapképeit kezeli (lásd az Ellenőrző lépések fejezetet).

### 18.7. Riport-email

- **Riport-email küldése ütemezett (automatikus) futtatások után:** főkapcsoló. Csak az ütemezett futásokra vonatkozik, kézi futás után nem küld e-mailt.
- **Mikor küldjön emailt:** csak hibás futás esetén / csak sikeres futás esetén / mindig.
- **SMTP szerver (host)** és **Port:** például `smtp.gmail.com`, port `587`.
- **SMTP felhasználónév** és **SMTP jelszó**.
- **SSL/TLS titkosítás használata:** a 465-ös port implicit SSL-t, más port STARTTLS-t használ.
- **Feladó email cím** és **Címzettek** (több címzett vesszővel, pontosvesszővel vagy külön sorban).
- **Teszt email küldése:** kipróbálja a beállítást.

### 18.8. Futás közben kis futásablak

Jelölőnégyzet a kis futásablak be- és kikapcsolásához (lásd a Futás közben fejezetet).

### 18.9. Teszt-kategóriák

A kategóriák a modulok oldalán a teszt neve mellett választhatók, és az Ütemezett feladatok és Előzmények szűrésére is szolgálnak. A kategóriák **három szintűek**: **főkategória › alkategória › csoport** (pl. „Számlázás › Bejövő › Áfás számlák").

**Kezelés a Beállítások / Kategóriák fülön:** három oszlop mutatja a szinteket. Az első oszlopban a főkategóriák vannak; egy főkategóriára kattintva a második oszlopban az alkategóriái, egy alkategóriára kattintva a harmadik oszlopban a csoportjai jelennek meg (a › jel mutatja, hogy egy elemnek vannak gyerekei). Új elemet az adott oszlop alatti mezőbe írt névvel és a mellette lévő **+** gombbal (vagy Enterrel) hozhatsz létre. Az új elem platformjait (Web / Desktop / Mobil) ugyanott, a mező alatt jelölheted be (alapból mind be van jelölve). A kategória platformjai utólag a szerkesztő panelen módosíthatók. A kijelölt kategóriát az oszlopok alatti panelen szerkesztheted: **Név**, **Áthelyezés** (másik szülő alá, vagy főkategóriává; csak olyan hely választható, ahol a 3 szint nem lépődik túl), **Platformok** (Web / Desktop / Mobil) és **Törlés**. Ha egy kategóriát törölsz, az alkategóriái eggyel feljebb, a törölt szülőjéhez kerülnek. Ugyanazon a szinten két azonos nevű kategória nem lehet. Ha egy korábbi vagy importált adatban háromnál több szint volt, a mélyebb elemek a harmadik szintre kerülnek, így semmi nem vész el.

**Kategória választása a tesztnél:** a Kategória mező a kiválasztott kategória teljes útvonalát mutatja (pl. „Általános › REG1"). Kattintásra behúzott fa nyílik, fent keresővel: a keresés a teljes útvonalban talál. Mindenhol a teljes név látszik (a Mentett tesztek, az Előzmények és az Ütemezett feladatok oldalán, a riportban és az emailben is). A szűrőkben egy főkategória kiválasztása az alkategóriák és csoportok elemeit is mutatja.

### 18.9.1. Export és import

A **Mappák és tárolás** fül **Export és import** kártyája a mentett teszteket, tesztcsomagokat, makrókat és a kategóriákat (alkategóriákkal) egyetlen **.atexport** fájlba menti, és másik gépen betölti.

- **Exportálás…:** jelöld be, mi kerüljön bele (Tesztek, Tesztcsomagok, Makrók), majd válaszd ki a fájl helyét. A kategóriák mindig bekerülnek. A titkos változók értéke nem kerül az exportba (a gép Windows-fiókjához kötött titkosítás miatt másik gépen nem olvasható), az importált tesztben újra meg kell adni.
- **Importálás…:** az import mindig **hozzáad**, a meglévő elemeket nem írja felül. Ha már van azonos nevű teszt, csomag vagy makró, az importált elem neve (2), (3) … jelölést kap. A tesztcsomagok és a Makró futtatása lépések az új nevekre mutatnak. A kategóriák összevonódnak: ha ugyanazon szülő alatt már van azonos nevű kategória, azt használja, a hiányzókat létrehozza.

### 18.10. Megjelenés

**Sötét téma** kapcsoló (azonnali hatás).

### 18.11. Böngészők és meghajtók

A Web teszteléshez a böngészőn (Chrome, Edge, Firefox) kívül a hozzá illő **meghajtó** is kell (chromedriver, msedgedriver, geckodriver). A **Böngészők és meghajtók** rész böngészőnként mutatja:

- a böngésző állapotát és verzióját (telepítve van-e),
- a meghajtó állapotát: **telepítve**, **nincs telepítve** vagy **a verzió eltér** a böngészőétől.

Ha valami hiányzik, a gomb a böngészőhöz illő meghajtót letölti és telepíti a `%AppData%\AT\drivers` mappába (haladásjelzős ablakban, admin jog nélkül). Chrome és Edge esetén a meghajtó főverziójának egyeznie kell a böngészőével, ezért böngészőfrissítés után a **Meghajtó frissítése** gombbal érdemes frissíteni. Az **Állapot frissítése** gomb újra lekérdezi az állapotot.

Ha egy teszt olyan böngészőt indítana, amelynél a böngésző vagy a meghajtó hiányzik (vagy nem illik össze), a futás hibaüzenettel áll meg, ami megmondja a teendőt, és a Beállításokra utal. Magát a böngészőt az AT Studio nem telepíti, azt a gyártó oldaláról kell telepíteni. A meghajtó kézzel is elhelyezhető: az `AT.App.exe` mellé vagy a PATH-ba tett `chromedriver.exe` / `msedgedriver.exe` / `geckodriver.exe` is megtalálható (a telepített példány az elsőbbségű).

## 19. E-mail értesítés (Gmail példa)

1. A Google-fiókban kapcsold be a **kétlépcsős azonosítást**.
2. Hozz létre **Alkalmazásjelszót** (App password). A fiók rendes jelszava **nem** működik.
3. A Beállításokban: host `smtp.gmail.com`, port `587`, a felhasználónév a teljes e-mail cím, a jelszó a 16 karakteres alkalmazásjelszó, az SSL/TLS bejelölve.
4. Nyomd meg a **Teszt email küldése** gombot.

**Hibaelhárítás:** ha az e-mail küldés hibával áll le, az üzenetben szerepel a **protokollnapló** elérési útja: `%LocalAppData%\AT Studio\smtp-log.txt`. Ebben a szerver válaszai láthatók (a jelszó kitakarva). A „534 5.7.9 Application-specific password required" hiba azt jelenti, hogy alkalmazásjelszó kell.

## 20. Fájlok és mappák

| Mit | Hol | Formátum |
|---|---|---|
| Mentett tesztek | Mentési mappa (alapból Asztal\Test) | XML |
| Makrók | Makrók mappa | XML (teszt-fájl) |
| Tesztcsomagok | a mentési mappa csomag-almappája | XML |
| Futási előzmények | Futások mappa (alapból `Dokumentumok\AT Studio\runs`) | JSON, futásonként |
| Riportok | Riportok mappa (alapból `Dokumentumok\AT Studio\reports`) | HTML |
| Kategóriák | Kategóriák mappa (alapból `Dokumentumok\AT Studio\categories`) | `test-categories.json` |
| Ütemezések | Ütemezések mappa (alapból `Dokumentumok\AT Studio\schedules`) | `scheduled-tasks.json` |
| Képernyőképek | Képernyőkép mappa | PNG, futásonként almappa |
| Alapképek | Képernyőkép mappa `Baselines` almappa | PNG |
| Piszkozatok | `%LocalAppData%\AT Studio\Drafts` | XML |
| Beállítások | felhasználói beállításfájl | JSON |
| SMTP napló | `%LocalAppData%\AT Studio\smtp-log.txt` | szöveg |

A tesztfájlok sima XML-ek, kézzel is szerkeszthetők és verziókezelőbe tehetők. Gyökéreleme `ATTestSuite`, benne `Step` elemek (azonosító, név, művelet, lokátor típusa, időtúllépés, kihagyás stb.), `Locator`, `Value` és `TargetLocator` gyerekelemmel.

## 21. Hibaelhárítás

| Tünet | Valószínű ok és megoldás |
|---|---|
| „invalid session id" a Navigálásnál | A tesztelő böngészőt bezártad. A Navigálás lépés újraindítja; ha nem, használd a Böngésző bezárása gombot, majd futtasd újra. |
| „Az elem nem található" | Rossz a lokátor, vagy az elem még nem jelent meg. Használd az Elem-keresőt, növeld a Timeout-ot, állíts be várakozást vagy tartalék lokátort. |
| Az e-mail nem tartalmaz képet | A képernyőkép-mód „Soha". Állítsd „Csak hiba esetén"-re. |
| Az e-mail küldése sikertelen | Nézd meg az `smtp-log.txt`-t; Gmailnél alkalmazásjelszó kell. |
| Az ütemezett futás nem indul | Az AT Studio nincs nyitva, a gép alszik, vagy a modul foglalt. Nézd az Áttekintés „Mai ütemezések" kártyáját. |
| A mobil eszköz nem látszik | USB hibakeresés bekapcsolása, RSA-kulcs elfogadása a telefonon, `adb kill-server` majd újraindítás. |
| A parancssori futtatás nem indul vagy nincs kimenete | Lásd a 22. fejezet hibaelhárítási részét (22.13). |
| A PDF-riport nem készül | Nincs Edge/Chrome a gépen; mentsd HTML-ként, és nyomtass PDF-be. |
| Képernyőkép-ellenőrzés mindig hibás | Az oldal dinamikus tartalmat (idő, hirdetés) tartalmaz. Állíts be eltűrést (`név;5`), vagy fogadd el az új alapképet az Alapkép-kezelőben. |
| A mentett teszt nem tölt be | Más modulhoz készült a fájl, vagy sérült az XML. |

## 22. Parancssori futtatás (ATStudio.Cli.exe)

A tesztek és tesztcsomagok az AT Studio ablakának megnyitása nélkül is lefuttathatók egyetlen paranccsal. Ezt használhatod a Windows Feladatütemezőben, `.bat` vagy PowerShell szkriptekben és CI-rendszerekben (Jenkins, Azure DevOps). A futás ugyanúgy működik, mint az alkalmazásban: a lépések, az újrapróbálkozások, az ugrások, a változók és a makrók is érvényesek, és az eredmény bekerül az Előzmények közé.

### 22.1. Mire jó

- **Ütemezés az alkalmazástól függetlenül:** a Windows Feladatütemező akkor is elindítja a tesztet, ha az AT Studio nincs megnyitva.
- **Automatizálás szkriptből:** egy sorral indítható egy teszt vagy egy teljes csomag, például egy éjszakai karbantartó szkriptből.
- **CI-integráció:** a teszt a build része lehet. A kilépési kód mutatja, hogy a futás sikeres volt-e, a JUnit XML pedig a CI saját eredményoldalán is megjelenik.

### 22.2. Az ATStudio.Cli.exe

Az `ATStudio.Cli.exe` a főprogram mellett, ugyanabban a mappában található. Elindítja az AT Studiót ablak nélküli módban, megvárja a futás végét, kiírja az eredményt a konzolra, és a futás kilépési kódjával tér vissza. Ezért várják meg a szkriptek és a Feladatütemező is a végét.

Ha a főprogram nem az ATStudio.Cli.exe mellett van, add meg az útvonalát az `AT_STUDIO_EXE` környezeti változóban.

### 22.3. Gyors példák

Egy mentett teszt futtatása, riporttal:

```
ATStudio.Cli.exe --run "Bejelentkezes.xml" --report "C:\Riportok\bejelentkezes.html"
```

Egy tesztcsomag futtatása ablak nélküli böngészővel, PDF-riporttal és JUnit eredménnyel:

```
ATStudio.Cli.exe --pack "Regresszió" --headless --report "C:\Riportok\regresszio.pdf" --junit "C:\Riportok\regresszio.xml"
```

Egy teszt futtatása másik környezet címével és böngészővel:

```
ATStudio.Cli.exe --run "Kosar.xml" --var alapurl=https://teszt.example.com --browser Edge
```

A szóközt tartalmazó értékeket idézőjelbe kell tenni.

### 22.4. Kapcsolók

| Kapcsoló | Jelentés |
|---|---|
| `--run <teszt>` | Egy mentett teszt futtatása. |
| `--pack <csomag>` | Egy tesztcsomag futtatása. A `--run` és a `--pack` egyszerre nem adható meg. |
| `--report <fájl>` | Riport mentése. A `.html` vagy `.pdf` kiterjesztés dönti el a formátumot. |
| `--junit <fájl>` | Az eredmény mentése JUnit XML formátumban. |
| `--var név=érték` | Változó felülírása erre a futásra. Többször is megadható. Csak a `--run` mellett használható. |
| `--browser <név>` | A böngésző: Chrome, Firefox vagy Edge. Csak a `--run` mellett használható. |
| `--headless` | A Web teszt ablak nélküli böngészőben fut. |
| `--screenshots <mappa>` | A képernyőképek mappája erre az egy futásra. |
| `--email` | A futás végén riport-emailt küld a Beállítások szerint. |
| `--help` | Kiírja a kapcsolók listáját. |

A kapcsolók `--név=érték` alakban is megadhatók, például `--report=eredmeny.html`.

### 22.5. A teszt vagy a csomag megadása

**Teszt (`--run`):** megadhatod elérési úttal (teljes vagy a jelenlegi mappához viszonyított), vagy csak a mentési mappában lévő fájl nevével. A `.xml` kiterjesztést el lehet hagyni. A program először a megadott helyen keres, utána a Beállításokban megadott mentési mappában.

**Csomag (`--pack`):** megadhatod a csomag nevével (például `"Regresszió"`), a fájlnevével (a Csomagok mappában) vagy az elérési útjával. Ha a megadott csomag nem található, a hibaüzenet felsorolja az elérhető csomagokat.

A teszt a saját moduljában fut: a Web, a Desktop és a Mobil teszt is indítható parancssorból.

### 22.6. A kimenet

A program soronként kiírja, mi történik. Egy teszt futásakor az összesítés után a lépések következnek:

```
Teszt indítása: Bejelentkezés (Web)
== Bejelentkezés [Web]: 5 sikeres, 0 hibás, 0 kihagyott / 5 lépés
    1. OK     Navigálás
    2. OK     Szöveg beírás
    ...
Riport: C:\Riportok\bejelentkezes.html
EREDMÉNY: SIKERES
```

Hibás lépésnél a sor végén a hibaüzenet is megjelenik. Csomagnál minden teszt indulásakor kiírja a sorszámot (`[2/5] Teszt neve`), a végén pedig a csomag összesítését.

A kimenet utolsó sora az eredmény: **SIKERES**, **HIBÁS** vagy **HIBA A FUTTATÁSBAN**.

### 22.7. Kilépési kód

| Kód | Jelentés |
|---|---|
| `0` | Minden lépés sikeres volt. |
| `1` | Volt hibás vagy kihagyott lépés, hibás vagy kihagyott teszt a csomagban, vagy a futás idő előtt megszakadt. |
| `2` | Használati vagy futtatási hiba, például nem található a fájl, hibás kapcsoló, vagy nem készült el a kért riport. |

A kilépési kódot cmd-ben a `%errorlevel%`, PowerShellben a `$LASTEXITCODE` mutatja.

### 22.8. Riport

A `--report` kapcsolóval a futás riportja a megadott fájlba kerül. A `.html` kiterjesztés HTML-t, a `.pdf` PDF-et készít. A PDF-hez a gépen Microsoft Edge vagy Google Chrome kell.

- **Egy teszt:** a riport pontosan a megadott fájlba kerül.
- **Csomag:** minden teszthez külön riport készül, sorszámmal és a teszt nevével, például `regresszio-01-Bejelentkezes.html`, `regresszio-02-Kosar.html`.
- Ha a mappa nem létezik, a program létrehozza.

Az Előzményekbe mentett riport ettől függetlenül is elkészül, mint minden futásnál.

### 22.9. JUnit XML

A `--junit` kapcsolóval készült fájl a futás eredményét a CI-rendszerek szabványos formátumában tartalmazza. Minden teszt egy tesztcsomag (`testsuite`), minden lépés egy tesztesetet (`testcase`) ad, a futási idővel. A hibás lépés `failure` elemet kap a hibaüzenettel, a kihagyott vagy nem lefutott lépés `skipped` elemet.

A Jenkins, az Azure DevOps és a legtöbb CI-rendszer ezt beépítve megjeleníti: az eredmények a build oldalán, lépésről lépésre böngészhetők.

### 22.10. Változók felülírása

A `--var név=érték` kapcsolóval felülírhatod a teszt egy változóját erre az egy futásra. A teszt fájlja nem változik. A felülírt változó fix értékű lesz, a lépésekben a szokott `{{név}}` hivatkozással érhető el. Ha a tesztben nincs ilyen nevű változó, a kapcsoló újat hoz létre.

Tipikus használat: ugyanaz a teszt fut egy másik környezeten, a cím paraméterként érkezik (`--var alapurl=https://teszt.example.com`).

A kapcsoló csak a `--run` mellett használható. Csomagban a tesztek a saját változóikkal futnak.

### 22.11. Web teszt ablak nélkül

A `--headless` kapcsolóval a böngésző nem jelenik meg ablakban. A teszt így akkor is lefut, ha a gépen senki nincs bejelentkezve, és nem zavarja a gép használatát. A böngésző ilyenkor 1920×1080 méretű ablakkal dolgozik.

A kapcsoló a Web tesztekre vonatkozik. Desktop és Mobil tesztnél nincs hatása.

### 22.12. Futtatás a Windows Feladatütemezőből

1. Nyisd meg a **Feladatütemezőt**, és válaszd az **Alapvető feladat létrehozása** pontot.
2. Adj nevet a feladatnak, és állítsd be az időzítést (naponta, hetente stb.).
3. A művelet legyen **Program indítása**.
4. **Program/parancsfájl:** az `ATStudio.Cli.exe` teljes elérési útja.
5. **Argumentumok hozzáadása:** a kapcsolók, például `--run "Bejelentkezes.xml" --headless --report "C:\Riportok\napi.html"`
6. **Kezdés helye:** az AT Studio mappája.
7. Mentés után nyisd meg a feladat tulajdonságait. Az **Általános** fülön válaszd ki a megfelelő módot:
   - **Web teszt `--headless` kapcsolóval:** a „Futtatás akkor is, ha a felhasználó nincs bejelentkezve” mód megfelel, a feladat így akkor is lefut, ha senki nincs a gépnél.
   - **Windows desktop és Mobil teszt:** a „Csak akkor fusson, ha a felhasználó be van jelentkezve” módot válaszd. Ezek a modulok a bejelentkezett felhasználó asztalán dolgoznak, a mobil teszthez pedig az Android SDK-nak és a telefonnak is elérhetőnek kell lennie. Futás közben ne használd a gépet.
8. A **Feltételek** fülön érdemes bekapcsolni az „Ébressze fel a számítógépet a feladat futtatásához” lehetőséget.
9. Próbáld ki: jobb gomb a feladaton, **Futtatás**. Az **Előzmények** fülön a „Utolsó futtatás eredménye” mutatja a kilépési kódot: `0x0` a sikeres, `0x1` a hibás futás.

Ez az ütemezés független az AT Studio saját ütemező oldalától.

### 22.13. Hibaelhárítás

| Tünet | Valószínű ok és megoldás |
|---|---|
| „Az AT Studio főprogram nem található” | Az `ATStudio.Cli.exe` nincs a főprogram mellett. Másold át a mappába az `ATStudio.Cli.*` fájlokat, vagy add meg a főprogram útvonalát az `AT_STUDIO_EXE` környezeti változóban. |
| 2-es kilépési kód és „A teszt nem található” | Hibás fájlnév vagy elérési út. Add meg a teljes útvonalat, vagy ellenőrizd, hogy a teszt a Beállításokban megadott mentési mappában van-e. |
| 2-es kilépési kód és „A csomag nem található” | A hibaüzenet felsorolja az elérhető csomagokat. Használd valamelyik nevét vagy fájlnevét. |
| A tesztben `{{változó}}` szöveg marad | A változó neve nem egyezik. Ellenőrizd a teszt Változók paneljén, vagy add meg a `--var` kapcsolóval. |
| A PDF-riport nem készül | A gépen nincs Edge vagy Chrome. Használj `.html` kiterjesztést. |
| Nem jelenik meg e-mail | Add meg a `--email` kapcsolót, és ellenőrizd a Beállítások → Riport-email részt (kapcsoló, mikor küldjön, SMTP). |
| A Feladatütemezőben a feladat nem indul el, vagy azonnal véget ér | Ellenőrizd a **Kezdés helye** mezőt, az idézőjeleket az elérési utakban, és hogy a kiválasztott felhasználónak van-e jogosultsága a mappákhoz. |
| Desktop vagy Mobil teszt a Feladatütemezőben hibázik | A feladat „Csak akkor fusson, ha a felhasználó be van jelentkezve” módban fusson, a képernyő ne legyen zárolva. |
| Futás közben a program lefagyott | A `Ctrl+C` leállítja a futást, és a böngészőt is bezárja. A leálló futás a következő előzményekben hiányos lehet. |

Ajánlott, hogy a parancssori futás és az ablakos program ne használja egyszerre ugyanazt a modult (ugyanazt a telefont vagy asztali alkalmazást), mert a két futás zavarhatja egymást.

### 22.14. Kipróbálás lépésenként

1. Zárd be az AT Studio ablakát, és nyiss parancssort az AT Studio mappájában.
2. `ATStudio.Cli.exe --help` kiírja a kapcsolókat, a kilépési kód 0.
3. Futtass egy egyszerű Web tesztet: `ATStudio.Cli.exe --run "TesztNeve.xml" --headless --report "C:\Temp\teszt.html" --junit "C:\Temp\teszt.xml"`. Ellenőrizd a kimenetet, a kilépési kódot (0), a riportot és a JUnit fájlt. A futás megjelenik az Előzményekben is.
4. Rontsd el egy másolat egyik ellenőrző lépését, és futtasd újra. A kilépési kódnak 1-nek kell lennie, a kimenetben a hibás lépéssel.
5. Próbáld ki a `--var` és a `--browser` kapcsolót.
6. Futtass egy csomagot: `ATStudio.Cli.exe --pack "CsomagNeve" --report "C:\Temp\csomag.html"`. Tesztenként külön riportfájlok készülnek.
7. Állítsd be ugyanezt a Feladatütemezőben, és futtasd kézzel a feladatot.

### 22.15. Példák szkriptekhez és CI-hoz

**Batch szkript:**

```
@echo off
cd /d "C:\Program Files\AT Studio"
ATStudio.Cli.exe --pack "Regresszió" --headless --report "D:\Riportok\regresszio.html" --junit "D:\Riportok\regresszio.xml"
if errorlevel 1 (
    echo A tesztek hibasak vagy nem futottak le.
    exit /b 1
)
```

**PowerShell:**

```
& "C:\Program Files\AT Studio\ATStudio.Cli.exe" --run "Bejelentkezes.xml" --headless --junit "eredmeny.xml"
exit $LASTEXITCODE
```

**Jenkins (Jenkinsfile részlet):** a teszt fusson le akkor is, ha hibás, hogy az eredmény megjelenjen:

```
stage('AT Studio') {
    steps {
        bat 'ATStudio.Cli.exe --pack "Regresszió" --headless --junit eredmeny.xml'
    }
    post {
        always { junit 'eredmeny.xml' }
    }
}
```

**Azure DevOps (pipeline részlet):**

```
- script: ATStudio.Cli.exe --pack "Regresszió" --headless --junit $(Build.ArtifactStagingDirectory)\eredmeny.xml
  displayName: AT Studio tesztek
- task: PublishTestResults@2
  condition: succeededOrFailed()
  inputs:
    testResultsFormat: JUnit
    testResultsFiles: '$(Build.ArtifactStagingDirectory)\eredmeny.xml'
```

Az ügynök (agent) legyen Windows gép. Desktop tesztekhez az ügynöknek interaktív felhasználói munkamenetben kell futnia.

## 23. Szószedet

| Fogalom | Jelentés |
|---|---|
| AVD | Android Virtual Device — az Android emulátor virtuális eszköze |
| Alapkép | Referenciakép a képernyőkép-ellenőrzéshez |
| Appium | Mobil automatizálási keretrendszer, amelyet a Mobil modul használ |
| Assert / Ellenőrzés | Lépés, amely egy feltételt ellenőriz, és hibás, ha nem teljesül |
| Címke | A lépés azonosítója az ugrásokhoz |
| Headless | Ablak nélküli böngészőfuttatás |
| JUnit XML | A CI-rendszerek szabványos teszteredmény-formátuma |
| Kilépési kód | A parancssori futtatás eredménye számként: 0 = sikeres |
| Flaky / instabil teszt | Ugyanazon feltételek mellett hol sikeres, hol hibás teszt |
| Lokátor | Az elem azonosítása (id, XPath, CSS stb.) |
| Makró | Névvel hívható lépéssorozat |
| Töréspont | Jelölés, ahol a futás megáll a lépés végrehajtása előtt |
| UI Automation | A Windows felhasználói felület-automatizálási rétege |
