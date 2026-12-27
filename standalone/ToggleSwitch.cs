using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace SteamRelink;

/// <summary>Minimal flat toggle switch used by the settings window.</summary>
internal sealed class ToggleSwitch : Control
{
    private bool _checked;
    private Color _accentColor = Color.FromArgb(102, 192, 244);

    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint
                 | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        Size = new Size(48, 24);
        BackColor = Color.FromArgb(27, 40, 56);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;
            _checked = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor
    {
        get => _accentColor;
        set { _accentColor = value; Invalidate(); }
    }

    public void SetCheckedSilently(bool value)
    {
        _checked = value;
        Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Toggle();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Toggle();
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    private void Toggle()
    {
        if (!Enabled)
            return;
        _checked = !_checked;
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        var track = new RectangleF(1, 2, Width - 2, Height - 4);
        float radius = track.Height / 2f;

        Color trackColor;
        if (!Enabled)
            trackColor = _checked ? Color.FromArgb(60, 92, 112) : Color.FromArgb(38, 51, 64);
        else
            trackColor = _checked ? _accentColor : Color.FromArgb(63, 82, 100);

        using (var path = RoundedRectangle(track, radius))
        using (var brush = new SolidBrush(trackColor))
            g.FillPath(brush, path);

        if (Focused && Enabled)
        {
            using var focusPath = RoundedRectangle(new RectangleF(0, 1, Width - 1, Height - 2), radius + 1);
            using var focusPen = new Pen(Color.FromArgb(150, _accentColor), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(focusPen, focusPath);
        }

        float knobSize = track.Height - 4;
        float knobX = _checked ? Width - knobSize - 5 : 5;
        float knobY = track.Top + 2;
        var knobRect = new RectangleF(knobX, knobY, knobSize, knobSize);
        using (var knobBrush = new SolidBrush(Enabled ? Color.FromArgb(245, 249, 252) : Color.FromArgb(150, 160, 170)))
            g.FillEllipse(knobBrush, knobRect);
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