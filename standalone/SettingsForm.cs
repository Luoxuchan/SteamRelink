using System.Diagnostics;

namespace SteamRelink;

internal sealed class SettingsForm : Form, IMessageFilter
{
    private const int HeaderHeight = 56;
    private const int FooterHeight = 56;
    private const int BodyTop = HeaderHeight;
    private const int ContentHeight = 812;
    private const int WmMouseWheel = 0x020A;

    private static readonly Color BgDark = Color.FromArgb(27, 40, 56);       // #1b2838
    private static readonly Color BgHeader = Color.FromArgb(23, 26, 33);     // #171a21
    private static readonly Color BgSeparator = Color.FromArgb(43, 66, 87);  // #2b4257
    private static readonly Color BtnSecondary = Color.FromArgb(42, 71, 94); // #2a475e
    private static readonly Color BtnHover = Color.FromArgb(53, 97, 127);
    private static readonly Color TextMain = Color.FromArgb(199, 213, 224);  // #c7d5e0
    private static readonly Color TextDim = Color.FromArgb(143, 152, 160);   // #8f98a0
    private static readonly Color Accent = Color.FromArgb(102, 192, 244);    // #66c0f4
    private static readonly Color AccentInk = Color.FromArgb(11, 18, 25);
    private static readonly Color Green = Color.FromArgb(161, 205, 68);
    private static readonly Color Amber = Color.FromArgb(229, 165, 10);

    private readonly AppSettings _settings;
    private readonly Action _onChanged;
    private readonly Dictionary<Control, Rectangle> _logicalBounds = new();
    private readonly Size _baseClientSize = new(500, 600);

    private readonly BufferedPanel _viewport = new();
    private readonly BufferedPanel _content = new();
    private readonly ScrollBarControl _scrollBar = new();
    private double _scrollFraction;
    private bool _messageFilterRegistered;
    private readonly Bitmap _iconBitmap;
    private readonly Font _pillFont = new("Microsoft YaHei UI", 8.5f);
    private readonly Font _pillFontBold = new("Microsoft YaHei UI", 8.5f, FontStyle.Bold);

    private bool _syncing;
    private bool _allowClose;
    private float _currentScale;

    private readonly ToggleSwitch _tgAutoStart = new();
    private readonly ToggleSwitch _tgAutoReconnect = new();
    private readonly ToggleSwitch _tgHideTray = new();
    private readonly ToggleSwitch _tgNotifyMaster = new();
    private readonly List<(ToggleSwitch Toggle, Label Label)> _subNotifyRows = new();
    private readonly List<Button> _periodButtons = new();
    private readonly List<Button> _mainOverlayButtons = new();
    private readonly List<Button> _friendsOverlayButtons = new();
    private readonly List<IconStyleOption> _iconStyleOptions = new();
    private Label _lblHideTrayTitle = null!;
    private Label _lblHideTrayHint = null!;
    private readonly Label _lblIntegration = new();
    private readonly Button _btnIntegrationApply = new();
    private readonly Button _btnIntegrationRevert = new();

    public SettingsForm(AppSettings settings, Action onChanged)
    {
        _settings = settings;
        _onChanged = onChanged;
        _iconBitmap = IconFactory.CreateBitmap(32, IconFactory.SteamBlue, TrayIconStyle.Classic);

        Text = "SteamRelink 设置 · 构建版本 " + BuildInfo.BuildNumber;
        Icon = IconFactory.CreateIcon(32, IconFactory.SteamBlue, TrayIconStyle.Classic);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = _baseClientSize;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgDark;
        ForeColor = TextMain;
        Font = new Font("Microsoft YaHei UI", 9f);
        DoubleBuffered = true;

        BuildUi();
        LoadUiFromSettings();
        RecordLogicalLayout();
        ApplyDpiScale(DeviceDpi / 96f);
        RefreshScrollLayout();

        Shown += (_, _) =>
        {
            RefreshIntegrationStatus();
            RefreshScrollLayout();
            Activate();
        };
    }

    // ---------- UI construction ----------

    private void BuildUi()
    {
        SuspendLayout();

        // ---- fixed header ----
        var header = new Panel { Location = new Point(0, 0), Size = new Size(500, HeaderHeight), BackColor = BgHeader };
        var iconBox = new PictureBox
        {
            Location = new Point(18, 12),
            Size = new Size(32, 32),
            BackColor = Color.Transparent,
            Image = _iconBitmap,
            TabStop = false,
        };
        var lblTitle = new Label
        {
            AutoSize = true,
            Location = new Point(60, 9),
            Font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold),
            ForeColor = Color.White,
            Text = "SteamRelink 设置",
        };
        var lblSubtitle = new Label
        {
            AutoSize = true,
            Location = new Point(62, 34),
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = TextDim,
            Text = "无主界面托盘常驻 · 圆形图标 · Steam 内悬浮窗",
        };
        header.Controls.AddRange(new Control[] { iconBox, lblTitle, lblSubtitle });
        Controls.Add(header);

        // ---- scrollable body ----
        // Keep the viewport / content narrower than the form so the slim scrollbar sits in
        // its own strip on the right and always receives mouse input.
        var bodyWidth = _baseClientSize.Width - 14;
        _viewport.Location = new Point(0, HeaderHeight);
        _viewport.Size = new Size(bodyWidth, _baseClientSize.Height - HeaderHeight - FooterHeight);
        _viewport.BackColor = BgDark;
        _viewport.TabStop = false;
        _content.Location = new Point(0, 0);
        _content.Size = new Size(bodyWidth, ContentHeight);
        _content.BackColor = BgDark;
        _viewport.Controls.Add(_content);
        Controls.Add(_viewport);

        int Y(int y) => y - BodyTop;
        void AddBody(Control control) => _content.Controls.Add(control);

        // ---- 常规 ----
        AddBody(CreateSectionLabel("常规", 64));

        AddRowLabel("开机启动", 82);
        AddSubLabel("登录 Windows 后自动在后台运行 SteamRelink（无主界面）", 100);
        StyleToggle(_tgAutoStart, 432, Y(85));
        _tgAutoStart.CheckedChanged += OnAutoStartChanged;
        AddBody(_tgAutoStart);

        AddRowLabel("自动回连", 128);
        AddSubLabel("断联后立即尝试一次；失败后按周期自动重试", 146);
        StyleToggle(_tgAutoReconnect, 432, Y(131));
        _tgAutoReconnect.CheckedChanged += OnAutoReconnectChanged;
        AddBody(_tgAutoReconnect);

        AddRowLabel("重试周期", 176);
        var periodLabels = new[] { "15 秒", "30 秒", "1 分钟", "2 分钟", "5 分钟" };
        var periods = AppSettings.PeriodOptions;
        for (var i = 0; i < periods.Count; i++)
        {
            var button = CreatePill(periodLabels[i], new Point(164 + i * 64, Y(170)), new Size(58, 28));
            button.Tag = periods[i];
            button.Click += OnPeriodClick;
            _periodButtons.Add(button);
            AddBody(button);
        }

        AddBody(CreateSeparator(212));

        // ---- Steam 内悬浮窗（主界面 / 好友界面 两列独立设置） ----
        AddBody(CreateSectionLabel("Steam 内悬浮窗", 222));

        AddOverlayColumnHeader("Steam 主界面", 22, 245);
        AddOverlayColumnHeader("好友界面", 248, 245);
        var overlayOrder = new (string Label, OverlayDisplayMode Mode)[]
        {
            ("永不显示", OverlayDisplayMode.Never),
            ("断联时显示", OverlayDisplayMode.WhenDisconnected),
            ("常驻显示", OverlayDisplayMode.Always),
        };
        for (var i = 0; i < overlayOrder.Length; i++)
        {
            var rowY = Y(267 + i * 32);
            var mainButton = CreatePill(overlayOrder[i].Label, new Point(22, rowY), new Size(108, 28));
            mainButton.Tag = overlayOrder[i].Mode;
            mainButton.Click += OnMainOverlayModeClick;
            _mainOverlayButtons.Add(mainButton);
            AddBody(mainButton);

            var friendsButton = CreatePill(overlayOrder[i].Label, new Point(248, rowY), new Size(108, 28));
            friendsButton.Tag = overlayOrder[i].Mode;
            friendsButton.Click += OnFriendsOverlayModeClick;
            _friendsOverlayButtons.Add(friendsButton);
            AddBody(friendsButton);
        }

        AddHint("主界面与好友界面可分别设置；点击即保存并生效。", 371);

        _lblHideTrayTitle = AddRowLabel("隐藏托盘图标", 395);
        _lblHideTrayHint = AddSubLabel("开启后隐藏托盘图标；仍可通过悬浮窗右键菜单打开设置", 413);
        StyleToggle(_tgHideTray, 432, Y(398));
        _tgHideTray.CheckedChanged += OnHideTrayChanged;
        AddBody(_tgHideTray);
        AddBody(CreateSeparator(439));

        // ---- 托盘图标风格 ----
        AddBody(CreateSectionLabel("托盘图标风格", 447));
        var styleItems = new (TrayIconStyle Style, string Label)[]
        {
            (TrayIconStyle.Classic, "经典"),
            (TrayIconStyle.Mono, "极简徽章"),
            (TrayIconStyle.Neon, "霓虹光环"),
            (TrayIconStyle.Signal, "信号徽章"),
        };
        for (var i = 0; i < styleItems.Length; i++)
        {
            var option = new IconStyleOption(styleItems[i].Style, styleItems[i].Label)
            {
                Location = new Point(22 + i * 116, Y(469)),
                Size = new Size(108, 70),
            };
            option.Click += OnTrayIconStyleClick;
            _iconStyleOptions.Add(option);
            AddBody(option);
        }
        AddHint("圆形 Steam 风格：经典（八木天线）/ 极简（闪电）/ 霓虹（链环）/ 信号（电波）", 545);
        AddBody(CreateSeparator(571));

        // ---- 通知 ----
        AddBody(CreateSectionLabel("通知", 579));

        AddRowLabel("总通知", 601);
        AddSubLabel("关闭后不再弹出任何系统通知（不影响日志与悬浮窗）", 619);
        StyleToggle(_tgNotifyMaster, 432, Y(604));
        _tgNotifyMaster.CheckedChanged += OnNotifyMasterChanged;
        AddBody(_tgNotifyMaster);

        var notifyItems = new (string Title, ToggleSwitch Toggle, Action<bool> Apply)[]
        {
            ("启动通知", new ToggleSwitch(), v => _settings.NotifyOnStartup = v),
            ("断连通知", new ToggleSwitch(), v => _settings.NotifyOnDisconnect = v),
            ("自动重连成功通知", new ToggleSwitch(), v => _settings.NotifyOnAutoReconnectSuccess = v),
            ("自动重连失败尝试通知", new ToggleSwitch(), v => _settings.NotifyOnAutoReconnectFailure = v),
            ("手动重连结果通知", new ToggleSwitch(), v => _settings.NotifyOnManualReconnectResult = v),
        };
        for (var i = 0; i < notifyItems.Length; i++)
        {
            var top = Y(641 + i * 26);
            var label = new Label
            {
                AutoSize = true,
                Location = new Point(34, top + 3),
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 9f),
                Text = notifyItems[i].Title,
            };
            var toggle = notifyItems[i].Toggle;
            StyleToggle(toggle, 432, top + 1);
            var apply = notifyItems[i].Apply;
            toggle.CheckedChanged += (_, _) =>
            {
                if (_syncing)
                    return;
                apply(toggle.Checked);
                Persist();
            };
            _subNotifyRows.Add((toggle, label));
            AddBody(label);
            AddBody(toggle);
        }

        AddBody(CreateSeparator(779));

        // ---- Steam 启动集成 ----
        AddBody(CreateSectionLabel("Steam 启动集成（可选）", 787));
        _lblIntegration.AutoSize = true;
        _lblIntegration.Location = new Point(22, Y(808));
        _lblIntegration.ForeColor = TextDim;
        _lblIntegration.Text = "Steam 启动项带参数：检测中…";
        AddBody(_lblIntegration);

        StyleSmallButton(_btnIntegrationApply, "启用…", new Point(296, Y(802)), new Size(86, 26));
        _btnIntegrationApply.Click += OnIntegrationApplyClick;
        AddBody(_btnIntegrationApply);

        StyleSmallButton(_btnIntegrationRevert, "撤销", new Point(390, Y(802)), new Size(86, 26));
        _btnIntegrationRevert.Click += OnIntegrationRevertClick;
        AddBody(_btnIntegrationRevert);

        AddHint("让 Steam 启动时带上 -cef-enable-debugging（修改启动项与快捷方式）", 832);

        // ---- fixed footer ----
        var footer = new Panel
        {
            Location = new Point(0, _baseClientSize.Height - FooterHeight),
            Size = new Size(_baseClientSize.Width, FooterHeight),
            BackColor = BgHeader,
        };
        footer.Controls.Add(new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(_baseClientSize.Width, 1),
            BackColor = BgSeparator,
        });

        var btnOpenLog = new Button();
        StyleSmallButton(btnOpenLog, "打开运行日志", new Point(22, 12), new Size(118, 32));
        btnOpenLog.Click += OnOpenLogClick;
        footer.Controls.Add(btnOpenLog);

        var lblBuild = new Label
        {
            AutoSize = true,
            Location = new Point(154, 20),
            ForeColor = TextDim,
            Font = new Font("Microsoft YaHei UI", 8f),
            Text = "构建版本 " + BuildInfo.BuildNumber,
        };
        footer.Controls.Add(lblBuild);

        var btnClose = new Button();
        StyleSmallButton(btnClose, "关闭", new Point(398, 12), new Size(80, 32));
        btnClose.BackColor = Accent;
        btnClose.ForeColor = AccentInk;
        btnClose.FlatAppearance.MouseOverBackColor = Color.FromArgb(132, 206, 248);
        btnClose.Click += (_, _) => Close();
        footer.Controls.Add(btnClose);
        Controls.Add(footer);

        // ---- slim scrollbar overlaid at the right edge of the scroll viewport ----
        _scrollBar.Location = new Point(486, HeaderHeight + 4);
        _scrollBar.Size = new Size(10, _viewport.Height - 8);
        _scrollBar.ScrollRequested += ScrollToFraction;
        Controls.Add(_scrollBar);
        _scrollBar.BringToFront();

        ResumeLayout(performLayout: true);
    }

    private Label AddRowLabel(string text, int y)
    {
        var label = new Label
        {
            AutoSize = true,
            Location = new Point(22, y - BodyTop),
            ForeColor = TextMain,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Text = text,
        };
        _content.Controls.Add(label);
        return label;
    }

    private Label AddOverlayColumnHeader(string text, int x, int y)
    {
        var label = new Label
        {
            AutoSize = true,
            Location = new Point(x, y - BodyTop),
            ForeColor = TextMain,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Text = text,
        };
        _content.Controls.Add(label);
        return label;
    }

    private Label AddSubLabel(string text, int y)
    {
        var label = new Label
        {
            AutoSize = true,
            Location = new Point(22, y - BodyTop),
            ForeColor = TextDim,
            Font = new Font("Microsoft YaHei UI", 8f),
            Text = text,
        };
        _content.Controls.Add(label);
        return label;
    }

    private void AddHint(string text, int y) => AddSubLabel(text, y);

    private Label CreateSectionLabel(string text, int y)
    {
        return new Label
        {
            AutoSize = true,
            Location = new Point(22, y - BodyTop),
            ForeColor = TextDim,
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            Text = text,
        };
    }

    private Panel CreateSeparator(int y) => new()
    {
        Location = new Point(22, y - BodyTop),
        Size = new Size(456, 1),
        BackColor = BgSeparator,
    };

    private void StyleToggle(ToggleSwitch toggle, int x, int y)
    {
        toggle.Location = new Point(x, y);
        toggle.Size = new Size(48, 24);
        toggle.BackColor = BgDark;
        toggle.AccentColor = Accent;
    }

    private Button CreatePill(string text, Point location, Size size)
    {
        var button = new Button
        {
            Text = text,
            Location = location,
            Size = size,
            FlatStyle = FlatStyle.Flat,
            BackColor = BtnSecondary,
            ForeColor = TextMain,
            Font = _pillFont,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
            TabStop = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = BtnHover;
        button.FlatAppearance.MouseDownBackColor = BtnHover;
        return button;
    }

    private static void StyleSmallButton(Button button, string text, Point location, Size size)
    {
        button.Text = text;
        button.Location = location;
        button.Size = size;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = BtnSecondary;
        button.ForeColor = TextMain;
        button.Font = new Font("Microsoft YaHei UI", 9f);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
        button.TabStop = false;
    }

    // ---------- DPI scaling (same manual approach as the previous main window) ----------

    private void RecordLogicalLayout()
    {
        _logicalBounds.Clear();

        void Capture(Control control)
        {
            _logicalBounds[control] = control.Bounds;
            foreach (Control child in control.Controls)
                Capture(child);
        }

        foreach (Control child in Controls)
            Capture(child);
    }

    /// <summary>Scales only positions and sizes; font sizes are in points and scale by themselves.</summary>
    private void ApplyDpiScale(float scale)
    {
        if (_logicalBounds.Count == 0)
            return;
        scale = Math.Clamp(scale, 0.5f, 4f);
        if (Math.Abs(scale - _currentScale) < 0.001f)
            return;
        _currentScale = scale;

        SuspendLayout();
        try
        {
            foreach (var pair in _logicalBounds)
            {
                var bounds = pair.Value;
                pair.Key.Bounds = new Rectangle(
                    (int)Math.Round(bounds.X * scale),
                    (int)Math.Round(bounds.Y * scale),
                    (int)Math.Round(bounds.Width * scale),
                    (int)Math.Round(bounds.Height * scale));
            }

            ClientSize = new Size(
                (int)Math.Round(_baseClientSize.Width * scale),
                (int)Math.Round(_baseClientSize.Height * scale));
        }
        finally
        {
            ResumeLayout(performLayout: true);
        }
        RefreshScrollLayout();
    }

    // ---------- scrolling ----------

    private void RefreshScrollLayout()
    {
        if (_viewport.Height <= 0 || _content.Height <= 0)
            return;
        var maxScroll = Math.Max(0, _content.Height - _viewport.Height);
        if (maxScroll <= 0)
            _scrollFraction = 0;
        var offset = (int)Math.Round(_scrollFraction * maxScroll);
        var targetTop = -offset;
        if (_content.Top != targetTop)
            _content.Top = targetTop;
        _scrollBar.UpdateMetrics(_viewport.Height, _content.Height, _scrollFraction);
        _scrollBar.Visible = maxScroll > 0;
    }

    private void ScrollToFraction(double fraction)
    {
        _scrollFraction = Math.Clamp(fraction, 0.0, 1.0);
        RefreshScrollLayout();
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WmMouseWheel || !Visible || IsDisposed)
            return false;
        if (Form.ActiveForm != this || !_scrollBar.Visible)
            return false;
        if (!_viewport.RectangleToScreen(_viewport.ClientRectangle).Contains(Cursor.Position))
            return false;

        var delta = (short)((long)m.WParam >> 16);
        if (delta == 0)
            return false;
        var maxScroll = _content.Height - _viewport.Height;
        if (maxScroll <= 0)
            return false;

        var notches = delta / 120.0;
        var step = _viewport.Height * 0.16 / maxScroll;
        ScrollToFraction(_scrollFraction - notches * step);
        return true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            ApplyDpiScale(DeviceDpi / 96f);
            RefreshScrollLayout();
        }
        catch
        {
            // Ignore DPI setup failures during handle creation.
        }
        if (!_messageFilterRegistered)
        {
            Application.AddMessageFilter(this);
            _messageFilterRegistered = true;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        try
        {
            ApplyDpiScale(e.DeviceDpiNew / 96f);
            RefreshScrollLayout();
        }
        catch
        {
            // Ignore DPI scaling failures.
        }
    }

    // ---------- lifecycle ----------

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_messageFilterRegistered)
        {
            Application.RemoveMessageFilter(this);
            _messageFilterRegistered = false;
        }
        base.OnFormClosed(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void ShowSettings()
    {
        if (IsDisposed)
            return;
        RefreshFromSystem();
        _scrollFraction = 0;
        RefreshScrollLayout();
        if (!Visible)
            Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    private void RefreshFromSystem()
    {
        _syncing = true;
        try
        {
            _tgAutoStart.SetCheckedSilently(AutoStartManager.IsEnabled());
        }
        finally
        {
            _syncing = false;
        }
        RefreshIntegrationStatus();
    }

    // ---------- settings binding ----------

    private void LoadUiFromSettings()
    {
        _syncing = true;
        try
        {
            _tgAutoStart.SetCheckedSilently(AutoStartManager.IsEnabled());
            _tgAutoReconnect.SetCheckedSilently(_settings.AutoReconnect);
            _tgNotifyMaster.SetCheckedSilently(_settings.NotificationsEnabled);
            _subNotifyRows[0].Toggle.SetCheckedSilently(_settings.NotifyOnStartup);
            _subNotifyRows[1].Toggle.SetCheckedSilently(_settings.NotifyOnDisconnect);
            _subNotifyRows[2].Toggle.SetCheckedSilently(_settings.NotifyOnAutoReconnectSuccess);
            _subNotifyRows[3].Toggle.SetCheckedSilently(_settings.NotifyOnAutoReconnectFailure);
            _subNotifyRows[4].Toggle.SetCheckedSilently(_settings.NotifyOnManualReconnectResult);
        }
        finally
        {
            _syncing = false;
        }
        RefreshDependentUi();
        UpdatePillSelection();
    }

    private void RefreshDependentUi()
    {
        var master = _tgNotifyMaster.Checked;
        foreach (var (toggle, label) in _subNotifyRows)
        {
            toggle.Enabled = master;
            label.ForeColor = master ? TextMain : TextDim;
        }

        var canHideTray = AppSettings.OverlayAllowsHideTray(_settings.MainOverlayMode, _settings.FriendsOverlayMode);
        if (!canHideTray)
            _settings.HideTrayIcon = false;
        _tgHideTray.Enabled = canHideTray;
        _tgHideTray.SetCheckedSilently(canHideTray && _settings.HideTrayIcon);
        _lblHideTrayTitle.ForeColor = canHideTray ? TextMain : TextDim;
        _lblHideTrayHint.Text = canHideTray
            ? "开启后隐藏托盘图标；仍可通过悬浮窗右键菜单打开设置"
            : "需至少一个悬浮窗设为「常驻显示」才可开启";
        _lblHideTrayHint.ForeColor = TextDim;
    }

    private void UpdatePillSelection()
    {
        foreach (var button in _periodButtons)
        {
            var selected = button.Tag is int seconds && seconds == _settings.NormalizedPeriod();
            ApplyPillStyle(button, selected);
        }

        foreach (var button in _mainOverlayButtons)
        {
            var selected = button.Tag is OverlayDisplayMode mode && mode == _settings.MainOverlayMode;
            ApplyPillStyle(button, selected);
        }

        foreach (var button in _friendsOverlayButtons)
        {
            var selected = button.Tag is OverlayDisplayMode mode && mode == _settings.FriendsOverlayMode;
            ApplyPillStyle(button, selected);
        }

        foreach (var option in _iconStyleOptions)
            option.Selected = option.Style == _settings.TrayIconStyle;
    }

    private void ApplyPillStyle(Button button, bool selected)
    {
        button.BackColor = selected ? Accent : BtnSecondary;
        button.ForeColor = selected ? AccentInk : TextMain;
        button.Font = selected ? _pillFontBold : _pillFont;
        button.FlatAppearance.MouseOverBackColor = selected ? Accent : BtnHover;
        button.FlatAppearance.MouseDownBackColor = selected ? Accent : BtnHover;
    }

    private void Persist()
    {
        UpdatePillSelection();
        RefreshDependentUi();
        var saved = _settings.Save();
        try { _onChanged?.Invoke(); } catch (Exception ex) { AppLog.Warn("设置变更回调异常：" + ex.Message); }
        if (!saved)
            MessageBox.Show(this, "设置保存失败，请检查磁盘权限或查看运行日志。", "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void OnAutoStartChanged(object? sender, EventArgs e)
    {
        if (_syncing)
            return;
        var desired = _tgAutoStart.Checked;
        if (!AutoStartManager.SetEnabled(desired, out var error))
        {
            _syncing = true;
            _tgAutoStart.SetCheckedSilently(!desired);
            _syncing = false;
            MessageBox.Show(this, "设置开机启动失败：" + error, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        AppLog.Info(desired ? "已开启开机启动（HKCU Run\\SteamRelink）" : "已关闭开机启动");
        Persist();
    }

    private void OnAutoReconnectChanged(object? sender, EventArgs e)
    {
        if (_syncing)
            return;
        _settings.AutoReconnect = _tgAutoReconnect.Checked;
        Persist();
    }

    private void OnNotifyMasterChanged(object? sender, EventArgs e)
    {
        if (_syncing)
            return;
        _settings.NotificationsEnabled = _tgNotifyMaster.Checked;
        Persist();
    }

    private void OnHideTrayChanged(object? sender, EventArgs e)
    {
        if (_syncing)
            return;
        if (!AppSettings.OverlayAllowsHideTray(_settings.MainOverlayMode, _settings.FriendsOverlayMode))
        {
            _syncing = true;
            _tgHideTray.SetCheckedSilently(false);
            _syncing = false;
            return;
        }
        _settings.HideTrayIcon = _tgHideTray.Checked;
        AppLog.Info(_settings.HideTrayIcon ? "已开启隐藏托盘图标" : "已关闭隐藏托盘图标");
        Persist();
    }

    private void OnTrayIconStyleClick(object? sender, EventArgs e)
    {
        if (sender is not IconStyleOption option || _settings.TrayIconStyle == option.Style)
            return;
        _settings.TrayIconStyle = option.Style;
        Persist();
    }

    private void OnPeriodClick(object? sender, EventArgs e)
    {
        if (sender is not Button { Tag: int seconds } || _settings.AutoReconnectPeriodSeconds == seconds)
            return;
        _settings.AutoReconnectPeriodSeconds = seconds;
        Persist();
    }

    private void OnMainOverlayModeClick(object? sender, EventArgs e)
    {
        if (sender is not Button { Tag: OverlayDisplayMode mode } || _settings.MainOverlayMode == mode)
            return;
        _settings.MainOverlayMode = mode;
        ClearHideTrayIfNoOverlayIsAlways();
        Persist();
    }

    private void OnFriendsOverlayModeClick(object? sender, EventArgs e)
    {
        if (sender is not Button { Tag: OverlayDisplayMode mode } || _settings.FriendsOverlayMode == mode)
            return;
        _settings.FriendsOverlayMode = mode;
        ClearHideTrayIfNoOverlayIsAlways();
        Persist();
    }

    private void ClearHideTrayIfNoOverlayIsAlways()
    {
        if (!_settings.HideTrayIcon || AppSettings.OverlayAllowsHideTray(_settings.MainOverlayMode, _settings.FriendsOverlayMode))
            return;
        _settings.HideTrayIcon = false;
        AppLog.Info("两个悬浮窗均未常驻显示，已自动取消隐藏托盘图标");
    }

    // ---------- Steam startup integration ----------

    private void RefreshIntegrationStatus()
    {
        try
        {
            var status = StartupIntegration.GetStatus();
            if (status.FullyConfigured)
            {
                _lblIntegration.Text = "Steam 启动项带参数：已启用";
                _lblIntegration.ForeColor = Green;
            }
            else if (status.AnyConfigured)
            {
                _lblIntegration.Text = $"Steam 启动项带参数：部分启用（{status.Summary}）";
                _lblIntegration.ForeColor = Amber;
            }
            else
            {
                _lblIntegration.Text = "Steam 启动项带参数：未启用";
                _lblIntegration.ForeColor = TextDim;
            }
            _btnIntegrationApply.Enabled = !status.FullyConfigured;
            _btnIntegrationRevert.Enabled = status.AnyConfigured;
        }
        catch (Exception ex)
        {
            _lblIntegration.Text = "Steam 启动项带参数：检测失败";
            _lblIntegration.ForeColor = Amber;
            AppLog.Warn("检测 Steam 启动集成失败：" + ex.Message);
        }
    }

    private void OnIntegrationApplyClick(object? sender, EventArgs e)
    {
        var preview = StartupIntegration.GetPreview();
        var text = "将修改以下内容，让 Steam 启动时自动带上 " + SteamLauncher.DebugFlag + "：\n\n"
                   + string.Join("\n", preview.Lines)
                   + "\n\n修改后会在下次启动 Steam 时生效。是否继续？";
        if (MessageBox.Show(this, text, "启用 Steam 启动集成", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        var report = StartupIntegration.Apply();
        foreach (var line in report.Lines)
            AppLog.Info("启动集成：" + line);
        MessageBox.Show(this, string.Join("\n", report.Lines), report.Ok ? "已启用 Steam 启动集成" : "部分修改未完成",
            MessageBoxButtons.OK, report.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        RefreshIntegrationStatus();
    }

    private void OnIntegrationRevertClick(object? sender, EventArgs e)
    {
        var status = StartupIntegration.GetStatus();
        if (!status.AnyConfigured)
            return;
        var text = "将从注册表启动项与 Steam 快捷方式中移除 " + SteamLauncher.DebugFlag + "，并恢复为原始参数。是否继续？";
        if (MessageBox.Show(this, text, "撤销 Steam 启动集成", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        var report = StartupIntegration.Revert();
        foreach (var line in report.Lines)
            AppLog.Info("启动集成：" + line);
        MessageBox.Show(this, report.Ok ? "已撤销 Steam 启动集成。" : "部分项目未能还原：\n" + string.Join("\n", report.Lines),
            "撤销 Steam 启动集成", MessageBoxButtons.OK, report.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        RefreshIntegrationStatus();
    }

    private void OnOpenLogClick(object? sender, EventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            if (File.Exists(AppLog.LogPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{AppLog.LogPath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppLog.LogDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("打开日志失败：" + ex.Message);
        }
    }

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
        }
    }
}