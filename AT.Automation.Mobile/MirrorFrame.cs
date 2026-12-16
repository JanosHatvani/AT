namespace AT.Automation.Mobile;

/// <summary>
/// Egy nyers (tömörítetlen) képkocka a telefon kijelzőjéről, a tükrözéshez: BGRA sorrendű,
/// soronként Width*4 bájt. Az "adb exec-out screencap" nyers kimenetéből készül — gyorsabb,
/// mint a PNG-s változat, mert a telefonnak nem kell PNG-be tömörítenie minden képkockát.
/// </summary>
public sealed record MirrorFrame(int Width, int Height, byte[] Bgra);