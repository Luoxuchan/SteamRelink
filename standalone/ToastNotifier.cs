using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SteamRelink;

/// <summary>
/// Custom in-process toast notifications that draw SteamRelink's own icon (the user's currently
/// selected tray icon style, e.g. the yagi antenna) instead of relying on Windows' cached exe icon.
/// Also works while the tray icon is hidden. Never activates or steals focus from games / Steam.
/// </summary>
internal static class ToastNotifier
{
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopMost = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    private static readonly object Gate = new();
    private static readonly List<ToastForm> Active = new();

    public static void Show(string title, string message, TrayIconStyle style, Color barColor)
    {
        try
        {
            var form = new ToastForm(title, message, style, barColor);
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
                form.Location = new Point(x, y);
                if (form.IsHandleCreated)
                {
                    // WinForms non-activated Show can drop WS_EX_TOPMOST; re-assert explicit topmost
                    // placement with SWP_NOACTIVATE so the card sits above ordinary app windows.
                    SetWindowPos(form.Handle, HwndTopMost, x, y, size.Width, size.Height,
                        SwpNoActivate | SwpShowWindow);
                }
                bottomOffset += size.Height + 10;
            }
        }
    }

    private sealed class ToastForm : Form
    {
        private static int _seq;
        private const int LogicalWidth = 374;
        private const int LogicalHeight = 104;

        private readonly Bitmap _icon;
        private readonly string _title;
        private readonly string _message;
        private readonly Color _barColor;
        private readonly System.Windows.Forms.Timer _lifeTimer;
        private bool _hoverClose;
        private bool _paused;

        public long ShowSequence { get; } = ++_seq;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExToolWindow | WsExNoActivate;
                return cp;
            }
        }

        public ToastForm(string title, string message, TrayIconStyle style, Color barColor)
        {
            _title = string.IsNullOrWhiteSpace(title) ? "SteamRelink" : title.Trim();
            _message = message?.Trim() ?? string.Empty;
            _barColor = barColor;

            var accent = style switch
            {
                TrayIconStyle.Neon => Color.FromArgb(255, 102, 192, 244),
                TrayIconStyle.Signal => Color.FromArgb(255, 102, 214, 170),
                _ => IconFactory.SteamBlue,
            };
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

            _lifeTimer = new System.Windows.Forms.Timer { Interval = 5200 };
            _lifeTimer.Tick += (_, _) => { if (!_paused) Close(); };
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyRoundedRegion();
            // Ensure topmost z-order right as we become visible.
            SetWindowPos(Handle, HwndTopMost, Left, Top, Width, Height, SwpNoActivate | SwpShowWindow);
            _lifeTimer.Start();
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
                using var borderPen = new Pen(Color.FromArgb(255, 66, 84, 106), 1.1f);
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

            using (var titleBrush = new SolidBrush(Color.FromArgb(255, 236, 244, 252)))
            using (var bodyBrush = new SolidBrush(Color.FromArgb(255, 186, 203, 222)))
            {
                var titleRect = new RectangleF(textX, 14 * s, textW, 23 * s);
                using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(_title, titleFont, titleBrush, titleRect, fmt);

                if (_message.Length > 0)
                {
                    var bodyRect = new RectangleF(textX, 39 * s, textW, 50 * s);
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
            if (!_lifeTimer.Enabled)
                _lifeTimer.Start();
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _lifeTimer.Dispose();
                _icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
