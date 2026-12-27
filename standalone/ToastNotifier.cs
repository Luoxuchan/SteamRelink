using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SteamRelink;

/// <summary>
/// Custom in-process toast notifications that draw SteamRelink's own icon (the user's currently
/// selected tray icon style, e.g. the yagi antenna) instead of relying on Windows' cached exe icon.
/// Supports smooth fade-in / fade-out, optional click-to-open action and accent theming.
/// Works even while the tray icon is hidden, and never steals focus from games / Steam.
/// </summary>
internal static class ToastNotifier
{
    private static readonly object Gate = new();
    private static readonly List<ToastForm> Active = new();

    public static void Show(string title, string message, TrayIconStyle style, Color barColor,
        Action? onClick = null, Color? iconAccent = null)
    {
        try
        {
            var form = new ToastForm(title, message, style, barColor, onClick, iconAccent);
            lock (Gate)
                Active.Add(form);
            form.FormClosed += (_, _) =>
            {
                lock (Gate)
                    Active.Remove(form);
                RepositionAll();
            };
            form.Show();
            RepositionAll();
        }
        catch (Exception ex)
        {
            AppLog.Warn("显示自绘通知失败：" + ex.Message);
        }
    }

    private static void RepositionAll()
    {
        List<ToastForm> snapshot;
        lock (Gate)
            snapshot = Active.Where(f => !f.IsDisposed).ToList();

        foreach (var screenGroup in snapshot.GroupBy(f => Screen.FromControl(f).DeviceName))
        {
            var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == screenGroup.Key) ?? Screen.PrimaryScreen;
            var area = screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            int bottomOffset = 14;
            foreach (var form in screenGroup.OrderByDescending(f => f.ShowSequence))
            {
                var size = form.Size;
                int x = area.Right - size.Width - 14;
                int y = area.Bottom - size.Height - bottomOffset;
                form.SetTargetPosition(x, y);
                bottomOffset += size.Height + 10;
            }
        }
    }

    private sealed class ToastForm : Form
    {
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExLayered = 0x00080000;
        private const int LwaAlpha = 0x00000002;

        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;

        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTopMost = new(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, IntPtr crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private enum Phase { FadingIn, Holding, FadingOut }

        private static int _seq;
        private const int LogicalWidth = 374;
        private const int LogicalHeight = 104;
        private const float FadeInDurationMs = 260f;
        private const float FadeOutDurationMs = 360f;
        private const float HoldDurationMs = 5200f;

        private readonly Bitmap _icon;
        private readonly string _title;
        private readonly string _message;
        private readonly Color _barColor;
        private readonly Action? _onClick;
        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly Stopwatch _clock = new();

        private Phase _phase = Phase.FadingIn;
        private float _fadeInMs;
        private float _holdMs;
        private float _fadeOutMs;
        private bool _hoverClose;
        private bool _paused;
        private bool _placedOnce;
        private int _targetX;
        private int _targetY;
        private bool _closing;

        public long ShowSequence { get; } = ++_seq;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExLayered;
                return cp;
            }
        }

        public ToastForm(string title, string message, TrayIconStyle style, Color barColor,
            Action? onClick, Color? iconAccent)
        {
            _title = string.IsNullOrWhiteSpace(title) ? "SteamRelink" : title.Trim();
            _message = message?.Trim() ?? string.Empty;
            _barColor = barColor;
            _onClick = onClick;

            var accent = iconAccent ?? (style switch
            {
                TrayIconStyle.Neon => Color.FromArgb(255, 102, 192, 244),
                TrayIconStyle.Signal => Color.FromArgb(255, 102, 214, 170),
                _ => IconFactory.SteamBlue,
            });
            _icon = IconFactory.CreateBitmap(96, accent, style);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(23, 30, 41);
            ForeColor = Color.FromArgb(236, 244, 252);
            DoubleBuffered = true;

            float scale = GetInitialScale();
            Size = new Size((int)Math.Round(LogicalWidth * scale), (int)Math.Round(LogicalHeight * scale));

            _animTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _animTimer.Tick += OnAnimTick;
        }

        private static float GetInitialScale()
        {
            try
            {
                var dpi = GetDpiForSystem();
                if (dpi >= 96)
                    return Math.Clamp(dpi / 96f, 1f, 2.5f);
            }
            catch
            {
                // Fall back to 100%.
            }
            return 1f;
        }

        public void SetTargetPosition(int x, int y)
        {
            _targetX = x;
            _targetY = y;
            if (!_placedOnce && IsHandleCreated)
            {
                _placedOnce = true;
                MoveToNative(x, y);
            }
        }

        private void MoveToNative(int x, int y)
        {
            if (IsHandleCreated && !_closing)
                SetWindowPos(Handle, HwndTopMost, x, y, 0, 0, SwpNoActivate | SwpNoSize | SwpShowWindow);
        }

        private void AssertTopmost()
        {
            if (IsHandleCreated && !_closing)
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize);
        }

        private void ApplyAlpha(float alpha)
        {
            if (!IsHandleCreated)
                return;
            byte b = (byte)Math.Round(Math.Clamp(alpha, 0f, 1f) * 255f);
            SetLayeredWindowAttributes(Handle, IntPtr.Zero, b, LwaAlpha);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyRoundedRegion();
            ApplyAlpha(0f);
            AssertTopmost();
            _clock.Restart();
            _animTimer.Start();
        }

        private void BeginFadeOut()
        {
            if (_closing || _phase == Phase.FadingOut)
                return;
            _closing = true;
            _phase = Phase.FadingOut;
            _fadeOutMs = 0f;
            _paused = false;
            Cursor = Cursors.Default;
            if (!_animTimer.Enabled)
            {
                _clock.Restart();
                _animTimer.Start();
            }
        }

        private void OnAnimTick(object? sender, EventArgs e)
        {
            if (IsDisposed)
            {
                _animTimer.Stop();
                return;
            }
            float dt = (float)Math.Clamp(_clock.Elapsed.TotalMilliseconds, 1, 100);
            _clock.Restart();

            // Smooth position glide when the stack re-flows after another toast closes.
            if (_placedOnce)
            {
                int cx = Left, cy = Top;
                if (Math.Abs(_targetX - cx) > 1 || Math.Abs(_targetY - cy) > 1)
                {
                    float k = 1f - (float)Math.Exp(-dt / 42.0);
                    int nx = (int)Math.Round(cx + (_targetX - cx) * k);
                    int ny = (int)Math.Round(cy + (_targetY - cy) * k);
                    MoveToNative(nx, ny);
                }
            }

            switch (_phase)
            {
                case Phase.FadingIn:
                    _fadeInMs += dt;
                    float ti = Math.Clamp(_fadeInMs / FadeInDurationMs, 0f, 1f);
                    float si = ti * ti * (3f - 2f * ti);
                    ApplyAlpha(si);
                    if (ti >= 1f)
                    {
                        ApplyAlpha(1f);
                        AssertTopmost();
                        _phase = Phase.Holding;
                    }
                    break;

                case Phase.Holding:
                    if (!_paused)
                        _holdMs += dt;
                    if (_holdMs >= HoldDurationMs)
                        BeginFadeOut();
                    break;

                case Phase.FadingOut:
                    _fadeOutMs += dt;
                    float to = Math.Clamp(_fadeOutMs / FadeOutDurationMs, 0f, 1f);
                    float so = to * to * (3f - 2f * to);
                    ApplyAlpha(1f - so);
                    if (to >= 1f)
                    {
                        _animTimer.Stop();
                        _closing = true;
                        try { Close(); } catch { }
                    }
                    break;
            }
        }

        private void ApplyRoundedRegion()
        {
            var rect = new Rectangle(0, 0, Width, Height);
            int r = Math.Max(8, (int)(Width * 13.0 / LogicalWidth));
            using var path = CreateRoundRectF(rect, r);
            Region = new Region(path);
        }

        private static GraphicsPath CreateRoundRectF(RectangleF rect, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0 || d > rect.Width || d > rect.Height)
            {
                p.AddRectangle(rect);
                return p;
            }
            p.AddArc(rect.X, rect.Y, d, d, 180, 90);
            p.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            p.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            p.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private Rectangle CloseRect()
        {
            float s = Width / (float)LogicalWidth;
            int size = Math.Max(18, (int)(24 * s));
            return new Rectangle(Width - size - (int)(8 * s), (int)(7 * s), size, size);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmMouseActivate)
            {
                m.Result = (IntPtr)MaNoActivate;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Entire card background painted in OnPaint.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            float s = Width / (float)LogicalWidth;
            var full = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = CreateRoundRectF(full, (float)(13 * s)))
            using (var bgBrush = new SolidBrush(Color.FromArgb(255, 23, 30, 41)))
            {
                g.FillPath(bgBrush, path);
                using var barBrush = new SolidBrush(_barColor);
                g.FillRectangle(barBrush, 0, 0, Math.Max(3f, 4f * s), Height);
                var borderColor = Color.FromArgb(255,
                    (int)Math.Round(66 + (_barColor.R - 66) * 0.24),
                    (int)Math.Round(84 + (_barColor.G - 84) * 0.24),
                    (int)Math.Round(106 + (_barColor.B - 106) * 0.24));
                using var borderPen = new Pen(borderColor, 1.1f);
                g.DrawPath(borderPen, path);
            }

            int iconSize = (int)Math.Round(48 * s);
            int iconY = (Height - iconSize) / 2 + (int)(2 * s);
            g.DrawImage(_icon, new Rectangle((int)Math.Round(18 * s), iconY, iconSize, iconSize));

            using var titleFont = new Font("Microsoft YaHei UI", 10.2f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            using var bodyFont = new Font("Microsoft YaHei UI", 12.6f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            using var closeFont = new Font("Segoe UI", 14f * s, FontStyle.Regular, GraphicsUnit.Pixel);

            float textX = (int)Math.Round(80 * s);
            float textW = Width - textX - (int)Math.Round(34 * s);

            var titleColor = _barColor.R > 200 && _barColor.G > 160 && _barColor.B < 120
                ? Color.FromArgb(255, 250, 226, 138)  // warm yellow title for yellow-themed cards
                : Color.FromArgb(255, 236, 244, 252);
            using (var titleBrush = new SolidBrush(titleColor))
            using (var bodyBrush = new SolidBrush(Color.FromArgb(255, 186, 203, 222)))
            {
                var titleRect = new RectangleF(textX, 14 * s, textW, 23 * s);
                using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(_title, titleFont, titleBrush, titleRect, fmt);

                if (_message.Length > 0)
                {
                    var bodyRect = new RectangleF(textX, 39 * s, textW, 52 * s);
                    using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(_message, bodyFont, bodyBrush, bodyRect, fmt);
                }
            }

            var closeRect = CloseRect();
            using (var closeBrush = new SolidBrush(_hoverClose ? Color.White : Color.FromArgb(255, 134, 148, 166)))
            {
                using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("×", closeFont, closeBrush, new RectangleF(closeRect.X, closeRect.Y - 1 * s, closeRect.Width, closeRect.Height), fmt);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hover = CloseRect().Contains(e.Location);
            if (hover != _hoverClose)
            {
                _hoverClose = hover;
                Invalidate();
            }
            Cursor = hover ? Cursors.Default : (_onClick != null ? Cursors.Hand : Cursors.Default);
            _paused = true;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _paused = true;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _paused = false;
            _hoverClose = false;
            Cursor = _onClick != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (CloseRect().Contains(e.Location))
            {
                BeginFadeOut();
                return;
            }
            if (_onClick != null && !_closing)
            {
                try { _onClick(); } catch (Exception ex) { AppLog.Warn("通知点击回调异常：" + ex.Message); }
            }
            BeginFadeOut();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _closing = true;
                _animTimer.Stop();
                _animTimer.Dispose();
                _clock.Stop();
                _icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
