using System.Drawing.Drawing2D;

namespace SteamRelink;

/// <summary>Inline SVG markup and GDI+ preview drawing for the three in-Steam overlay icon styles.</summary>
internal static class OverlayIconFactory
{
    public const string YagiSvg = """
<svg class="ic ic-yagi" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
  <path d="M3.2 12h17.6"/>
  <path d="M6.7 5.3v13.4" stroke-width="2"/>
  <path d="M11 7.2v9.6" stroke-width="2.6"/>
  <path d="M15.2 8.8v6.4"/>
  <path d="M18.5 10v4"/>
</svg>
""";

    public const string LightningSvg = """
<svg class="ic ic-lightning" viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.1" stroke-linejoin="round" aria-hidden="true">
  <path d="M14.2 2.9 6.1 13.2h5.2L9.3 21.1 17.9 10.3h-5.5z"/>
</svg>
""";

    public const string RefreshSvg = """
<svg class="ic ic-refresh" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
  <path d="M3.5 12a8.5 8.5 0 0 1 14.4-6.1l2.6 2.5"/>
  <path d="M20.5 3.8v4.6h-4.6"/>
  <path d="M20.5 12a8.5 8.5 0 0 1-14.4 6.1l-2.6-2.5"/>
  <path d="M3.5 20.2v-4.6h4.6"/>
</svg>
""";

    public static string CssKey(OverlayIconStyle style) => style switch
    {
        OverlayIconStyle.Lightning => "lightning",
        OverlayIconStyle.Refresh => "refresh",
        _ => "yagi",
    };

    public static string AllSvgMarkup => YagiSvg + LightningSvg + RefreshSvg;

    public static void Draw(Graphics g, OverlayIconStyle style, RectangleF bounds, Color color)
    {
        if (bounds.Width <= 0f || bounds.Height <= 0f)
            return;

        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(bounds.X, bounds.Y);
            var s = bounds.Width / 24f;
            g.ScaleTransform(s, s);

            switch (style)
            {
                case OverlayIconStyle.Lightning:
                    DrawLightning(g, color);
                    break;
                case OverlayIconStyle.Refresh:
                    DrawRefresh(g, color);
                    break;
                default:
                    DrawYagi(g, color);
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void DrawYagi(Graphics g, Color color)
    {
        using var thin = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var medium = new Pen(color, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var thick = new Pen(color, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        g.DrawLine(thin, 3.2f, 12f, 20.8f, 12f);       // boom
        g.DrawLine(medium, 6.7f, 5.3f, 6.7f, 18.7f);   // reflector
        g.DrawLine(thick, 11f, 7.2f, 11f, 16.8f);      // driven element
        g.DrawLine(thin, 15.2f, 8.8f, 15.2f, 15.2f);   // director 1
        g.DrawLine(thin, 18.5f, 10f, 18.5f, 14f);      // director 2
    }

    private static void DrawLightning(Graphics g, Color color)
    {
        var bolt = new[]
        {
            new PointF(14.2f, 2.9f),
            new PointF(6.1f, 13.2f),
            new PointF(11.3f, 13.2f),
            new PointF(9.3f, 21.1f),
            new PointF(17.9f, 10.3f),
            new PointF(12.4f, 10.3f),
        };
        using var fill = new SolidBrush(color);
        g.FillPolygon(fill, bolt);
        using var edge = new Pen(color, 0.85f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(edge, bolt);
    }

    private static void DrawRefresh(Graphics g, Color color)
    {
        using var pen = new Pen(color, 1.9f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        var circle = new RectangleF(3.5f, 3.5f, 17f, 17f);
        g.DrawArc(pen, circle, 180f, 134f);
        g.DrawLines(pen, new[]
        {
            new PointF(20.5f, 3.8f),
            new PointF(20.5f, 8.4f),
            new PointF(15.9f, 8.4f),
        });

        g.DrawArc(pen, circle, 0f, 134f);
        g.DrawLines(pen, new[]
        {
            new PointF(3.5f, 20.2f),
            new PointF(3.5f, 15.6f),
            new PointF(8.1f, 15.6f),
        });
    }
}