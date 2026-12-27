using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SteamRelink;

/// <summary>Clickable preview card for choosing one of the three overlay icon styles.</summary>
internal sealed class OverlayStyleOption : Control
{
    private static readonly Color BgDark = Color.FromArgb(27, 40, 56);
    private static readonly Color BgIdle = Color.FromArgb(31, 46, 64);
    private static readonly Color BgHover = Color.FromArgb(37, 61, 82);
    private static readonly Color BgSelected = Color.FromArgb(42, 71, 94);
    private static readonly Color BorderIdle = Color.FromArgb(48, 72, 94);
    private static readonly Color BorderHover = Color.FromArgb(74, 112, 140);
    private static readonly Color Accent = Color.FromArgb(102, 192, 244);
    private static readonly Color TextMain = Color.FromArgb(199, 213, 224);
    private static readonly Color AccentInk = Color.FromArgb(11, 18, 25);

    private readonly Font _font = new("Microsoft YaHei UI", 8.5f);
    private readonly Font _fontBold = new("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
    private bool _selected;
    private bool _hover;

    public OverlayStyleOption(OverlayIconStyle style, string label)
    {
        Style = style;
        Text = label;
        SetStyle(ControlStyles.UserPaint
                 | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        BackColor = BgDark;
        ForeColor = TextMain;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public OverlayIconStyle Style { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (Enabled && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            OnClick(EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(BackColor);

        float scale = Height / 70f;
        float borderWidth = (_selected ? 2f : 1f) * Math.Max(1f, scale);
        var card = new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f);

        using (var path = RoundedRectangle(card, 8f * scale))
        using (var fill = new SolidBrush(_selected ? BgSelected : _hover ? BgHover : BgIdle))
        {
            g.FillPath(fill, path);
            using var border = new Pen(_selected ? Accent : _hover ? BorderHover : BorderIdle, borderWidth);
            g.DrawPath(border, path);
        }

        if (_selected)
        {
            float badge = 15f * scale;
            float bx = Width - badge - 6f * scale;
            float by = 6f * scale;
            using (var badgeBrush = new SolidBrush(Accent))
                g.FillEllipse(badgeBrush, bx, by, badge, badge);
            using var checkPen = new Pen(AccentInk, 1.8f * scale)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(checkPen, new[]
            {
                new PointF(bx + badge * 0.26f, by + badge * 0.52f),
                new PointF(bx + badge * 0.44f, by + badge * 0.70f),
                new PointF(bx + badge * 0.76f, by + badge * 0.34f),
            });
        }

        // Miniature overlay button preview: dark rounded pill with border and the chosen monochrome icon.
        float btnW = 54f * scale;
        float btnH = 30f * scale;
        float btnX = (Width - btnW) / 2f;
        float btnY = 10f * scale;
        var btnRect = new RectangleF(btnX, btnY, btnW, btnH);
        using (var btnPath = RoundedRectangle(btnRect, 7f * scale))
        using (var btnFill = new LinearGradientBrush(
                   new PointF(btnRect.Left, btnRect.Top), new PointF(btnRect.Left, btnRect.Bottom),
                   Color.FromArgb(31, 48, 68), Color.FromArgb(20, 31, 45)))
        {
            g.FillPath(btnFill, btnPath);
            using var btnBorder = new Pen(Color.FromArgb(140, Accent), 1.1f * scale);
            g.DrawPath(btnBorder, btnPath);
        }

        float iconPx = 17f * scale;
        var iconRect = new RectangleF(
            btnX + (btnW - iconPx) / 2f,
            btnY + (btnH - iconPx) / 2f,
            iconPx,
            iconPx);
        OverlayIconFactory.Draw(g, Style, iconRect, Accent);

        using var brush = new SolidBrush(_selected ? Color.White : TextMain);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
        };
        var labelRect = new RectangleF(4f, Height * 0.65f, Width - 8f, Height * 0.31f);
        g.DrawString(Text, _selected ? _fontBold : _font, brush, labelRect, format);
    }

    private static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        var arc = new RectangleF(rect.Location, new SizeF(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}