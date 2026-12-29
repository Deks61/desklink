using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace DeskLink.Native;

public sealed record MonitorInfo(int Index, string Name, int Width, int Height, bool IsPrimary);

public sealed class ScreenCaptureService
{
    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo
        .GetImageEncoders()
        .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var screens = WinForms.Screen.AllScreens;
        var list = new List<MonitorInfo>(screens.Length);
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            list.Add(new MonitorInfo(i, s.DeviceName, s.Bounds.Width, s.Bounds.Height, s.Primary));
        }
        return list;
    }

    public byte[]? CaptureJpeg(int monitorIndex, double scale, int quality)
    {
        if (JpegCodec is null)
            return null;

        var screens = WinForms.Screen.AllScreens;
        if (screens.Length == 0)
            return null;

        int idx = Math.Clamp(monitorIndex, 0, screens.Length - 1);
        var bounds = screens[idx].Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        double safeScale = Math.Clamp(scale, 0.25, 1.0);
        int safeQuality = Math.Clamp(quality, 20, 95);

        try
        {
            using var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            Bitmap target = raw;
            Bitmap? resized = null;
            try
            {
                if (safeScale < 0.99)
                {
                    int w = Math.Max(1, (int)Math.Round(bounds.Width * safeScale));
                    int h = Math.Max(1, (int)Math.Round(bounds.Height * safeScale));
                    resized = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                    using (var rg = Graphics.FromImage(resized))
                    {
                        rg.InterpolationMode = InterpolationMode.Bilinear;
                        rg.CompositingQuality = CompositingQuality.HighSpeed;
                        rg.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                        rg.DrawImage(raw, 0, 0, w, h);
                    }
                    target = resized;
                }

                using var encParams = new EncoderParameters(1);
                encParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)safeQuality);
                using var ms = new MemoryStream(64 * 1024);
                target.Save(ms, JpegCodec, encParams);
                return ms.ToArray();
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch (Win32Exception)
        {
            // Desktop locked, UAC prompt, or session disconnected.
            return null;
        }
        catch (ExternalException)
        {
            return null;
        }
    }
}
