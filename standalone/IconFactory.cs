using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SteamRelink;

internal static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static readonly Color SteamBlue = Color.FromArgb(255, 102, 192, 244);  // #66c0f4
    public static readonly Color StateGreen = Color.FromArgb(255, 102, 214, 110);
    public static readonly Color StateAmber = Color.FromArgb(255, 245, 166, 35);
    public static readonly Color StateRed = Color.FromArgb(255, 235, 87, 87);
    public static readonly Color StateGray = Color.FromArgb(255, 154, 164, 174);

    private static readonly Color WhiteSoft = Color.FromArgb(255, 242, 248, 253);
    private static readonly Color DiscEdge = Color.FromArgb(255, 14, 23, 35);

    /// <summary>Draws a round Steam-inspired SteamRelink icon in the given state accent color and visual style.</summary>
    public static Bitmap CreateBitmap(int size, Color? accent = null, TrayIconStyle style = TrayIconStyle.Classic)
    {
        var color = accent ?? SteamBlue;
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size / 24f;
        switch (style)
        {
            case TrayIconStyle.Mono:
                DrawBolt(g, s, color);
                break;
            case TrayIconStyle.Neon:
                DrawNeonLink(g, s, color);
                break;
            case TrayIconStyle.Signal:
                DrawSignal(g, s, color);
                break;
            default:
                DrawClassic(g, s, color);
                break;
        }

        return bitmap;
    }

    // ---------- styles ----------

    /// <summary>Classic: deep navy round badge with an abstract white Yagi antenna; the driven element and rim carry the state color.</summary>
    private static void DrawClassic(Graphics g, float s, Color color)
    {
        var disc = DiscRect(s);
        using (var fill = new LinearGradientBrush(
                   new PointF(4f * s, 2.5f * s), new PointF(20f * s, 22f * s),
                   Color.FromArgb(255, 44, 78, 107), DiscEdge))
            g.FillEllipse(fill, disc);

        using (var highlight = new Pen(Color.FromArgb(64, 255, 255, 255), 0.85f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(highlight, DiscRect(s, inset: 1.5f), 214f, 52f);

        using (var rim = new Pen(color, 1.55f * s))
            g.DrawEllipse(rim, DiscRect(s, inset: 0.45f));

        // Abstract Yagi-Uda antenna: a horizontal boom with a long reflector, state-colored
        // driven dipole, and two progressively shorter directors pointing to the right.
        using var boomPen = new Pen(Color.FromArgb(220, WhiteSoft), 1.45f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(boomPen, 4.9f * s, 12.2f * s, 19.1f * s, 12.2f * s);

        using var whitePen = new Pen(WhiteSoft, 1.95f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(whitePen, 6.8f * s, 6.0f * s, 6.8f * s, 18.4f * s);     // reflector
        g.DrawLine(whitePen, 14.1f * s, 8.75f * s, 14.1f * s, 15.65f * s);  // director 1
        g.DrawLine(whitePen, 17.1f * s, 9.95f * s, 17.1f * s, 14.45f * s);  // director 2

        using var drivenPen = new Pen(color, 2.15f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(drivenPen, 10.5f * s, 7.35f * s, 10.5f * s, 17.05f * s); // driven element
    }

    /// <summary>Mono: solid state-colored round badge with one bold white lightning bolt — instant relink.</summary>
    private static void DrawBolt(Graphics g, float s, Color color)
    {
        var disc = DiscRect(s);
        using (var fill = new LinearGradientBrush(
                   new PointF(4.5f * s, 2.5f * s), new PointF(19.5f * s, 22f * s),
                   Lighten(color, 0.24f), Darken(color, 0.16f)))
            g.FillEllipse(fill, disc);

        using (var rim = new Pen(Darken(color, 0.36f), 1.0f * s))
            g.DrawEllipse(rim, DiscRect(s, inset: 0.3f));

        using (var highlight = new Pen(Color.FromArgb(92, 255, 255, 255), 0.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(highlight, DiscRect(s, inset: 1.55f), 214f, 52f);

        var bolt = new[]
        {
            new PointF(14.4f * s, 4.1f * s),
            new PointF(7.15f * s, 13.15f * s),
            new PointF(11.35f * s, 13.15f * s),
            new PointF(9.65f * s, 20.0f * s),
            new PointF(16.95f * s, 10.55f * s),
            new PointF(12.65f * s, 10.55f * s),
        };
        using var boltBrush = new SolidBrush(WhiteSoft);
        g.FillPolygon(boltBrush, bolt);
        using var boltEdge = new Pen(WhiteSoft, 0.85f * s) { LineJoin = LineJoin.Round };
        g.DrawPolygon(boltEdge, bolt);
    }

    /// <summary>Neon: near-black badge with a crisp neon halo and two interlocked chain links — relink.</summary>
    private static void DrawNeonLink(Graphics g, float s, Color color)
    {
        var disc = DiscRect(s);
        using (var fill = new LinearGradientBrush(
                   new PointF(5f * s, 2f * s), new PointF(19f * s, 22f * s),
                   Color.FromArgb(255, 20, 32, 50), Color.FromArgb(255, 6, 10, 18)))
            g.FillEllipse(fill, disc);

        // Crisp neon ring with a thin soft halo layer.
        using (var halo = new Pen(Color.FromArgb(58, color), 2.5f * s))
            g.DrawEllipse(halo, DiscRect(s, inset: 1.15f));
        using (var rim = new Pen(color, 1.15f * s))
            g.DrawEllipse(rim, DiscRect(s, inset: 1.15f));

        // Two interlocked stadium-shaped links, rotated 45 degrees.
        var state = g.Save();
        try
        {
            g.TranslateTransform(12f * s, 12f * s);
            g.RotateTransform(-45f);
            g.ScaleTransform(s, s);

            var linkColor = Lighten(color, 0.12f);
            using var leftPen = new Pen(linkColor, 1.9f) { LineJoin = LineJoin.Round };
            using var gapPen = new Pen(Color.FromArgb(255, 9, 14, 24), 3.75f) { LineJoin = LineJoin.Round };
            using var rightPen = new Pen(linkColor, 1.9f) { LineJoin = LineJoin.Round };

            using var leftPath = StadiumPath(-6.75f, -2.55f, 8.4f, 5.1f);
            using var rightPath = StadiumPath(-1.65f, -2.55f, 8.4f, 5.1f);

            g.DrawPath(leftPen, leftPath);
            g.DrawPath(gapPen, rightPath);
            g.DrawPath(rightPen, rightPath);
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>Signal: deep-blue badge with a state-colored dot and two broadcast arcs — connection regained.</summary>
    private static void DrawSignal(Graphics g, float s, Color color)
    {
        var disc = DiscRect(s);
        using (var fill = new LinearGradientBrush(
                   new PointF(4f * s, 2.5f * s), new PointF(20f * s, 22f * s),
                   Color.FromArgb(255, 34, 66, 94), DiscEdge))
            g.FillEllipse(fill, disc);

        using (var highlight = new Pen(Color.FromArgb(54, 255, 255, 255), 0.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(highlight, DiscRect(s, inset: 1.55f), 214f, 52f);

        using (var rim = new Pen(Color.FromArgb(190, color), 1.25f * s))
            g.DrawEllipse(rim, DiscRect(s, inset: 0.45f));

        // Broadcast waves fanning upwards from a center dot.
        using var wavePen = new Pen(color, 2.15f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        const float cy = 16.7f;
        g.DrawArc(wavePen, ArcRectAt(12f, cy, 4.45f, s), 220f, 100f);
        g.DrawArc(wavePen, ArcRectAt(12f, cy, 7.75f, s), 220f, 100f);

        using var dotBrush = new SolidBrush(color);
        g.FillEllipse(dotBrush, (12f - 1.7f) * s, (cy - 1.7f) * s, 3.4f * s, 3.4f * s);
    }

    // ---------- drawing helpers ----------

    private static RectangleF DiscRect(float s, float inset = 0f)
    {
        const float radius = 10.7f;
        var r = radius - inset;
        return new RectangleF((12f - r) * s, (12f - r) * s, r * 2f * s, r * 2f * s);
    }

    private static RectangleF ArcRectAt(float cx, float cy, float radius, float s) =>
        new((cx - radius) * s, (cy - radius) * s, radius * 2f * s, radius * 2f * s);

    private static GraphicsPath StadiumPath(float x, float y, float w, float h)
    {
        var path = new GraphicsPath();
        float r = h / 2f;
        path.AddArc(x, y, h, h, 90f, 180f);
        path.AddArc(x + w - h, y, h, h, 270f, 180f);
        path.CloseFigure();
        return path;
    }

    private static Color Lighten(Color c, float amount) => Color.FromArgb(
        c.A,
        (int)Math.Clamp(c.R + (255 - c.R) * amount, 0, 255),
        (int)Math.Clamp(c.G + (255 - c.G) * amount, 0, 255),
        (int)Math.Clamp(c.B + (255 - c.B) * amount, 0, 255));

    private static Color Darken(Color c, float amount) => Color.FromArgb(
        c.A,
        (int)Math.Clamp(c.R * (1f - amount), 0, 255),
        (int)Math.Clamp(c.G * (1f - amount), 0, 255),
        (int)Math.Clamp(c.B * (1f - amount), 0, 255));

    public static Icon CreateIcon(int size = 32, Color? accent = null, TrayIconStyle style = TrayIconStyle.Classic)
    {
        using var bitmap = CreateBitmap(size, accent, style);
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}