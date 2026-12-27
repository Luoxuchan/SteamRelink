using System.Drawing.Drawing2D;

namespace SteamRelink;

/// <summary>Slim dark vertical scrollbar used by the settings window.</summary>
internal sealed class ScrollBarControl : Control
{
    private static readonly Color TrackColor = Color.FromArgb(34, 52, 70);
    private static readonly Color ThumbColor = Color.FromArgb(82, 124, 152);
    private static readonly Color ThumbHoverColor = Color.FromArgb(132, 206, 248);
    private static readonly Color ThumbActiveColor = Color.FromArgb(102, 192, 244);

    private int _maxScroll;
    private float _viewportRatio = 1f;
    private double _fraction;
    private bool _hover;
    private bool _dragging;
    private float _dragStartY;
    private double _dragStartFraction;

    public event Action<double>? ScrollRequested;

    public ScrollBarControl()
    {
        SetStyle(ControlStyles.UserPaint
                 | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(27, 40, 56);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    public void UpdateMetrics(int viewportHeight, int contentHeight, double fraction)
    {
        _maxScroll = Math.Max(0, contentHeight - viewportHeight);
        _viewportRatio = contentHeight > 0 ? Math.Clamp((float)viewportHeight / contentHeight, 0f, 1f) : 1f;
        _fraction = Math.Clamp(fraction, 0.0, 1.0);
        Invalidate();
    }

    private (float ThumbY, float ThumbH, float TrackTop, float TrackH, float TrackW) GetGeometry()
    {
        float scale = Height / 480f;
        if (scale <= 0f)
            scale = 1f;
        float trackTop = Math.Max(2f, 4f * scale);
        float trackH = Math.Max(8f, Height - trackTop * 2f);
        float trackW = Math.Max(4f, Width * 0.44f);
        float minThumb = 38f * scale;
        float thumbH = Math.Clamp(trackH * _viewportRatio, Math.Min(minThumb, trackH), trackH);
        float travel = Math.Max(0f, trackH - thumbH);
        float thumbY = trackTop + travel * (float)_fraction;
        return (thumbY, thumbH, trackTop, trackH, trackW);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        if (_maxScroll <= 0)
            return;

        var geo = GetGeometry();
        float x = (Width - geo.TrackW) / 2f;
        float radius = geo.TrackW / 2f;

        using (var trackPath = RoundedRect(new RectangleF(x, geo.TrackTop, geo.TrackW, geo.TrackH), radius))
        using (var trackBrush = new SolidBrush(TrackColor))
            g.FillPath(trackBrush, trackPath);

        var thumbColor = _dragging ? ThumbActiveColor : _hover ? ThumbHoverColor : ThumbColor;
        using (var thumbPath = RoundedRect(new RectangleF(x, geo.ThumbY, geo.TrackW, geo.ThumbH), radius))
        using (var thumbBrush = new SolidBrush(thumbColor))
            g.FillPath(thumbBrush, thumbPath);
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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maxScroll <= 0)
            return;

        var geo = GetGeometry();
        var thumbRect = new RectangleF(0, geo.ThumbY, Width, geo.ThumbH);
        if (!thumbRect.Contains(e.Location))
        {
            var travel = geo.TrackH - geo.ThumbH;
            if (travel > 0f)
            {
                var targetY = e.Y - geo.ThumbH / 2f;
                _fraction = Math.Clamp((targetY - geo.TrackTop) / travel, 0f, 1f);
                ScrollRequested?.Invoke(_fraction);
            }
        }

        _dragging = true;
        _dragStartY = e.Y;
        _dragStartFraction = _fraction;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
            return;
        var geo = GetGeometry();
        var travel = geo.TrackH - geo.ThumbH;
        if (travel <= 0f)
            return;
        var next = Math.Clamp(_dragStartFraction + (e.Y - _dragStartY) / travel, 0.0, 1.0);
        if (Math.Abs(next - _fraction) < 0.0001)
            return;
        _fraction = next;
        ScrollRequested?.Invoke(_fraction);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging)
            return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        var arc = new RectangleF(rect.Location, new SizeF(d, d));
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - d;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - d;
        path.AddArc(arc, 0, 90);
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}