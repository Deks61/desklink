using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DeskLink.UI;

public static class AppIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateIcon(int size = 64)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float pad = size * 0.04f;
            float r = size * 0.22f;
            using var bgPath = CreateRoundedRect(new RectangleF(pad, pad, size - pad * 2, size - pad * 2), r);
            using var bgBrush = new LinearGradientBrush(
                new PointF(0, 0),
                new PointF(size, size),
                Color.FromArgb(24, 34, 54),
                Color.FromArgb(11, 14, 20));
            g.FillPath(bgBrush, bgPath);

            using var monPen = new Pen(Color.FromArgb(79, 140, 255), size * 0.065f) { LineJoin = LineJoin.Round };
            using var monPath = CreateRoundedRect(
                new RectangleF(size * 0.16f, size * 0.22f, size * 0.54f, size * 0.38f),
                size * 0.06f);
            g.DrawPath(monPen, monPath);

            using var standPen = new Pen(Color.FromArgb(56, 217, 169), size * 0.06f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(standPen, size * 0.43f, size * 0.60f, size * 0.43f, size * 0.70f);
            g.DrawLine(standPen, size * 0.30f, size * 0.70f, size * 0.56f, size * 0.70f);

            using var phonePath = CreateRoundedRect(
                new RectangleF(size * 0.59f, size * 0.39f, size * 0.25f, size * 0.42f),
                size * 0.055f);
            using var phoneBg = new SolidBrush(Color.FromArgb(15, 21, 32));
            g.FillPath(phoneBg, phonePath);
            using var phonePen = new Pen(Color.FromArgb(56, 217, 169), size * 0.05f);
            g.DrawPath(phonePen, phonePath);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
