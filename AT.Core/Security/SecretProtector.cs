using System.Runtime.InteropServices;
using System.Text;

namespace AT.Core.Security;

/// <summary>
/// Titkos értékek (jelszavak, PIN-kódok) védett tárolása a lemezen. A Windows DPAPI-t használja
/// az aktuális felhasználó kulcsával (CryptProtectData), ezért:
///  - a titkosított érték csak ugyanazzal a Windows-felhasználóval, ugyanazon a gépen olvasható vissza;
///  - nincs külön jelszó vagy kulcs, amit kezelni kellene.
/// A védett érték "enc:v1:" előtagú Base64 szöveg. Ami nem ilyen, azt sima szövegnek tekinti
/// (így a régi, titkosítás előtt mentett értékek is betölthetők, és a következő mentéskor védetté válnak).
/// </summary>
public static class SecretProtector
{
    public const string Prefix = "enc:v1:";

    public static bool IsProtected(string? value)
        => value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Titkosítja az értéket (üres vagy már védett értéket változatlanul hagy).</summary>
    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain) || IsProtected(plain))
            return plain;

        try
        {
            var protectedBytes = Transform(Encoding.UTF8.GetBytes(plain), protect: true);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            // Ha a titkosítás nem elérhető (nem Windows), inkább ne mentsünk titkot, mint hogy nyíltan tegyük.
            return null;
        }
    }

    /// <summary>Visszafejti az értéket. Ha nem védett, változatlanul adja vissza. Ha a visszafejtés
    /// nem sikerül (más felhasználó vagy gép), <paramref name="readable"/> hamis, az érték üres.</summary>
    public static string? Unprotect(string? stored, out bool readable)
    {
        readable = true;
        if (!IsProtected(stored))
            return stored;

        try
        {
            var bytes = Convert.FromBase64String(stored![Prefix.Length..]);
            return Encoding.UTF8.GetString(Transform(bytes, protect: false));
        }
        catch
        {
            readable = false;
            return null;
        }
    }

    public static string? Unprotect(string? stored) => Unprotect(stored, out _);

    // ---------- DPAPI (crypt32.dll) ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved,
        IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved,
        IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inBlob = new DataBlob { cbData = input.Length, pbData = Marshal.AllocHGlobal(input.Length) };
        DataBlob outBlob = default;
        try
        {
            Marshal.Copy(input, 0, inBlob.pbData, input.Length);

            var ok = protect
                ? CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out outBlob);

            if (!ok)
                throw new InvalidOperationException("A DPAPI művelet sikertelen: " + Marshal.GetLastWin32Error());

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }
}
