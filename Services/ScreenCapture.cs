using System.Drawing.Imaging;

namespace Ghostbar.Services;

static class ScreenCapture
{
    private const int MaxWidth = 1440;

    /// <summary>One PNG for each monitor. A single picture of all of them would be too small to read.</summary>
    public static IReadOnlyList<string> CaptureScreens() =>
        Screen.AllScreens.OrderByDescending(s => s.Primary).Select(s => Capture(s.Bounds)).ToList();

    private static string Capture(Rectangle bounds)
    {
        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

        var scale = Math.Min(1.0, (double)MaxWidth / full.Width);
        using var scaled = new Bitmap(full, Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
        using var ms = new MemoryStream();
        scaled.Save(ms, ImageFormat.Png);
        return Convert.ToBase64String(ms.ToArray());
    }
}
