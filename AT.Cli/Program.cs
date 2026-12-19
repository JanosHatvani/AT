using System.Diagnostics;
using System.Text;

// AT Studio parancssori indító (ATStudio.Cli.exe).
// Elindítja a főprogramot ablak nélküli módban (--cli), megvárja a végét, továbbítja a kimenetét és a kilépési kódját.
// Így a CI, a Windows Feladatütemező és a .bat szkriptek is megvárják a futás végét és olvassák az eredményt.

Console.OutputEncoding = Encoding.UTF8;

var appExe = FindAppExe();
if (appExe is null)
{
    Console.Error.WriteLine("HIBA: az AT Studio főprogram nem található az ATStudio.Cli.exe mellett.");
    Console.Error.WriteLine("Másold az ATStudio.Cli.* fájlokat az AT Studio mappájába, vagy add meg az AT_STUDIO_EXE környezeti változóban a főprogram útvonalát.");
    return 2;
}

var psi = new ProcessStartInfo(appExe)
{
    UseShellExecute = false,
    CreateNoWindow = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    StandardOutputEncoding = Encoding.UTF8,
    StandardErrorEncoding = Encoding.UTF8,
    WorkingDirectory = Environment.CurrentDirectory
};
psi.ArgumentList.Add("--cli");
foreach (var arg in args)
    psi.ArgumentList.Add(arg);

using var child = new Process { StartInfo = psi };
child.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine(e.Data); };
child.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };

Console.CancelKeyPress += (_, e) =>
{
    // Ctrl+C: a gyerekfolyamatot (és a böngészőt/drivert) is leállítjuk.
    e.Cancel = true;
    try { child.Kill(entireProcessTree: true); } catch { /* már leállt */ }
};

try
{
    child.Start();
}
catch (Exception ex)
{
    Console.Error.WriteLine("HIBA: az AT Studio nem indítható: " + ex.Message);
    return 2;
}

child.BeginOutputReadLine();
child.BeginErrorReadLine();
child.WaitForExit();
return child.ExitCode;

static string? FindAppExe()
{
    var fromEnv = Environment.GetEnvironmentVariable("AT_STUDIO_EXE");
    if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
        return fromEnv;

    foreach (var name in new[] { "AT.App.exe", "ATStudio.exe", "AT Studio.exe" })
    {
        var path = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(path))
            return path;
    }
    return null;
}
