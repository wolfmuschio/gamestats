using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GameStats;

/// <summary>The app's icon, drawn in code (no image files to ship): three bars on a dark rounded square.</summary>
internal static class AppIcon
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float r = size * 0.22f, d = r * 2, s = size - 1;
        using (var path = new GraphicsPath())
        {
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(s - d, 0, d, d, 270, 90);
            path.AddArc(s - d, s - d, d, d, 0, 90);
            path.AddArc(0, s - d, d, d, 90, 90);
            path.CloseFigure();
            using var bg = new SolidBrush(Color.FromArgb(25, 28, 35));
            g.FillPath(bg, path);
        }

        float pad = size * 0.2f, gap = size * 0.08f;
        float barW = (size - 2 * pad - 2 * gap) / 3;
        float[] heights = [0.45f, 0.75f, 0.6f];
        using var bar = new SolidBrush(Color.FromArgb(79, 195, 247));
        for (int i = 0; i < 3; i++)
        {
            float h = (size - 2 * pad) * heights[i];
            g.FillRectangle(bar, pad + i * (barW + gap), size - pad - h, barW, h);
        }
        return bmp;
    }

    public static Icon Create(int size)
    {
        using var bmp = Draw(Math.Clamp(size, 16, 256));
        IntPtr h = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(h);
            return (Icon)temp.Clone();
        }
        finally { DestroyIcon(h); }
    }
}
