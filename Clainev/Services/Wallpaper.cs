using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Clainev.Services;

public static class Wallpaper
{
    public static string GetCurrent()
    {
        var sb = new StringBuilder(520);
        Native.SystemParametersInfo(Native.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0);
        return sb.ToString();
    }

    public static void SetFile(string path)
    {
        if (!string.IsNullOrEmpty(path) && !File.Exists(path))
            throw new FileNotFoundException("Wallpaper file not found", path);
        if (!Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path,
                Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE))
            throw new InvalidOperationException("Windows refused to change the wallpaper");
    }

    /// <summary>Renders a solid colour (or two-colour vertical gradient) wallpaper and applies it.</summary>
    public static string SetColor(string topHex, string? bottomHex = null)
    {
        int w = Math.Max(Native.GetSystemMetrics(Native.SM_CXSCREEN), 800);
        int h = Math.Max(Native.GetSystemMetrics(Native.SM_CYSCREEN), 600);

        Color top = ParseHex(topHex);
        Color bottom = bottomHex is null ? top : ParseHex(bottomHex);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new LinearGradientBrush(top, bottom, 90);
            dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);

        string dir = Path.Combine(AppPaths.DataDir, "wallpapers");
        Directory.CreateDirectory(dir);
        // unique name so older wallpapers stay available for undo
        string file = Path.Combine(dir, $"wall_{DateTime.Now:yyyyMMdd_HHmmss_fff}.bmp");
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(file)) encoder.Save(fs);

        SetFile(file);
        return file;
    }

    public static Color ParseHex(string hex)
    {
        hex = hex.Trim().TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;                       // RRGGBB → AARRGGBB
        else if (hex.Length == 8) hex = hex[6..] + hex[..6];         // RRGGBBAA → AARRGGBB
        else throw new ArgumentException($"Colour should look like #RRGGBB, got: {hex}");
        return (Color)ColorConverter.ConvertFromString("#" + hex);
    }
}
