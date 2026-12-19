@echo off
REM ============================================================================
REM AT Studio - Portable ZIP-csomag keszitese
REM ============================================================================
REM Ez a szkript feltetelezi, hogy mar lefutott a self-contained publish
REM (lasd README_Installer.md 2. lepes), a foprogram (b) ES a parancssori
REM futtato (c) is, es a kimenet itt van:
REM   AT.App\bin\Release\net9.0-windows\win-x64\publish\
REM
REM Barhonnan futtathato (dupla kattintas, vagy parancssorbol): a szkript
REM mindig a sajat helyehez kepest a solution gyokerebe lep (ahol az AT.sln van).
REM A kesz ZIP a solution gyokereben jon letre.
REM ============================================================================

setlocal

REM Ez a szkript az Installer mappaban van, a solution gyokere egy szinttel feljebb.
cd /d "%~dp0.."

set VERSION=1.0.0
set PUBLISH_DIR=AT.App\bin\Release\net9.0-windows\win-x64\publish
set OUTPUT_ZIP=AT-Studio-Portable-%VERSION%.zip

echo Solution gyokere: %CD%

if not exist "%PUBLISH_DIR%" (
    echo.
    echo HIBA: A publish mappa nem talalhato: %CD%\%PUBLISH_DIR%
    echo Eloszor futtasd le a self-contained publish parancsokat - lasd README_Installer.md 2. lepes.
    goto :fail
)

if not exist "%PUBLISH_DIR%\AT.App.exe" (
    echo.
    echo HIBA: Hianyzik az AT.App.exe a publish mappabol: %PUBLISH_DIR%
    goto :fail
)

if not exist "%PUBLISH_DIR%\ATStudio.Cli.exe" (
    echo.
    echo HIBA: Hianyzik az ATStudio.Cli.exe a publish mappabol.
    echo Futtasd le a parancssori futtato publish-at is - lasd README_Installer.md 2/c lepes.
    goto :fail
)

echo Portable ZIP keszitese: %OUTPUT_ZIP%
echo Forras mappa: %PUBLISH_DIR%

REM A PowerShell Compress-Archive-t hasznaljuk, ez minden Windows 10/11-en
REM alapbol elerheto, nincs kulon eszkoz-fuggoseg.
powershell -NoProfile -Command "Compress-Archive -Path '%PUBLISH_DIR%\*' -DestinationPath '%OUTPUT_ZIP%' -Force"

if errorlevel 1 (
    echo.
    echo HIBA: a ZIP keszitese sikertelen volt.
    goto :fail
)

if not exist "%OUTPUT_ZIP%" (
    echo.
    echo HIBA: a ZIP nem jott letre.
    goto :fail
)

echo.
echo Kesz: %CD%\%OUTPUT_ZIP%
echo Ez a ZIP kicsomagolas utan azonnal futtathato - AT.App.exe -, nincs kulon telepites.
echo A parancssori futtato: ATStudio.Cli.exe (a ZIP-ben, az AT.App.exe mellett).
goto :end

:fail
echo.
echo A ZIP nem keszult el.
endlocal
REM Dupla kattintasnal az ablak ne csukodjon be a hibauzenet elott.
echo %cmdcmdline% | find /i "/c" >nul && pause
exit /b 1

:end
REM Dupla kattintasnal tartsuk nyitva az ablakot, hogy lathato legyen az eredmeny.
echo %cmdcmdline% | find /i "/c" >nul && pause
endlocal
