using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AT.Core.Assertions;

namespace AT.App.Services;

/// <summary>
/// PNG-k képpont-összehasonlítása a WPF képdekódolójával. Az App indulásakor egyszer kell
/// regisztrálni: WpfScreenshotComparer.Register();
/// </summary>
public static class WpfScreenshotComparer
{
    private const int ChannelTolerance = 16; // az élsimítás / tömörítés zaját ignorálja

    public static void Register() => AssertionEngine.ScreenshotComparer = Compare;

    public static ScreenshotDiffResult Compare(byte[] baseline, byte[] actual)
    {
        var a = Decode(baseline, out var wa, out var ha);
        var b = Decode(actual, out var wb, out var hb);

        if (wa != wb || ha != hb)
            return new ScreenshotDiffResult(true, 100, null);

        var diff = new byte[a.Length];
        long different = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            var d = Math.Abs(a[i] - b[i]) > ChannelTolerance
                || Math.Abs(a[i + 1] - b[i + 1]) > ChannelTolerance
                || Math.Abs(a[i + 2] - b[i + 2]) > ChannelTolerance;

            if (d)
            {
                different++;
                diff[i] = 0; diff[i + 1] = 0; diff[i + 2] = 255; diff[i + 3] = 255; // piros
            }
            else
            {
                // halvány háttér az eredeti képből
                diff[i] = (byte)(b[i] / 3 + 170);
                diff[i + 1] = (byte)(b[i + 1] / 3 + 170);
                diff[i + 2] = (byte)(b[i + 2] / 3 + 170);
                diff[i + 3] = 255;
            }
        }

        var percent = 100.0 * different / (wa * ha);
        byte[]? diffPng = null;
        if (different > 0)
        {
            var bmp = BitmapSource.Create(wa, ha, 96, 96, PixelFormats.Bgra32, null, diff, wa * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            diffPng = ms.ToArray();
        }

        return new ScreenshotDiffResult(false, percent, diffPng);
    }

    private static byte[] Decode(byte[] png, out int width, out int height)
    {
        using var ms = new MemoryStream(png);
        var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        width = converted.PixelWidth;
        height = converted.PixelHeight;
        var pixels = new byte[width * height * 4];
        converted.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }
}
